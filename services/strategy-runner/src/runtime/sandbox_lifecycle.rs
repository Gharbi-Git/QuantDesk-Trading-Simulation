//! M05 internal sandbox lifecycle.
//!
//! This state machine is independent of Docker and
//! does not perform external side effects.
//!
//! Its states are not QEC public execution states.
//! ASP.NET Core remains the authoritative owner of
//! durable execution state and terminal outcomes.
//!
//! Observation methods must only be called using
//! independently verified trusted runtime evidence.
//!
//! Recovery, durable launch records, authenticated
//! leases and watchdog enforcement are implemented
//! in subsequent checkpoints.

use std::error::Error;
use std::fmt;

use super::workspace_manifest::validate_identifier;

pub const MAX_FENCE_GENERATION: u64 = 9_007_199_254_740_991;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AttemptIdentity {
    execution_id: String,
    attempt_id: String,
    worker_id: String,
    fence_generation: u64,
}

impl AttemptIdentity {
    pub fn new(
        execution_id: &str,
        attempt_id: &str,
        worker_id: &str,
        fence_generation: u64,
    ) -> Result<Self, LifecycleError> {
        validate_identifier(execution_id)
            .map_err(|_| LifecycleError::InvalidIdentity("executionId"))?;

        validate_identifier(attempt_id)
            .map_err(|_| LifecycleError::InvalidIdentity("attemptId"))?;

        validate_identifier(worker_id).map_err(|_| LifecycleError::InvalidIdentity("workerId"))?;

        if fence_generation == 0 || fence_generation > MAX_FENCE_GENERATION {
            return Err(LifecycleError::InvalidFenceGeneration);
        }

        Ok(Self {
            execution_id: execution_id.to_owned(),
            attempt_id: attempt_id.to_owned(),
            worker_id: worker_id.to_owned(),
            fence_generation,
        })
    }

    pub fn execution_id(&self) -> &str {
        &self.execution_id
    }

    pub fn attempt_id(&self) -> &str {
        &self.attempt_id
    }

    pub fn worker_id(&self) -> &str {
        &self.worker_id
    }

    pub fn fence_generation(&self) -> u64 {
        self.fence_generation
    }
}

/// A runtime sandbox bound to one authorized attempt.
///
/// The runtime ID is opaque at this layer. Concrete
/// backends must validate their own identity format
/// and verify ownership before reporting observations.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SandboxIdentity {
    attempt: AttemptIdentity,
    runtime_id: String,
}

impl SandboxIdentity {
    pub fn new(attempt: AttemptIdentity, runtime_id: &str) -> Result<Self, LifecycleError> {
        validate_identifier(runtime_id)
            .map_err(|_| LifecycleError::InvalidIdentity("runtimeId"))?;

        Ok(Self {
            attempt,
            runtime_id: runtime_id.to_owned(),
        })
    }

    pub fn attempt(&self) -> &AttemptIdentity {
        &self.attempt
    }

    pub fn runtime_id(&self) -> &str {
        &self.runtime_id
    }
}

/// Internal supervisor states.
///
/// These states deliberately distinguish process exit,
/// whole-sandbox quiescence and resource removal.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SandboxPhase {
    Reserved,
    Creating,
    Created,
    Starting,
    Running,
    Stopping,
    ProcessExited,
    Quiescent,
    Removing,
    Removed,
    AbortedBeforeCreation,
    ReconciliationRequired,
}

impl SandboxPhase {
    pub fn is_closed(self) -> bool {
        matches!(self, Self::Removed | Self::AbortedBeforeCreation)
    }
}

/// Local stop reason vocabulary aligned with QEC v1.0.
///
/// This type does not decide the authoritative
/// public execution outcome.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum StopReason {
    UserCancelled,
    DeadlineExceeded,
    ResourceLimit,
    PolicyRevoked,
    InfrastructureFailure,
}

