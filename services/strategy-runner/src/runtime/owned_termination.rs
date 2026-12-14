//! M05 E6.3b.1 — Owned execution termination.
//!
//! Coordinates a single termination operation for
//! an already released, natively bound execution.
//!
//! The first accepted stop reason is preserved.
//! Graceful Docker termination may be followed by
//! native termination of the exclusively owned
//! attempt cgroup.
//!
//! Successful termination does not authorize
//! resource removal. The existing execution owner
//! must independently establish quiescence and
//! complete its normal cleanup protocol.
//!
//! This module requires exclusive trusted control
//! of all execution lifecycle mutations.

use std::error::Error;
use std::fmt;
use std::time::{Duration, Instant};

use super::cgroup_observer::{AttemptParent, ParentError, TreeKillState};

use super::docker_container::ContainerCreationReceipt;
use super::docker_image::VerifiedImage;
use super::docker_inspection::ProcessObservation;
use super::docker_start::ReferenceExit;
use super::docker_transport::DockerTransport;

use super::reference_binding::{
    RuntimeBinding, RuntimeBindingError, inspect_process, verify_mutation_response,
};

use super::sandbox_lifecycle::{LifecycleError, SandboxLifecycle, SandboxPhase, StopReason};

const MAX_GRACEFUL_BUDGET: Duration = Duration::from_secs(4);

const MIN_GRACEFUL_BUDGET: Duration = Duration::from_secs(3);

const NATIVE_ESCALATION_RESERVE: Duration = Duration::from_secs(3);

const OBSERVATION_INTERVAL: Duration = Duration::from_millis(50);

/// Test-only, per-transport failure injection. No production code path or
/// environment variable can enable these faults.
#[cfg(test)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub(in crate::runtime) enum TerminationFault {
    None = 0,
    ExpiredBudget = 1,
    TerminalInspectionUnavailable = 2,
    UncertainNativeAcknowledgement = 3,
    CrashAfterVerifiedRelease = 4,
}

#[cfg(test)]
impl TerminationFault {
    pub(in crate::runtime) fn set(self, transport: &DockerTransport) {
        transport
            .termination_fault
            .store(self as u8, std::sync::atomic::Ordering::Release);
    }
    pub(in crate::runtime) fn is_set(self, transport: &DockerTransport) -> bool {
        transport
            .termination_fault
            .load(std::sync::atomic::Ordering::Acquire)
            == self as u8
    }
}

// -----------------------------------------------------
// Termination errors
// -----------------------------------------------------

#[derive(Debug)]
pub enum TerminationError {
    InvalidDeadlines,
    InvalidBinding,
    InvalidLifecycle,
    PrematureDeadlineStop,
    DeadlineElapsed,
    LaunchChanged,

    Parent(ParentError),

    Observation(RuntimeBindingError),

    Lifecycle(LifecycleError),
}

impl fmt::Display for TerminationError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Owned execution termination failed: {self:?}")
    }
}

impl Error for TerminationError {}

impl From<ParentError> for TerminationError {
    fn from(error: ParentError) -> Self {
        Self::Parent(error)
    }
}

impl From<RuntimeBindingError> for TerminationError {
    fn from(error: RuntimeBindingError) -> Self {
        Self::Observation(error)
    }
}

impl From<LifecycleError> for TerminationError {
    fn from(error: LifecycleError) -> Self {
        Self::Lifecycle(error)
    }
}

pub type TerminationResult<T> = Result<T, TerminationError>;

// -----------------------------------------------------
// Independent absolute deadlines
// -----------------------------------------------------

/// Separates the researcher execution deadline
/// from the infrastructure termination deadline.
///
/// Neither deadline is automatically extended.
///
/// The outer supervisor must additionally reserve
/// time for independent cleanup and removal.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct TerminationDeadlines {
    execution: Instant,

    termination: Instant,
}

impl TerminationDeadlines {
    pub fn new(execution: Instant, termination: Instant) -> TerminationResult<Self> {
        if termination <= execution {
            return Err(TerminationError::InvalidDeadlines);
        }

        Ok(Self {
            execution,
            termination,
        })
    }

    pub fn execution(&self) -> Instant {
        self.execution
    }

    pub fn termination(&self) -> Instant {
        self.termination
    }

