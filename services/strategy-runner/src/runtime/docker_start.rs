//! Phase 6.4F.1 — Controlled reference execution
//! and cooperative cancellation.
//!
//! General researcher execution remains disabled.
//!
//! Process exit is not equivalent to verified sandbox
//! quiescence, removal or successful finalization.

use std::error::Error;
use std::fmt;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};

use super::docker_engine::verify_engine;

use super::docker_inspection::{
    InspectionError, InspectionExpectation, ProcessObservation, VerificationRequest,
    verify_container_observation, verify_unstarted_configuration,
};

use super::docker_transport::{DockerTransport, TransportError};

use super::sandbox_lifecycle::{LifecycleError, SandboxLifecycle, SandboxPhase, StopReason};

const REFERENCE_SOURCE_DIGEST: &str =
    "sha256:cf16c7aaa90d0722350d38da60ecb9f9f539b580ab7d59449ea946d2ce931c45";

const REFERENCE_ENTRY_ID: &str = "main";

const REFERENCE_ENTRY_PATH: &str = "main.py";

const OBSERVATION_INTERVAL: Duration = Duration::from_millis(50);

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum StartError {
    InvalidLifecycle,
    ReferenceOnly,
    InvalidBinding,
    Inspection(InspectionError),
    Transport(TransportError),
    Lifecycle(LifecycleError),
    EngineVerificationFailed,
    InvalidStartResponse,
    InvalidStopResponse,
    InvalidObservation,
    LaunchIdentityChanged,
    CancelledBeforeLaunch,
    StillRunningAfterStop,
    DeadlineExceeded,
}

impl fmt::Display for StartError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Reference execution failed: {self:?}")
    }
}

impl Error for StartError {}

impl From<InspectionError> for StartError {
    fn from(error: InspectionError) -> Self {
        Self::Inspection(error)
    }
}

impl From<TransportError> for StartError {
    fn from(error: TransportError) -> Self {
        Self::Transport(error)
    }
}

impl From<LifecycleError> for StartError {
    fn from(error: LifecycleError) -> Self {
        Self::Lifecycle(error)
    }
}

pub type StartResult<T> = Result<T, StartError>;

/// Observed process exit, without claiming
/// whole-sandbox quiescence.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ReferenceExit {
    pub exit_code: i32,
    pub oom_killed: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum RunningAction {
    Continue,
    RequestStop,
    RejectAfterStop,
}

/// Original non-cancellable development interface.
pub async fn start_reference(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: VerificationRequest<'_>,
    deadline: Instant,
) -> StartResult<ReferenceExit> {
    start_reference_impl(transport, lifecycle, request, None, deadline).await
}

/// Reference execution with a monotonic cancellation flag.
///
/// The trusted caller may change the flag from false to
/// true. It must never reset it during the attempt.
///
/// Cancellation is cooperative. An independent watchdog
/// remains necessary for worker crashes and stalled
/// infrastructure operations.
pub async fn start_reference_cancellable(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: VerificationRequest<'_>,
    cancellation: &AtomicBool,
    deadline: Instant,
) -> StartResult<ReferenceExit> {
    start_reference_impl(transport, lifecycle, request, Some(cancellation), deadline).await
}

async fn start_reference_impl(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: VerificationRequest<'_>,
    cancellation: Option<&AtomicBool>,
    deadline: Instant,
) -> StartResult<ReferenceExit> {
    let specification = request.specification;

    if !reference_matches(
        specification.source_digest(),
        specification.entry_point_file_id(),
        specification.entry_point_path(),
    ) {
        return Err(StartError::ReferenceOnly);
    }

    if lifecycle.phase() != SandboxPhase::Created
        || lifecycle.sandbox() != Some(request.creation.identity())
        || lifecycle.attempt() != specification.attempt()
        || lifecycle.launch_requested()
        || lifecycle.launch_observed()
        || lifecycle.stop_reason().is_some()
    {
        return Err(StartError::InvalidLifecycle);
    }

    let result =
        start_reference_inner(transport, lifecycle, &request, cancellation, deadline).await;

    // An intentional cancellation before launch is
    // not an uncertain infrastructure outcome.
    //
    // The allocated container still requires safe
    // finalization in a later lifecycle stage.
    if result.is_err() && !matches!(&result, Err(StartError::CancelledBeforeLaunch)) {
        let _ = lifecycle.mark_uncertain();
    }

    result
}