/// Classification of independently verified
/// whole-sandbox termination evidence.
///
/// NeverStarted requires proof that no process
/// launched and no pending launch can still occur.
///
/// AllProcessesStopped requires proof that the
/// isolation unit can no longer execute user code,
/// including descendants and subprocesses.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum QuiescenceEvidence {
    NeverStarted,
    AllProcessesStopped,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum LifecycleError {
    InvalidIdentity(&'static str),
    InvalidFenceGeneration,
    InvalidTransition {
        phase: SandboxPhase,
        operation: &'static str,
    },
    StopAlreadyLatched,
    IdentityMismatch,
    ConflictingEvidence,
}

impl fmt::Display for LifecycleError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::InvalidIdentity(field) => {
                write!(formatter, "Invalid sandbox identity field: {field}")
            }

            Self::InvalidFenceGeneration => formatter.write_str("Invalid fencing generation."),

            Self::InvalidTransition { phase, operation } => {
                write!(
                    formatter,
                    "Operation {operation} is invalid \
                     in sandbox phase {phase:?}."
                )
            }

            Self::StopAlreadyLatched => formatter.write_str("A stop has already been latched."),

            Self::IdentityMismatch => formatter.write_str("Runtime observation identity mismatch."),

            Self::ConflictingEvidence => {
                formatter.write_str("Conflicting sandbox runtime evidence.")
            }
        }
    }
}

impl Error for LifecycleError {}

pub type LifecycleResult<T> = Result<T, LifecycleError>;

/// Local lifecycle record for one execution attempt.
///
/// This type is deliberately not Clone. It represents
/// a single supervisor's local transition history.
///
/// This is not a replacement for a durable fenced
/// execution record or a globally unique worker claim.
#[derive(Debug)]
pub struct SandboxLifecycle {
    attempt: AttemptIdentity,
    sandbox: Option<SandboxIdentity>,
    phase: SandboxPhase,
    stop_reason: Option<StopReason>,
    launch_requested: bool,
    launch_observed: bool,
    exit_code: Option<i32>,
    quiescence: Option<QuiescenceEvidence>,
}

impl SandboxLifecycle {
    pub fn new(attempt: AttemptIdentity) -> Self {
        Self {
            attempt,
            sandbox: None,
            phase: SandboxPhase::Reserved,
            stop_reason: None,
            launch_requested: false,
            launch_observed: false,
            exit_code: None,
            quiescence: None,
        }
    }

    pub fn attempt(&self) -> &AttemptIdentity {
        &self.attempt
    }

    pub fn sandbox(&self) -> Option<&SandboxIdentity> {
        self.sandbox.as_ref()
    }

    pub fn phase(&self) -> SandboxPhase {
        self.phase
    }

    pub fn stop_reason(&self) -> Option<StopReason> {
        self.stop_reason
    }

    pub fn launch_requested(&self) -> bool {
        self.launch_requested
    }

    pub fn launch_observed(&self) -> bool {
        self.launch_observed
    }

    pub fn exit_code(&self) -> Option<i32> {
        self.exit_code
    }

    pub fn quiescence(&self) -> Option<QuiescenceEvidence> {
        self.quiescence
    }

    /// Closes a reservation before any sandbox
    /// creation operation has been requested.
    ///
    /// This proves only that this local lifecycle
    /// never requested sandbox creation. It does not
    /// prove that external staging resources are clean.
    pub fn abort_before_creation(&mut self) -> LifecycleResult<()> {
        self.require_phase(&[SandboxPhase::Reserved], "abort_before_creation")?;

        self.phase = SandboxPhase::AbortedBeforeCreation;

        Ok(())
    }

    /// Records creation intent before an external
    /// runtime creation operation is performed.
    pub fn begin_create(&mut self) -> LifecycleResult<()> {
        self.require_phase(&[SandboxPhase::Reserved], "begin_create")?;

        self.require_no_stop()?;

        self.phase = SandboxPhase::Creating;

        Ok(())
    }

    /// Binds the first verified runtime sandbox
    /// identity to this attempt.
    pub fn observe_created(&mut self, identity: SandboxIdentity) -> LifecycleResult<()> {
        if identity.attempt() != &self.attempt {
            return Err(self.reject_evidence(LifecycleError::IdentityMismatch));
        }

        if let Some(existing) = &self.sandbox
            && existing != &identity
        {
            return Err(self.reject_evidence(LifecycleError::ConflictingEvidence));
        }

        self.require_phase(&[SandboxPhase::Creating], "observe_created")?;

        self.sandbox = Some(identity);
        self.phase = SandboxPhase::Created;

        Ok(())
    }