    /// Selects a bounded graceful-stop deadline
    /// while preserving time for native escalation.
    ///
    /// Insufficient remaining time causes graceful
    /// termination to be skipped.
    fn graceful_deadline(&self, now: Instant) -> Option<Instant> {
        let cutoff = self.termination.checked_sub(NATIVE_ESCALATION_RESERVE)?;

        let available = cutoff.checked_duration_since(now)?;

        if available < MIN_GRACEFUL_BUDGET {
            return None;
        }

        now.checked_add(available.min(MAX_GRACEFUL_BUDGET))
    }
}

fn check_deadline(deadline: Instant) -> TerminationResult<()> {
    if Instant::now() >= deadline {
        return Err(TerminationError::DeadlineElapsed);
    }

    Ok(())
}

// -----------------------------------------------------
// Historical termination evidence
// -----------------------------------------------------

/// Records the graceful stop acknowledgement.
///
/// An acknowledgement never establishes process
/// exit or whole-subtree quiescence.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GracefulStopState {
    NotAttempted,

    InspectionUnavailable,

    Acknowledged,

    Uncertain,
}

/// Verified terminal evidence for an owned attempt.
///
/// This is not an authoritative public execution
/// result, and does not authorize resource removal.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TerminationReport {
    pub stop_reason: StopReason,

    pub graceful_stop: GracefulStopState,

    pub native_kill: TreeKillState,

    pub exit: ReferenceExit,
}

// -----------------------------------------------------
// Exclusively borrowed termination authority
// -----------------------------------------------------

/// Borrows the original execution ownership
/// evidence for a single termination operation.
///
/// Production callers must ensure:
///
/// - Researcher execution has already been released.
/// - The original runtime binding remains retained.
/// - All future starts, releases, and exec operations
///   are permanently prohibited.
/// - No external workload may enter the attempt.
/// - No other component may independently mutate
///   this execution's lifecycle or infrastructure.
///
/// Mutable borrows preserve local single-owner
/// access during the termination operation.
pub struct TerminationContext<'a> {
    pub transport: &'a DockerTransport,

    pub lifecycle: &'a mut SandboxLifecycle,

    pub creation: &'a ContainerCreationReceipt,

    pub image: &'a VerifiedImage,

    pub binding: &'a RuntimeBinding,

    pub parent: &'a mut AttemptParent,
}

// -----------------------------------------------------
// Independent terminal process classification
// -----------------------------------------------------

/// Returns None while the original process is
/// still running, or its verified terminal state.
///
/// Launch identity must remain unchanged.
fn classify_process(
    observation: ProcessObservation,
    expected_pid: u32,
    expected_started_at: &str,
) -> TerminationResult<Option<ReferenceExit>> {
    match observation {
        ProcessObservation::Running {
            pid, started_at, ..
        } => {
            if pid != expected_pid || started_at != expected_started_at {
                return Err(TerminationError::LaunchChanged);
            }

            Ok(None)
        }

        ProcessObservation::Exited {
            exit_code,
            oom_killed,
            started_at,
        } => {
            if started_at != expected_started_at {
                return Err(TerminationError::LaunchChanged);
            }

            Ok(Some(ReferenceExit {
                exit_code,
                oom_killed,
            }))
        }

        ProcessObservation::NeverStarted => Err(TerminationError::LaunchChanged),
    }
}

// -----------------------------------------------------
// Independent native quiescence observation
// -----------------------------------------------------

/// Performs two empty and unfrozen observations
/// of the original owned parent.
///
/// Uses asynchronous waiting rather than a blocking
/// thread sleep.
///
/// The native filesystem operations themselves
/// remain synchronous.
async fn confirm_empty_parent(
    parent: &AttemptParent,
    deadline: Instant,
) -> TerminationResult<bool> {
    let now = Instant::now();

    let Some(next_observation) = now.checked_add(OBSERVATION_INTERVAL) else {
        return Ok(false);
    };

    if next_observation >= deadline {
        return Ok(false);
    }

    let first = parent.observe()?;

    if first.populated() || first.frozen() {
        return Ok(false);
    }

    // Measure the interval from the completed
    // first observation, not its starting time.
    let first_observed_at = Instant::now();

    let Some(second_at) = first_observed_at.checked_add(OBSERVATION_INTERVAL) else {
        return Ok(false);
    };

    if second_at >= deadline {
        return Ok(false);
    }

    tokio::time::sleep(OBSERVATION_INTERVAL).await;

    check_deadline(deadline)?;

    let second = parent.observe()?;

    check_deadline(deadline)?;

    Ok(!second.populated() && !second.frozen())
}

