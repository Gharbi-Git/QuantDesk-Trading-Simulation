use quantdesk_strategy_runner::runtime::sandbox_lifecycle::{
    AttemptIdentity, LifecycleError, MAX_FENCE_GENERATION, QuiescenceEvidence, SandboxIdentity,
    SandboxLifecycle, SandboxPhase, StopReason,
};

fn attempt() -> AttemptIdentity {
    AttemptIdentity::new("execution-001", "attempt-001", "worker-linux-001", 1).unwrap()
}

fn sandbox() -> SandboxIdentity {
    SandboxIdentity::new(attempt(), "sandbox-001").unwrap()
}

fn reserved() -> SandboxLifecycle {
    SandboxLifecycle::new(attempt())
}

fn created() -> (SandboxLifecycle, SandboxIdentity) {
    let mut lifecycle = reserved();
    let identity = sandbox();

    lifecycle.begin_create().unwrap();

    lifecycle.observe_created(identity.clone()).unwrap();

    (lifecycle, identity)
}

fn running() -> (SandboxLifecycle, SandboxIdentity) {
    let (mut lifecycle, identity) = created();

    lifecycle.begin_start().unwrap();

    lifecycle.observe_started(&identity).unwrap();

    (lifecycle, identity)
}

fn exited(exit_code: i32) -> (SandboxLifecycle, SandboxIdentity) {
    let (mut lifecycle, identity) = running();

    lifecycle
        .observe_process_exit(&identity, exit_code)
        .unwrap();

    (lifecycle, identity)
}

fn quiescent() -> (SandboxLifecycle, SandboxIdentity) {
    let (mut lifecycle, identity) = exited(0);

    lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
        .unwrap();

    (lifecycle, identity)
}

#[test]
fn validates_attempt_identity() {
    let identity = attempt();

    assert_eq!(identity.execution_id(), "execution-001");

    assert_eq!(identity.attempt_id(), "attempt-001");

    assert_eq!(identity.worker_id(), "worker-linux-001");

    assert_eq!(identity.fence_generation(), 1);
}

#[test]
fn rejects_invalid_identity_fields() {
    for invalid in [
        "",
        "../escape",
        "invalid/id",
        "invalid id",
        "invalid\nid",
        "é",
    ] {
        assert!(AttemptIdentity::new(invalid, "attempt", "worker", 1,).is_err());

        assert!(AttemptIdentity::new("execution", invalid, "worker", 1,).is_err());

        assert!(AttemptIdentity::new("execution", "attempt", invalid, 1,).is_err());

        assert!(SandboxIdentity::new(attempt(), invalid,).is_err());
    }
}

#[test]
fn validates_fencing_generation_boundaries() {
    for valid in [1, MAX_FENCE_GENERATION] {
        assert!(AttemptIdentity::new("execution", "attempt", "worker", valid,).is_ok());
    }

    for invalid in [0, MAX_FENCE_GENERATION + 1, u64::MAX] {
        assert_eq!(
            AttemptIdentity::new("execution", "attempt", "worker", invalid,).unwrap_err(),
            LifecycleError::InvalidFenceGeneration
        );
    }
}

#[test]
fn starts_with_no_runtime_side_effects() {
    let lifecycle = reserved();

    assert_eq!(lifecycle.phase(), SandboxPhase::Reserved);

    assert_eq!(lifecycle.attempt(), &attempt());

    assert!(lifecycle.sandbox().is_none());

    assert!(lifecycle.stop_reason().is_none());

    assert!(!lifecycle.launch_requested());

    assert!(!lifecycle.launch_observed());

    assert!(lifecycle.exit_code().is_none());

    assert!(lifecycle.quiescence().is_none());
}