    /// Records launch intent before calling the
    /// external runtime start operation.
    ///
    /// This must eventually be backed by durable
    /// launch records and active lease validation.
    pub fn begin_start(&mut self) -> LifecycleResult<()> {
        self.require_phase(&[SandboxPhase::Created], "begin_start")?;

        self.require_no_stop()?;

        self.launch_requested = true;
        self.phase = SandboxPhase::Starting;

        Ok(())
    }

    /// Records trusted evidence of actual launch.
    ///
    /// If a stop raced with startup, record the
    /// observation without returning to Running.
    pub fn observe_started(&mut self, identity: &SandboxIdentity) -> LifecycleResult<()> {
        self.verify_identity(identity)?;

        self.require_phase(
            &[SandboxPhase::Starting, SandboxPhase::Stopping],
            "observe_started",
        )?;

        if !self.launch_requested || self.exit_code.is_some() {
            return Err(self.reject_evidence(LifecycleError::ConflictingEvidence));
        }

        self.launch_observed = true;

        if self.stop_reason.is_none() {
            self.phase = SandboxPhase::Running;
        } else {
            self.phase = SandboxPhase::Stopping;
        }

        Ok(())
    }

    /// Latches the first local stop reason.
    ///
    /// Subsequent requests preserve that reason.
    /// The coordinator still arbitrates authoritative
    /// QEC stop directives and terminal outcomes.
    pub fn request_stop(&mut self, reason: StopReason) -> LifecycleResult<StopReason> {
        if self.phase.is_closed() {
            return Err(LifecycleError::InvalidTransition {
                phase: self.phase,
                operation: "request_stop",
            });
        }

        let accepted = *self.stop_reason.get_or_insert(reason);

        if matches!(
            self.phase,
            SandboxPhase::Starting | SandboxPhase::Running | SandboxPhase::ProcessExited
        ) {
            self.phase = SandboxPhase::Stopping;
        }

        Ok(accepted)
    }

    /// Records a verified main-process exit.
    ///
    /// A valid exit observation can arrive before
    /// a separate startup observation for a very
    /// short-lived process.
    ///
    /// This does not prove that all descendants
    /// have stopped.
    ///
    /// Exit codes do not independently establish
    /// memory exhaustion or another resource failure.
    pub fn observe_process_exit(
        &mut self,
        identity: &SandboxIdentity,
        exit_code: i32,
    ) -> LifecycleResult<()> {
        self.verify_identity(identity)?;

        self.require_phase(
            &[
                SandboxPhase::Starting,
                SandboxPhase::Running,
                SandboxPhase::Stopping,
                SandboxPhase::ProcessExited,
            ],
            "observe_process_exit",
        )?;

        if !self.launch_requested {
            return Err(self.reject_evidence(LifecycleError::ConflictingEvidence));
        }

        if let Some(previous) = self.exit_code {
            if previous != exit_code {
                return Err(self.reject_evidence(LifecycleError::ConflictingEvidence));
            }

            // An identical repeated exit observation
            // does not change the recorded outcome.
            return Ok(());
        }

        self.launch_observed = true;
        self.exit_code = Some(exit_code);
        self.phase = SandboxPhase::ProcessExited;

        Ok(())
    }

    /// Records verified whole-sandbox quiescence.
    ///
    /// A trusted backend must establish the evidence
    /// before invoking this method. The enum itself
    /// is not proof of operating-system termination.
    pub fn observe_quiescence(
        &mut self,
        identity: &SandboxIdentity,
        evidence: QuiescenceEvidence,
    ) -> LifecycleResult<()> {
        self.verify_identity(identity)?;

        self.require_phase(
            &[
                SandboxPhase::Created,
                SandboxPhase::Starting,
                SandboxPhase::Stopping,
                SandboxPhase::ProcessExited,
            ],
            "observe_quiescence",
        )?;

        let compatible = match evidence {
            QuiescenceEvidence::NeverStarted => {
                !self.launch_requested && !self.launch_observed && self.exit_code.is_none()
            }

            QuiescenceEvidence::AllProcessesStopped => {
                self.launch_requested && self.launch_observed && self.exit_code.is_some()
            }
        };

        if !compatible {
            return Err(self.reject_evidence(LifecycleError::ConflictingEvidence));
        }

        self.quiescence = Some(evidence);
        self.phase = SandboxPhase::Quiescent;

        Ok(())
    }