async fn start_reference_inner(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: &VerificationRequest<'_>,
    cancellation: Option<&AtomicBool>,
    deadline: Instant,
) -> StartResult<ReferenceExit> {
    let creation = request.creation;
    let identity = creation.identity();

    check_deadline(deadline)?;

    check_prelaunch_cancellation(lifecycle, cancellation)?;

    // Preserve our independent pre-start
    // configuration verification.
    let image = verify_unstarted_configuration(transport, lifecycle, request, deadline).await?;

    let engine_id = creation
        .plan()
        .labels()
        .get("io.quantdesk.engine")
        .ok_or(StartError::InvalidBinding)?;

    check_deadline(deadline)?;

    // Recheck cancellation immediately before
    // recording launch intent.
    check_prelaunch_cancellation(lifecycle, cancellation)?;

    lifecycle.begin_start()?;

    let response = transport
        .start_created_container(creation, deadline)
        .await?;

    if !response.stderr().is_empty()
        || !valid_identity_response(response.stdout(), identity.runtime_id())
    {
        return Err(StartError::InvalidStartResponse);
    }

    let mut observed_start: Option<String> = None;
    let mut observed_pid: Option<u32> = None;

    // Never issue a second stop command automatically.
    let mut stop_sent = false;

    loop {
        check_deadline(deadline)?;

        let engine = verify_engine(transport, engine_id, deadline)
            .await
            .map_err(|_| StartError::EngineVerificationFailed)?;

        if engine.cgroup_driver() != creation.plan().cgroup_plan().driver().as_str() {
            return Err(StartError::EngineVerificationFailed);
        }

        let output = transport
            .inspect_created_container(creation, deadline)
            .await?;

        if !output.stderr().is_empty() {
            return Err(StartError::InvalidObservation);
        }

        let observation = verify_container_observation(
            output.stdout(),
            InspectionExpectation {
                plan: creation.plan(),
                identity,
                image_environment: image.environment_variables(),
                image_labels: image.image_labels(),
            },
        )?;

        check_deadline(deadline)?;

        let started_at = match &observation {
            ProcessObservation::NeverStarted => {
                return Err(StartError::InvalidObservation);
            }

            ProcessObservation::Running { started_at, .. }
            | ProcessObservation::Exited { started_at, .. } => started_at,
        };

        if observed_start
            .as_deref()
            .is_some_and(|previous| previous != started_at.as_str())
        {
            return Err(StartError::LaunchIdentityChanged);
        }

        if observed_start.is_none() {
            observed_start = Some(started_at.clone());

            lifecycle.observe_started(identity)?;
        }

        match observation {
            ProcessObservation::Running {
                pid, oom_killed, ..
            } => {
                // The legacy reference-only path has no owned watchdog or
                // termination coordinator. Preserve its fail-closed OOM policy.
                if oom_killed {
                    return Err(StartError::InvalidObservation);
                }

                if observed_pid.is_some_and(|previous| previous != pid) {
                    return Err(StartError::LaunchIdentityChanged);
                }

                observed_pid = Some(pid);

                match running_action(cancellation_requested(cancellation), stop_sent) {
                    RunningAction::Continue => {}

                    RunningAction::RequestStop => {
                        check_deadline(deadline)?;

                        // Latch the stop reason before
                        // mutating external state.
                        lifecycle.request_stop(StopReason::UserCancelled)?;

                        let stopped = transport.stop_created_container(creation, deadline).await?;

                        if !stopped.stderr().is_empty()
                            || !valid_identity_response(stopped.stdout(), identity.runtime_id())
                        {
                            return Err(StartError::InvalidStopResponse);
                        }

                        stop_sent = true;

                        // Independently inspect again.
                        // Do not infer exit from the
                        // successful stop response.
                        continue;
                    }

                    RunningAction::RejectAfterStop => {
                        return Err(StartError::StillRunningAfterStop);
                    }
                }
            }

            ProcessObservation::Exited {
                exit_code,
                oom_killed,
                ..
            } => {
                // The process may finish normally before
                // a cancellation request is observed.
                // Preserve the real exit evidence.
                lifecycle.observe_process_exit(identity, exit_code)?;

                return Ok(ReferenceExit {
                    exit_code,
                    oom_killed,
                });
            }

            ProcessObservation::NeverStarted => {
                return Err(StartError::InvalidObservation);
            }
        }

        let remaining = deadline.saturating_duration_since(Instant::now());

        if remaining.is_zero() {
            return Err(StartError::DeadlineExceeded);
        }

        tokio::time::sleep(OBSERVATION_INTERVAL.min(remaining)).await;
    }
}