#[test]
fn completes_normal_sandbox_lifecycle() {
    let mut lifecycle = reserved();
    let identity = sandbox();

    lifecycle.begin_create().unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Creating);

    lifecycle.observe_created(identity.clone()).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Created);

    assert_eq!(lifecycle.sandbox(), Some(&identity));

    assert_eq!(identity.runtime_id(), "sandbox-001");

    lifecycle.begin_start().unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Starting);

    assert!(lifecycle.launch_requested());

    assert!(!lifecycle.launch_observed());

    lifecycle.observe_started(&identity).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Running);

    assert!(lifecycle.launch_observed());

    lifecycle.observe_process_exit(&identity, 0).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::ProcessExited);

    assert_eq!(lifecycle.exit_code(), Some(0));

    lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
        .unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Quiescent);

    lifecycle.begin_remove().unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Removing);

    lifecycle.observe_removed(&identity).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Removed);

    assert!(lifecycle.phase().is_closed());

    assert_eq!(lifecycle.exit_code(), Some(0));

    assert_eq!(
        lifecycle.quiescence(),
        Some(QuiescenceEvidence::AllProcessesStopped)
    );

    assert!(lifecycle.stop_reason().is_none());
}

#[test]
fn preserves_nonzero_exit_without_inferred_failure() {
    let (mut lifecycle, identity) = exited(137);

    assert_eq!(lifecycle.exit_code(), Some(137));

    // Exit code 137 alone does not establish an
    // independently verified memory-limit stop.
    assert!(lifecycle.stop_reason().is_none());

    lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
        .unwrap();

    lifecycle.begin_remove().unwrap();

    lifecycle.observe_removed(&identity).unwrap();

    assert_eq!(lifecycle.exit_code(), Some(137));
}

#[test]
fn rejects_creation_more_than_once() {
    let mut lifecycle = reserved();

    lifecycle.begin_create().unwrap();

    assert!(lifecycle.begin_create().is_err());

    lifecycle.observe_created(sandbox()).unwrap();

    assert!(lifecycle.begin_create().is_err());

    assert_eq!(lifecycle.phase(), SandboxPhase::Created);
}

#[test]
fn rejects_start_without_created_sandbox() {
    let mut lifecycle = reserved();

    assert!(lifecycle.begin_start().is_err());

    lifecycle.begin_create().unwrap();

    assert!(lifecycle.begin_start().is_err());

    assert!(!lifecycle.launch_requested());
}

#[test]
fn rejects_duplicate_launch() {
    let (mut lifecycle, identity) = created();

    lifecycle.begin_start().unwrap();

    assert!(lifecycle.begin_start().is_err());

    lifecycle.observe_started(&identity).unwrap();

    assert!(lifecycle.begin_start().is_err());

    assert_eq!(lifecycle.phase(), SandboxPhase::Running);
}

#[test]
fn allows_abort_before_creation_only() {
    let mut lifecycle = reserved();

    lifecycle.abort_before_creation().unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::AbortedBeforeCreation);

    assert!(lifecycle.phase().is_closed());

    assert!(lifecycle.begin_create().is_err());

    let mut pending = reserved();

    pending.begin_create().unwrap();

    assert!(pending.abort_before_creation().is_err());

    assert_eq!(pending.phase(), SandboxPhase::Creating);
}

#[test]
fn stop_before_creation_prevents_sandbox_allocation() {
    let mut lifecycle = reserved();

    let reason = lifecycle.request_stop(StopReason::UserCancelled).unwrap();

    assert_eq!(reason, StopReason::UserCancelled);

    assert_eq!(
        lifecycle.begin_create().unwrap_err(),
        LifecycleError::StopAlreadyLatched
    );

    lifecycle.abort_before_creation().unwrap();

    assert_eq!(lifecycle.stop_reason(), Some(StopReason::UserCancelled));
}

#[test]
fn stop_during_creation_prevents_launch() {
    let mut lifecycle = reserved();
    let identity = sandbox();

    lifecycle.begin_create().unwrap();

    lifecycle
        .request_stop(StopReason::DeadlineExceeded)
        .unwrap();

    lifecycle.observe_created(identity.clone()).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Created);

    assert_eq!(
        lifecycle.begin_start().unwrap_err(),
        LifecycleError::StopAlreadyLatched
    );

    assert!(!lifecycle.launch_requested());

    lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::NeverStarted)
        .unwrap();

    lifecycle.begin_remove().unwrap();

    lifecycle.observe_removed(&identity).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Removed);

    assert!(!lifecycle.launch_observed());
}