    /// Records removal intent only after whole-sandbox
    /// termination has been independently verified.
    pub fn begin_remove(&mut self) -> LifecycleResult<()> {
        self.require_phase(&[SandboxPhase::Quiescent], "begin_remove")?;

        self.phase = SandboxPhase::Removing;

        Ok(())
    }

    /// Records verified absence of the exact sandbox.
    ///
    /// This proves sandbox removal only. Source volumes,
    /// staging directories and other attempt resources
    /// require their own cleanup evidence.
    pub fn observe_removed(&mut self, identity: &SandboxIdentity) -> LifecycleResult<()> {
        self.verify_identity(identity)?;

        self.require_phase(&[SandboxPhase::Removing], "observe_removed")?;

        self.phase = SandboxPhase::Removed;

        Ok(())
    }

    /// Quarantines a lifecycle when an infrastructure
    /// side effect or runtime observation is uncertain.
    ///
    /// Normal lifecycle operations cannot resume
    /// after this transition. Recovery must use
    /// a separately authorized reconciliation path.
    pub fn mark_uncertain(&mut self) -> LifecycleResult<()> {
        if self.phase.is_closed() {
            return Err(LifecycleError::InvalidTransition {
                phase: self.phase,
                operation: "mark_uncertain",
            });
        }

        self.phase = SandboxPhase::ReconciliationRequired;

        Ok(())
    }

    fn require_no_stop(&self) -> LifecycleResult<()> {
        if self.stop_reason.is_some() {
            Err(LifecycleError::StopAlreadyLatched)
        } else {
            Ok(())
        }
    }

    fn require_phase(
        &self,
        allowed: &[SandboxPhase],
        operation: &'static str,
    ) -> LifecycleResult<()> {
        if allowed.contains(&self.phase) {
            Ok(())
        } else {
            Err(LifecycleError::InvalidTransition {
                phase: self.phase,
                operation,
            })
        }
    }

    fn verify_identity(&mut self, observed: &SandboxIdentity) -> LifecycleResult<()> {
        if self.sandbox.as_ref() == Some(observed) {
            Ok(())
        } else {
            Err(self.reject_evidence(LifecycleError::IdentityMismatch))
        }
    }

    fn reject_evidence(&mut self, error: LifecycleError) -> LifecycleError {
        if !self.phase.is_closed() {
            self.phase = SandboxPhase::ReconciliationRequired;
        }

        error
    }
}
#[cfg(test)]
mod tests {
    use super::*;

    fn created_lifecycle() -> (SandboxLifecycle, SandboxIdentity) {
        let attempt = AttemptIdentity::new("execution-1", "attempt-1", "worker-1", 1).unwrap();

        let mut lifecycle = SandboxLifecycle::new(attempt.clone());

        lifecycle.begin_create().unwrap();

        let identity = SandboxIdentity::new(attempt, "runtime-1").unwrap();

        lifecycle.observe_created(identity.clone()).unwrap();

        (lifecycle, identity)
    }

    #[test]
    fn never_started_requires_no_launch_intent() {
        let (mut lifecycle, identity) = created_lifecycle();

        lifecycle.begin_start().unwrap();

        assert!(matches!(
            lifecycle.observe_quiescence(&identity, QuiescenceEvidence::NeverStarted,),
            Err(LifecycleError::ConflictingEvidence)
        ));

        assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);
    }

    #[test]
    fn accepts_never_started_without_launch_intent() {
        let (mut lifecycle, identity) = created_lifecycle();

        lifecycle
            .observe_quiescence(&identity, QuiescenceEvidence::NeverStarted)
            .unwrap();

        assert_eq!(lifecycle.phase(), SandboxPhase::Quiescent);

        assert_eq!(
            lifecycle.quiescence(),
            Some(QuiescenceEvidence::NeverStarted)
        );
    }

    #[test]
    fn accepts_all_processes_stopped_after_verified_exit() {
        let (mut lifecycle, identity) = created_lifecycle();

        lifecycle.begin_start().unwrap();

        lifecycle.observe_started(&identity).unwrap();

        lifecycle.observe_process_exit(&identity, 0).unwrap();

        lifecycle
            .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
            .unwrap();

        assert_eq!(lifecycle.phase(), SandboxPhase::Quiescent);

        assert_eq!(
            lifecycle.quiescence(),
            Some(QuiescenceEvidence::AllProcessesStopped)
        );
    }
}