fn cancellation_requested(cancellation: Option<&AtomicBool>) -> bool {
    cancellation.is_some_and(|flag| flag.load(Ordering::Acquire))
}

fn check_prelaunch_cancellation(
    lifecycle: &mut SandboxLifecycle,
    cancellation: Option<&AtomicBool>,
) -> StartResult<()> {
    if cancellation_requested(cancellation) {
        lifecycle.request_stop(StopReason::UserCancelled)?;

        return Err(StartError::CancelledBeforeLaunch);
    }

    Ok(())
}

fn running_action(cancelled: bool, stop_sent: bool) -> RunningAction {
    if stop_sent {
        RunningAction::RejectAfterStop
    } else if cancelled {
        RunningAction::RequestStop
    } else {
        RunningAction::Continue
    }
}

fn reference_matches(digest: &str, entry_id: &str, entry_path: &str) -> bool {
    digest == REFERENCE_SOURCE_DIGEST
        && entry_id == REFERENCE_ENTRY_ID
        && entry_path == REFERENCE_ENTRY_PATH
}

fn valid_identity_response(bytes: &[u8], expected_id: &str) -> bool {
    let payload = bytes
        .strip_suffix(b"\r\n")
        .or_else(|| bytes.strip_suffix(b"\n"))
        .unwrap_or(bytes);

    payload == expected_id.as_bytes()
}

fn check_deadline(deadline: Instant) -> StartResult<()> {
    if Instant::now() < deadline {
        Ok(())
    } else {
        Err(StartError::DeadlineExceeded)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn allows_only_the_reference_source_and_entry() {
        assert!(reference_matches(
            REFERENCE_SOURCE_DIGEST,
            "main",
            "main.py",
        ));

        assert!(!reference_matches("sha256:invalid", "main", "main.py",));

        assert!(!reference_matches(
            REFERENCE_SOURCE_DIGEST,
            "analysis",
            "models/analyse_é.py",
        ));

        assert!(!reference_matches(
            REFERENCE_SOURCE_DIGEST,
            "main",
            "empty.py",
        ));
    }

    #[test]
    fn accepts_exact_start_response() {
        let identity = "d".repeat(64);

        for response in [
            identity.clone(),
            format!("{identity}\n"),
            format!("{identity}\r\n"),
        ] {
            assert!(valid_identity_response(response.as_bytes(), &identity,));
        }
    }

    #[test]
    fn rejects_ambiguous_start_response() {
        let identity = "d".repeat(64);

        for response in [
            String::new(),
            "e".repeat(64),
            format!(" {identity}"),
            format!("{identity} "),
            format!("{identity}\n\n"),
            format!("{identity}\n{identity}"),
            format!("warning\n{identity}"),
        ] {
            assert!(!valid_identity_response(response.as_bytes(), &identity,));
        }

        assert!(!valid_identity_response(&[0xff], &identity,));
    }

    #[test]
    fn observes_optional_cancellation_flag() {
        let cancellation = AtomicBool::new(false);

        assert!(!cancellation_requested(None));

        assert!(!cancellation_requested(Some(&cancellation)));

        cancellation.store(true, Ordering::Release);

        assert!(cancellation_requested(Some(&cancellation)));
    }

    #[test]
    fn termination_decision_never_retries_stop() {
        assert_eq!(running_action(false, false), RunningAction::Continue,);

        assert_eq!(running_action(true, false), RunningAction::RequestStop,);

        assert_eq!(running_action(true, true), RunningAction::RejectAfterStop,);

        assert_eq!(running_action(false, true), RunningAction::RejectAfterStop,);
    }
}