#[test]
fn stop_racing_with_launch_never_restores_running() {
    let (mut lifecycle, identity) = created();

    lifecycle.begin_start().unwrap();

    lifecycle.request_stop(StopReason::UserCancelled).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Stopping);

    lifecycle.observe_started(&identity).unwrap();

    assert!(lifecycle.launch_observed());

    assert_eq!(lifecycle.phase(), SandboxPhase::Stopping);

    assert!(lifecycle.begin_start().is_err());

    lifecycle.observe_process_exit(&identity, 143).unwrap();

    assert_eq!(lifecycle.stop_reason(), Some(StopReason::UserCancelled));

    lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
        .unwrap();

    lifecycle.begin_remove().unwrap();

    lifecycle.observe_removed(&identity).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Removed);
}

#[test]
fn first_stop_reason_is_immutable() {
    let (mut lifecycle, _) = running();

    assert_eq!(
        lifecycle.request_stop(StopReason::UserCancelled,).unwrap(),
        StopReason::UserCancelled
    );

    for subsequent in [
        StopReason::DeadlineExceeded,
        StopReason::ResourceLimit,
        StopReason::PolicyRevoked,
        StopReason::InfrastructureFailure,
    ] {
        assert_eq!(
            lifecycle.request_stop(subsequent).unwrap(),
            StopReason::UserCancelled
        );
    }

    assert_eq!(lifecycle.stop_reason(), Some(StopReason::UserCancelled));

    assert_eq!(lifecycle.phase(), SandboxPhase::Stopping);
}

#[test]
fn stop_after_main_process_exit_is_preserved() {
    let (mut lifecycle, identity) = exited(0);

    lifecycle.request_stop(StopReason::UserCancelled).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Stopping);

    lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
        .unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Quiescent);

    assert_eq!(lifecycle.stop_reason(), Some(StopReason::UserCancelled));

    assert_eq!(lifecycle.exit_code(), Some(0));
}

#[test]
fn accepts_fast_process_exit_before_start_observation() {
    let (mut lifecycle, identity) = created();

    lifecycle.begin_start().unwrap();

    lifecycle.observe_process_exit(&identity, 0).unwrap();

    assert!(lifecycle.launch_requested());

    assert!(lifecycle.launch_observed());

    assert_eq!(lifecycle.phase(), SandboxPhase::ProcessExited);

    lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
        .unwrap();
}

#[test]
fn accepts_identical_repeated_exit_observation() {
    let (mut lifecycle, identity) = exited(7);

    lifecycle.observe_process_exit(&identity, 7).unwrap();

    assert_eq!(lifecycle.exit_code(), Some(7));

    assert_eq!(lifecycle.phase(), SandboxPhase::ProcessExited);
}

#[test]
fn conflicting_exit_observation_requires_reconciliation() {
    let (mut lifecycle, identity) = exited(7);

    let error = lifecycle.observe_process_exit(&identity, 0).unwrap_err();

    assert_eq!(error, LifecycleError::ConflictingEvidence);

    assert_eq!(lifecycle.exit_code(), Some(7));

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);
}

#[test]
fn process_exit_alone_does_not_permit_removal() {
    let (mut lifecycle, identity) = exited(0);

    assert!(lifecycle.begin_remove().is_err());

    assert!(lifecycle.quiescence().is_none());

    lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
        .unwrap();

    lifecycle.begin_remove().unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Removing);
}

#[test]
fn permits_verified_cleanup_without_launch() {
    let (mut lifecycle, identity) = created();

    lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::NeverStarted)
        .unwrap();

    assert!(!lifecycle.launch_requested());

    assert!(!lifecycle.launch_observed());

    assert!(lifecycle.exit_code().is_none());

    lifecycle.begin_remove().unwrap();

    lifecycle.observe_removed(&identity).unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::Removed);
}

#[test]
fn rejects_no_launch_evidence_after_observed_execution() {
    let (mut lifecycle, identity) = exited(0);

    let error = lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::NeverStarted)
        .unwrap_err();

    assert_eq!(error, LifecycleError::ConflictingEvidence);

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);
}

#[test]
fn rejects_claimed_quiescence_without_exit_evidence() {
    let (mut lifecycle, identity) = created();

    lifecycle.begin_start().unwrap();

    let error = lifecycle
        .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
        .unwrap_err();

    assert_eq!(error, LifecycleError::ConflictingEvidence);

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);
}

#[test]
fn rejects_removal_observation_before_removal_intent() {
    let (mut lifecycle, identity) = quiescent();

    assert!(lifecycle.observe_removed(&identity).is_err());

    assert_eq!(lifecycle.phase(), SandboxPhase::Quiescent);

    lifecycle.begin_remove().unwrap();

    lifecycle.observe_removed(&identity).unwrap();
}

