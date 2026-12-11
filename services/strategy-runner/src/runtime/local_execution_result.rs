//! Trusted local evidence projection; not an authoritative QEC terminal proposal.
//! A process exit, output text or a stop reason alone cannot establish success.
use super::execution_output::{CaptureStatus, OutputEvidence};
use super::native_execution_watchdog::NativeWatchdogReport;
use super::owned_reference_supervisor::OwnedReferenceSupervisor;
use super::sandbox_lifecycle::{AttemptIdentity, QuiescenceEvidence, SandboxPhase, StopReason};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum LocalOutcome {
    Succeeded,
    Failed,
    Cancelled,
    TimedOut,
    ResourceLimit,
    OutputLimit,
    PolicyRevoked,
    InfrastructureFailure,
    ReconciliationRequired,
    NotCompleted,
}

/// Borrowed view avoids another copy of retained raw output. All IDs are
/// internal, and no data is serialized or published by this projection.
#[derive(Debug)]
pub struct LocalExecutionResult<'a> {
    pub attempt: &'a AttemptIdentity,
    pub environment_digest: &'a str,
    pub runtime_image_id: &'a str,
    pub phase: SandboxPhase,
    pub outcome: LocalOutcome,
    pub stop_reason: Option<StopReason>,
    pub gate_release_requested: bool,
    pub gate_release_acknowledged: bool,
    pub process_start_observation: Option<&'a crate::worker::contracts::NativeProcessObservation>,
    pub process_exit_observation: Option<&'a crate::worker::contracts::NativeProcessObservation>,
    /// Observed container process exit; may be the trusted gate if not released.
    pub process_exit_code: Option<i32>,
    pub oom_killed: Option<bool>,
    pub output: Option<&'a OutputEvidence>,
    pub capture_status: CaptureStatus,
    pub resources: Option<&'a NativeWatchdogReport>,
    pub watchdog_failed: bool,
    pub quiescence: Option<QuiescenceEvidence>,
    pub sandbox_removed: bool,
    pub source_preserved: bool,
    pub requires_reconciliation: bool,
}

#[derive(Debug, Clone, Copy)]
struct OutcomeEvidence {
    phase: SandboxPhase,
    reconciliation: bool,
    stop: Option<StopReason>,
    released: bool,
    exit: Option<i32>,
    oom: bool,
    overflow: bool,
    output_stop_accepted: bool,
    capture_complete: bool,
    watchdog_failed: bool,
}
fn classify(e: OutcomeEvidence) -> LocalOutcome {
    if e.reconciliation {
        return LocalOutcome::ReconciliationRequired;
    }
    if !e.phase.is_closed() {
        return LocalOutcome::NotCompleted;
    }
    // Accepted local stop intent is never replaced by late capture evidence.
    match e.stop {
        Some(StopReason::UserCancelled) => return LocalOutcome::Cancelled,
        Some(StopReason::DeadlineExceeded) => return LocalOutcome::TimedOut,
        Some(StopReason::PolicyRevoked) => return LocalOutcome::PolicyRevoked,
        Some(StopReason::InfrastructureFailure) => return LocalOutcome::InfrastructureFailure,
        Some(StopReason::ResourceLimit) => {
            return if e.output_stop_accepted {
                LocalOutcome::OutputLimit
            } else {
                LocalOutcome::ResourceLimit
            };
        }
        None => {}
    }
    if !e.released || e.watchdog_failed {
        return LocalOutcome::InfrastructureFailure;
    }
    if e.oom {
        return LocalOutcome::ResourceLimit;
    }
    // Overflow detected only during final drain is still reported explicitly;
    // do not fabricate a stop request that was never made during execution.
    if e.overflow {
        return LocalOutcome::OutputLimit;
    }
    if !e.capture_complete {
        return LocalOutcome::InfrastructureFailure;
    }
    match e.exit {
        Some(0) => LocalOutcome::Succeeded,
        Some(_) => LocalOutcome::Failed,
        None => LocalOutcome::InfrastructureFailure,
    }
}