// -----------------------------------------------------
// Graceful Docker termination
// -----------------------------------------------------

/// Performs at most one graceful Docker stop.
///
/// Any unacknowledged stop is recorded as
/// uncertain. It is never automatically retried.
///
/// Native escalation remains possible because
/// the original parent is independently owned.
async fn try_graceful_stop(
    context: &TerminationContext<'_>,
    deadline: Instant,
) -> TerminationResult<(GracefulStopState, Option<ReferenceExit>)> {
    if Instant::now() >= deadline {
        return Ok((GracefulStopState::NotAttempted, None));
    }

    // Independently verify the engine, immutable
    // container configuration and launch identity
    // before requesting a Docker mutation.
    let initial =
        match inspect_process(context.transport, context.creation, context.image, deadline).await {
            Ok(observation) => observation,

            Err(_) => {
                return Ok((GracefulStopState::InspectionUnavailable, None));
            }
        };

    if let Some(exit) =
        classify_process(initial, context.binding.pid(), context.binding.started_at())?
    {
        // Do not issue a Docker stop to an already
        // observed terminal process.
        if confirm_empty_parent(context.parent, deadline).await? {
            return Ok((GracefulStopState::NotAttempted, Some(exit)));
        }

        // The main process exited, but stable
        // subtree quiescence was not established.
        return Ok((GracefulStopState::NotAttempted, None));
    }

    if Instant::now() >= deadline {
        return Ok((GracefulStopState::NotAttempted, None));
    }

    // The existing transport uses SIGTERM and
    // a fixed two-second Docker stop timeout.
    //
    // The original container creation receipt
    // determines the exact target.
    let acknowledgement = context
        .transport
        .stop_created_container(context.creation, deadline)
        .await;

    let graceful_state = match acknowledgement {
        Ok(output) => {
            if verify_mutation_response(&output, context.creation).is_ok() {
                GracefulStopState::Acknowledged
            } else {
                GracefulStopState::Uncertain
            }
        }

        Err(_) => GracefulStopState::Uncertain,
    };

    // Neither successful nor failed acknowledgement
    // proves the actual process state.
    if Instant::now() >= deadline {
        return Ok((graceful_state, None));
    }

    let observed =
        match inspect_process(context.transport, context.creation, context.image, deadline).await {
            Ok(observation) => observation,

            Err(_) => {
                return Ok((graceful_state, None));
            }
        };

    let terminal = classify_process(
        observed,
        context.binding.pid(),
        context.binding.started_at(),
    )?;

    let Some(exit) = terminal else {
        return Ok((graceful_state, None));
    };

    if !confirm_empty_parent(context.parent, deadline).await? {
        return Ok((graceful_state, None));
    }

    Ok((graceful_state, Some(exit)))
}

// -----------------------------------------------------
// Native process-tree escalation
// -----------------------------------------------------

/// Waits for independently verified terminal
/// process evidence and stable native quiescence.
///
/// Native kill acknowledgement alone is insufficient.
///
/// Repeated read-only observation is permitted.
/// No further termination mutations are issued.
async fn wait_for_verified_terminal(
    context: &TerminationContext<'_>,
    deadline: Instant,
) -> TerminationResult<ReferenceExit> {
    loop {
        check_deadline(deadline)?;

        let observation =
            inspect_process(context.transport, context.creation, context.image, deadline).await?;

        let terminal = classify_process(
            observation,
            context.binding.pid(),
            context.binding.started_at(),
        )?;

        if let Some(exit) = terminal
            && confirm_empty_parent(context.parent, deadline).await?
        {
            return Ok(exit);
        }

        let remaining = deadline.saturating_duration_since(Instant::now());

        tokio::time::sleep(OBSERVATION_INTERVAL.min(remaining)).await;
    }
}

/// Performs one native kill of the exclusively
/// owned attempt subtree.
///
/// Never accepts arbitrary cgroup paths or PIDs.
async fn escalate_native(
    context: &mut TerminationContext<'_>,
    deadline: Instant,
) -> TerminationResult<ReferenceExit> {
    check_deadline(deadline)?;

    // Preserve the original trusted ownership
    // verification even if the Docker transport
    // was unable to complete graceful termination.
    context.parent.observe()?;

    #[cfg(test)]
    if TerminationFault::UncertainNativeAcknowledgement.is_set(context.transport) {
        context.parent.inject_kill_acknowledgement_failure();
    }
    context.parent.request_tree_kill(deadline)?;

    #[cfg(test)]
    if TerminationFault::TerminalInspectionUnavailable.is_set(context.transport) {
        return Err(TerminationError::Observation(
            RuntimeBindingError::TransportFailed,
        ));
    }

    wait_for_verified_terminal(context, deadline).await
}