#[test]
fn rejects_observations_from_different_sandbox() {
    let (mut lifecycle, _) = running();

    let wrong = SandboxIdentity::new(attempt(), "different-sandbox").unwrap();

    assert_eq!(
        lifecycle.observe_process_exit(&wrong, 0,).unwrap_err(),
        LifecycleError::IdentityMismatch
    );

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);

    assert!(lifecycle.exit_code().is_none());
}

#[test]
fn rejects_observations_with_stale_fence() {
    let current =
        AttemptIdentity::new("execution-001", "attempt-001", "worker-linux-001", 2).unwrap();

    let mut lifecycle = SandboxLifecycle::new(current.clone());

    let current_sandbox = SandboxIdentity::new(current, "sandbox-001").unwrap();

    lifecycle.begin_create().unwrap();

    lifecycle.observe_created(current_sandbox).unwrap();

    lifecycle.begin_start().unwrap();

    // sandbox() contains fencing generation 1.
    let stale = sandbox();

    assert_eq!(
        lifecycle.observe_started(&stale).unwrap_err(),
        LifecycleError::IdentityMismatch
    );

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);
}

#[test]
fn rejects_wrong_attempt_on_creation() {
    let mut lifecycle = reserved();

    lifecycle.begin_create().unwrap();

    let wrong_attempt =
        AttemptIdentity::new("execution-001", "different-attempt", "worker-linux-001", 1).unwrap();

    let wrong = SandboxIdentity::new(wrong_attempt, "sandbox-001").unwrap();

    assert_eq!(
        lifecycle.observe_created(wrong).unwrap_err(),
        LifecycleError::IdentityMismatch
    );

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);

    assert!(lifecycle.sandbox().is_none());
}

#[test]
fn rejects_conflicting_created_sandbox_identity() {
    let (mut lifecycle, original) = created();

    let conflicting = SandboxIdentity::new(attempt(), "second-sandbox").unwrap();

    assert_eq!(
        lifecycle.observe_created(conflicting).unwrap_err(),
        LifecycleError::ConflictingEvidence
    );

    assert_eq!(lifecycle.sandbox(), Some(&original));

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);
}

#[test]
fn uncertain_creation_cannot_be_retried() {
    let mut lifecycle = reserved();

    lifecycle.begin_create().unwrap();

    lifecycle.mark_uncertain().unwrap();

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);

    assert!(lifecycle.begin_create().is_err());

    assert!(lifecycle.observe_created(sandbox()).is_err());

    assert!(lifecycle.abort_before_creation().is_err());

    assert!(!lifecycle.phase().is_closed());
}

#[test]
fn uncertain_start_cannot_resume_normal_lifecycle() {
    let (mut lifecycle, identity) = created();

    lifecycle.begin_start().unwrap();

    lifecycle.mark_uncertain().unwrap();

    assert!(lifecycle.begin_start().is_err());

    assert!(lifecycle.observe_started(&identity).is_err());

    assert!(lifecycle.observe_process_exit(&identity, 0,).is_err());

    assert!(lifecycle.begin_remove().is_err());

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);
}

#[test]
fn uncertain_removal_cannot_be_marked_removed() {
    let (mut lifecycle, identity) = quiescent();

    lifecycle.begin_remove().unwrap();

    lifecycle.mark_uncertain().unwrap();

    assert!(lifecycle.observe_removed(&identity).is_err());

    assert_eq!(lifecycle.phase(), SandboxPhase::ReconciliationRequired);

    assert!(!lifecycle.phase().is_closed());
}

#[test]
fn closed_lifecycle_cannot_be_reopened() {
    let (mut lifecycle, identity) = quiescent();

    lifecycle.begin_remove().unwrap();

    lifecycle.observe_removed(&identity).unwrap();

    assert!(lifecycle.begin_create().is_err());

    assert!(lifecycle.begin_start().is_err());

    assert!(lifecycle.request_stop(StopReason::UserCancelled,).is_err());

    assert!(lifecycle.mark_uncertain().is_err());

    assert_eq!(lifecycle.phase(), SandboxPhase::Removed);
}