impl<'a> LocalExecutionResult<'a> {
    pub(super) fn from_supervisor(supervisor: &'a OwnedReferenceSupervisor<'_>) -> Self {
        let lifecycle = supervisor.lifecycle();
        let binding = supervisor.attempt().runtime_binding();
        let output = binding.and_then(|binding| binding.output());
        let gate_release_requested = binding.is_some_and(|binding| binding.release_requested());
        let gate_release_acknowledged =
            binding.is_some_and(|binding| binding.release_acknowledged());
        let capture_status = output.map_or_else(
            || {
                if lifecycle.phase().is_closed() && !gate_release_requested {
                    CaptureStatus::NotApplicable
                } else {
                    CaptureStatus::Unavailable
                }
            },
            OutputEvidence::status,
        );
        let oom_killed = binding
            .and_then(|binding| binding.verified_exit())
            .map(|exit| exit.oom_killed);
        let watchdog_failed = binding.is_some_and(|binding| binding.watchdog_failure().is_some());
        let outcome = classify(OutcomeEvidence {
            phase: lifecycle.phase(),
            reconciliation: supervisor.requires_reconciliation(),
            stop: lifecycle.stop_reason(),
            released: gate_release_acknowledged,
            exit: lifecycle.exit_code(),
            oom: oom_killed.unwrap_or(false),
            overflow: output.is_some_and(OutputEvidence::limit_exceeded),
            output_stop_accepted: output.is_some_and(OutputEvidence::output_stop_accepted),
            capture_complete: capture_status == CaptureStatus::Complete,
            watchdog_failed,
        });
        Self {
            attempt: lifecycle.attempt(),
            environment_digest: supervisor.environment_digest(),
            runtime_image_id: supervisor.runtime_image_id(),
            phase: lifecycle.phase(),
            outcome,
            stop_reason: lifecycle.stop_reason(),
            gate_release_requested,
            gate_release_acknowledged,
            process_start_observation: binding.and_then(|b| b.script_observation()),
            process_exit_observation: binding.and_then(|b| b.exit_observation()),
            process_exit_code: lifecycle.exit_code(),
            oom_killed,
            output,
            capture_status,
            resources: binding.and_then(|binding| binding.watchdog_report()),
            watchdog_failed,
            quiescence: lifecycle.quiescence(),
            sandbox_removed: lifecycle.phase() == SandboxPhase::Removed,
            source_preserved: supervisor.source_preservation().is_some(),
            requires_reconciliation: supervisor.requires_reconciliation(),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn normal() -> OutcomeEvidence {
        OutcomeEvidence {
            phase: SandboxPhase::Removed,
            reconciliation: false,
            stop: None,
            released: true,
            exit: Some(0),
            oom: false,
            overflow: false,
            output_stop_accepted: false,
            capture_complete: true,
            watchdog_failed: false,
        }
    }
    #[test]
    fn requires_closed_verified_success_and_complete_output() {
        assert_eq!(classify(normal()), LocalOutcome::Succeeded);
        assert_eq!(
            classify(OutcomeEvidence {
                exit: Some(1),
                ..normal()
            }),
            LocalOutcome::Failed
        );
        assert_eq!(
            classify(OutcomeEvidence {
                capture_complete: false,
                ..normal()
            }),
            LocalOutcome::InfrastructureFailure
        );
        assert_eq!(
            classify(OutcomeEvidence {
                released: false,
                ..normal()
            }),
            LocalOutcome::InfrastructureFailure
        );
        assert_eq!(
            classify(OutcomeEvidence {
                reconciliation: true,
                ..normal()
            }),
            LocalOutcome::ReconciliationRequired
        );
        assert_eq!(
            classify(OutcomeEvidence {
                phase: SandboxPhase::Running,
                ..normal()
            }),
            LocalOutcome::NotCompleted
        );
    }
    #[test]
    fn preserves_original_stop_and_does_not_infer_oom_from_exit_code() {
        assert_eq!(
            classify(OutcomeEvidence {
                stop: Some(StopReason::DeadlineExceeded),
                overflow: true,
                ..normal()
            }),
            LocalOutcome::TimedOut
        );
        assert_eq!(
            classify(OutcomeEvidence {
                stop: Some(StopReason::UserCancelled),
                overflow: true,
                ..normal()
            }),
            LocalOutcome::Cancelled
        );
        assert_eq!(
            classify(OutcomeEvidence {
                stop: Some(StopReason::ResourceLimit),
                overflow: true,
                oom: true,
                ..normal()
            }),
            LocalOutcome::ResourceLimit
        );
        assert_eq!(
            classify(OutcomeEvidence {
                overflow: true,
                ..normal()
            }),
            LocalOutcome::OutputLimit
        );
        assert_eq!(
            classify(OutcomeEvidence {
                exit: Some(137),
                ..normal()
            }),
            LocalOutcome::Failed
        );
    }
}