// -----------------------------------------------------
// Termination coordination
// -----------------------------------------------------

async fn terminate_inner(
    context: &mut TerminationContext<'_>,
    deadlines: TerminationDeadlines,
    reason: StopReason,
) -> TerminationResult<TerminationReport> {
    let deadline = deadlines.termination();

    #[cfg(test)]
    if TerminationFault::ExpiredBudget.is_set(context.transport) {
        return Err(TerminationError::DeadlineElapsed);
    }

    check_deadline(deadline)?;

    context.parent.observe()?;

    let (graceful_stop, graceful_exit) =
        if let Some(graceful_deadline) = deadlines.graceful_deadline(Instant::now()) {
            match try_graceful_stop(context, graceful_deadline).await {
                Ok(result) => result,

                // Expiration of the graceful
                // budget must not prevent native
                // escalation.
                Err(TerminationError::DeadlineElapsed) => (GracefulStopState::Uncertain, None),

                Err(error) => {
                    return Err(error);
                }
            }
        } else {
            (GracefulStopState::NotAttempted, None)
        };

    let exit = match graceful_exit {
        Some(exit) => exit,

        None => escalate_native(context, deadline).await?,
    };

    check_deadline(deadline)?;

    // Only independently verified terminal
    // process evidence can update the lifecycle.
    context
        .lifecycle
        .observe_process_exit(context.creation.identity(), exit.exit_code)?;

    Ok(TerminationReport {
        stop_reason: reason,

        graceful_stop,

        native_kill: context.parent.tree_kill_state(),

        exit,
    })
}

/// Requests termination for an independently bound execution.
/// Also supports stopping the original verified gate without releasing
/// researcher code when output admission fails.
///
/// This function owns the complete graceful-to-
/// native termination sequence.
///
/// Any uncertain operation after stop intent
/// transitions the lifecycle into reconciliation.
///
/// No container, cgroup or source removal occurs.
pub async fn terminate_owned_execution(
    mut context: TerminationContext<'_>,
    deadlines: TerminationDeadlines,
    requested_reason: StopReason,
) -> TerminationResult<TerminationReport> {
    // A second invocation must not restart
    // termination or repeat external mutations.
    if context.lifecycle.phase() != SandboxPhase::Running
        || context.lifecycle.stop_reason().is_some()
        || !context.lifecycle.launch_requested()
        || !context.lifecycle.launch_observed()
        || context.lifecycle.exit_code().is_some()
        || context.parent.tree_kill_state() != TreeKillState::NotRequested
    {
        return Err(TerminationError::InvalidLifecycle);
    }

    // Bind all termination authority to the
    // original immutable container and cgroup.
    if context.lifecycle.sandbox() != Some(context.creation.identity())
        || context.lifecycle.attempt() != context.creation.identity().attempt()
        || !context.binding.matches(context.creation)
        || context.parent.path() != context.binding.parent()
    {
        return Err(TerminationError::InvalidBinding);
    }

    // DeadlineExceeded must refer to the actual
    // supplied execution deadline.
    if requested_reason == StopReason::DeadlineExceeded && Instant::now() < deadlines.execution() {
        return Err(TerminationError::PrematureDeadlineStop);
    }

    // Record stop intent before any termination
    // mutation, including an already expired
    // termination deadline.
    let reason = context.lifecycle.request_stop(requested_reason)?;

    let result = terminate_inner(&mut context, deadlines, reason).await;

    if result.is_err() {
        // Preserve the original stop reason
        // and prohibit normal lifecycle completion
        // when termination evidence is incomplete.
        let _ = context.lifecycle.mark_uncertain();
    }

    result
}

// -----------------------------------------------------
// Regression tests
// -----------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_equal_or_reversed_deadlines() {
        let now = Instant::now();

        assert!(matches!(
            TerminationDeadlines::new(now, now,),
            Err(TerminationError::InvalidDeadlines,),
        ));

        assert!(matches!(
            TerminationDeadlines::new(now + Duration::from_secs(1), now,),
            Err(TerminationError::InvalidDeadlines,),
        ));
    }

    #[test]
    fn preserves_exact_absolute_deadlines() {
        let now = Instant::now();

        let execution = now + Duration::from_secs(60);

        let termination = now + Duration::from_secs(75);

        let deadlines = TerminationDeadlines::new(execution, termination).unwrap();

        assert_eq!(deadlines.execution(), execution,);

        assert_eq!(deadlines.termination(), termination,);
    }

    #[test]
    fn limits_graceful_stop_to_four_seconds() {
        let now = Instant::now();

        let deadlines = TerminationDeadlines::new(now, now + Duration::from_secs(30)).unwrap();

        assert_eq!(
            deadlines.graceful_deadline(now),
            Some(now + Duration::from_secs(4),),
        );
    }

    #[test]
    fn preserves_native_escalation_reserve() {
        let now = Instant::now();

        let termination = now + Duration::from_millis(6_500);

        let deadlines = TerminationDeadlines::new(now, termination).unwrap();

        assert_eq!(
            deadlines.graceful_deadline(now),
            Some(now + Duration::from_millis(3_500),),
        );
    }

    #[test]
    fn skips_graceful_stop_with_insufficient_time() {
        let now = Instant::now();

        for milliseconds in [1, 1_000, 3_000, 5_999] {
            let deadlines =
                TerminationDeadlines::new(now, now + Duration::from_millis(milliseconds)).unwrap();

            assert_eq!(deadlines.graceful_deadline(now), None,);
        }
    }

    #[test]
    fn permits_termination_after_execution_deadline() {
        let now = Instant::now();

        let execution = now + Duration::from_secs(1);

        let termination = now + Duration::from_secs(15);

        let deadlines = TerminationDeadlines::new(execution, termination).unwrap();

        let observed = execution + Duration::from_secs(1);

        assert!(observed > deadlines.execution(),);

        assert_eq!(
            deadlines.graceful_deadline(observed),
            Some(observed + Duration::from_secs(4),),
        );
    }

    #[test]
    fn accepts_original_running_process() {
        let observation = ProcessObservation::Running {
            pid: 123,
            oom_killed: false,

            started_at: "original-launch".to_owned(),
        };

        let result = classify_process(observation, 123, "original-launch").unwrap();

        assert_eq!(result, None);
    }

    #[test]
    fn running_oom_is_not_terminal_evidence() {
        let observation = ProcessObservation::Running {
            pid: 123,
            started_at: "original-launch".to_owned(),
            oom_killed: true,
        };
        assert_eq!(
            classify_process(observation, 123, "original-launch").unwrap(),
            None
        );
    }

    #[test]
    fn rejects_changed_running_process_identity() {
        let observations = [
            ProcessObservation::Running {
                pid: 124,
                oom_killed: false,

                started_at: "original-launch".to_owned(),
            },
            ProcessObservation::Running {
                pid: 123,
                oom_killed: false,

                started_at: "different-launch".to_owned(),
            },
        ];

        for observation in observations {
            assert!(matches!(
                classify_process(observation, 123, "original-launch",),
                Err(TerminationError::LaunchChanged,),
            ));
        }
    }

    #[test]
    fn preserves_verified_exit_and_oom_evidence() {
        let observation = ProcessObservation::Exited {
            exit_code: 137,

            oom_killed: true,

            started_at: "original-launch".to_owned(),
        };

        let exit = classify_process(observation, 123, "original-launch")
            .unwrap()
            .unwrap();

        assert_eq!(exit.exit_code, 137);

        assert!(exit.oom_killed);
    }

    #[test]
    fn rejects_changed_terminal_launch() {
        let observation = ProcessObservation::Exited {
            exit_code: 0,

            oom_killed: false,

            started_at: "different-launch".to_owned(),
        };

        assert!(matches!(
            classify_process(observation, 123, "original-launch",),
            Err(TerminationError::LaunchChanged,),
        ));
    }

    #[test]
    fn rejects_never_started_after_release() {
        assert!(matches!(
            classify_process(ProcessObservation::NeverStarted, 123, "original-launch",),
            Err(TerminationError::LaunchChanged,),
        ));
    }

    #[test]
    fn expired_termination_budget_cannot_be_extended() {
        let now = Instant::now();

        let termination = now + Duration::from_secs(1);

        let deadlines = TerminationDeadlines::new(now, termination).unwrap();

        assert_eq!(deadlines.graceful_deadline(termination,), None,);

        assert_eq!(
            deadlines.graceful_deadline(termination + Duration::from_secs(1),),
            None,
        );

        assert_eq!(deadlines.termination(), termination,);
    }
}
