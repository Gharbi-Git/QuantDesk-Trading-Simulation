use std::cell::RefCell;
use std::collections::VecDeque;
use std::rc::Rc;
use std::time::{Duration, Instant};

use quantdesk_strategy_runner::runtime::sandbox_lifecycle::{
    AttemptIdentity, LifecycleError, QuiescenceEvidence, SandboxIdentity, SandboxPhase, StopReason,
};

use quantdesk_strategy_runner::runtime::sandbox_runtime::{
    RuntimeError, RuntimeObservation, RuntimeResult, RuntimeState, SandboxRuntime,
};

use quantdesk_strategy_runner::runtime::sandbox_specification::{
    ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
    EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES, RESOURCE_PROFILE_ID,
    STANDARD_SCRIPT_LIMITS, SandboxSpecification, SourceSelection,
};

use quantdesk_strategy_runner::runtime::sandbox_supervisor::{SandboxSupervisor, SupervisorError};

use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, validate_source_archive,
};

use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;

use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

use serde_json::json;

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

fn attempt() -> AttemptIdentity {
    AttemptIdentity::new("execution-001", "attempt-001", "worker-linux-001", 1).unwrap()
}

fn identity() -> SandboxIdentity {
    SandboxIdentity::new(attempt(), "sandbox-001").unwrap()
}

fn stale_identity() -> SandboxIdentity {
    let stale_attempt =
        AttemptIdentity::new("execution-001", "attempt-001", "worker-linux-001", 2).unwrap();

    SandboxIdentity::new(stale_attempt, "sandbox-001").unwrap()
}

fn budget() -> Instant {
    Instant::now() + Duration::from_secs(60)
}

fn specification() -> SandboxSpecification {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    // Test-only image identities.
    // They do not identify actual approved images.

    let environment = EnvironmentIdentity {
        profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

        environment_id: ENVIRONMENT_ID.to_owned(),

        version: ENVIRONMENT_VERSION.to_owned(),

        digest: format!("sha256:{}", "a".repeat(64)),

        python_version: "3.12.0".to_owned(),
    };

    let approved =
        ApprovedEnvironment::new(environment, &format!("sha256:{}", "b".repeat(64))).unwrap();

    let parameters = json!({});

    let request = LaunchRequest {
        attempt: attempt(),

        mode: "SCRIPT",

        source: SourceSelection {
            archive_digest: workspace.digest(),
            entry_point_file_id: "main",
            entry_point_path: "main.py",
        },

        environment: approved.identity(),

        resource_profile_id: RESOURCE_PROFILE_ID,

        policy_version: POLICY_VERSION,

        limits: STANDARD_SCRIPT_LIMITS,

        parameters: &parameters,

        datasets: &[],

        required_capabilities: &REQUIRED_CAPABILITIES,
    };

    SandboxSpecification::new(request, &approved, &workspace).unwrap()
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Operation {
    Create,
    VerifyReady,
    Start,
    Inspect,
    Terminate,
    Remove,
}

type Step = (Operation, RuntimeResult<RuntimeObservation>);

type Script = Rc<RefCell<VecDeque<Step>>>;

/// Test-only backend with strictly ordered operations.
///
/// Every unexpected operation panics, including
/// accidental retries and out-of-order calls.
#[derive(Debug)]
struct ScriptedRuntime {
    steps: Script,
}

impl ScriptedRuntime {
    fn next(&self, operation: Operation, deadline: Instant) -> RuntimeResult<RuntimeObservation> {
        assert!(
            deadline > Instant::now(),
            "Expired deadline reached simulated backend."
        );

        let (expected, result) = self
            .steps
            .borrow_mut()
            .pop_front()
            .expect("Unexpected runtime operation.");

        assert_eq!(operation, expected, "Runtime operation order mismatch.");

        result
    }

    fn verify_specification(specification: &SandboxSpecification) {
        assert_eq!(specification.attempt(), &attempt());

        assert_eq!(specification.entry_point_path(), "main.py");

        assert_eq!(specification.limits(), STANDARD_SCRIPT_LIMITS);
    }
}

impl SandboxRuntime for ScriptedRuntime {
    fn create(
        &mut self,
        specification: &SandboxSpecification,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation> {
        Self::verify_specification(specification);

        self.next(Operation::Create, deadline)
    }

    fn verify_ready(
        &mut self,
        sandbox: &SandboxIdentity,
        specification: &SandboxSpecification,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation> {
        assert_eq!(sandbox, &identity());

        Self::verify_specification(specification);

        self.next(Operation::VerifyReady, deadline)
    }

    fn start(
        &mut self,
        sandbox: &SandboxIdentity,
        specification: &SandboxSpecification,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation> {
        assert_eq!(sandbox, &identity());

        Self::verify_specification(specification);

        self.next(Operation::Start, deadline)
    }

    fn inspect(
        &mut self,
        sandbox: &SandboxIdentity,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation> {
        assert_eq!(sandbox, &identity());

        self.next(Operation::Inspect, deadline)
    }

    fn terminate(
        &mut self,
        sandbox: &SandboxIdentity,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation> {
        assert_eq!(sandbox, &identity());

        self.next(Operation::Terminate, deadline)
    }

    fn remove(
        &mut self,
        sandbox: &SandboxIdentity,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation> {
        assert_eq!(sandbox, &identity());

        self.next(Operation::Remove, deadline)
    }
}

fn success(operation: Operation, state: RuntimeState) -> Step {
    (operation, Ok(RuntimeObservation::new(identity(), state)))
}

fn failure(operation: Operation, error: RuntimeError) -> Step {
    (operation, Err(error))
}

fn creation() -> Step {
    success(Operation::Create, RuntimeState::NeverStarted)
}

fn verification() -> Step {
    success(Operation::VerifyReady, RuntimeState::NeverStarted)
}

fn startup() -> Step {
    success(Operation::Start, RuntimeState::Running)
}

fn removal() -> Step {
    success(Operation::Remove, RuntimeState::Removed)
}

struct Scenario {
    supervisor: SandboxSupervisor<ScriptedRuntime>,

    steps: Script,
}

impl Scenario {
    fn new(steps: Vec<Step>) -> Self {
        let steps = Rc::new(RefCell::new(steps.into_iter().collect()));

        let runtime = ScriptedRuntime {
            steps: Rc::clone(&steps),
        };

        let supervisor = SandboxSupervisor::new(specification(), runtime);

        Self { supervisor, steps }
    }

    fn prepare(&mut self) {
        self.supervisor.prepare(budget()).unwrap();

        assert_eq!(self.supervisor.lifecycle().phase(), SandboxPhase::Created);
    }

    fn start(&mut self) {
        self.supervisor.start(budget()).unwrap();
    }

    fn poll(&mut self) {
        self.supervisor.poll(budget()).unwrap();
    }

    fn remove(&mut self) {
        self.supervisor.remove(budget()).unwrap();

        assert_eq!(self.supervisor.lifecycle().phase(), SandboxPhase::Removed);
    }

    fn assert_quarantined(&mut self) {
        assert_eq!(
            self.supervisor.lifecycle().phase(),
            SandboxPhase::ReconciliationRequired
        );

        assert!(self.supervisor.prepare(budget()).is_err());

        assert!(self.supervisor.start(budget()).is_err());

        assert!(self.supervisor.poll(budget()).is_err());

        assert!(self.supervisor.remove(budget()).is_err());

        assert!(
            self.supervisor
                .stop(StopReason::InfrastructureFailure, budget(),)
                .is_err()
        );

        assert_eq!(
            self.supervisor.lifecycle().phase(),
            SandboxPhase::ReconciliationRequired
        );
    }

    fn finish(&self) {
        assert!(
            self.steps.borrow().is_empty(),
            "Expected runtime operations were not executed."
        );
    }
}

#[test]
fn completes_normal_runtime_lifecycle() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        startup(),
        success(Operation::Inspect, RuntimeState::Running),
        success(
            Operation::Inspect,
            RuntimeState::ProcessExited { exit_code: 0 },
        ),
        success(Operation::Inspect, RuntimeState::Quiescent { exit_code: 0 }),
        removal(),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::Running
    );

    scenario.poll();

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::Running
    );

    scenario.poll();

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::ProcessExited
    );

    assert!(scenario.supervisor.remove(budget()).is_err());

    scenario.poll();

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::Quiescent
    );

    scenario.remove();

    assert_eq!(scenario.supervisor.lifecycle().exit_code(), Some(0));

    scenario.finish();
}

#[test]
fn accepts_fast_exit_with_verified_quiescence() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        success(Operation::Start, RuntimeState::Quiescent { exit_code: 7 }),
        removal(),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::Quiescent
    );

    assert!(scenario.supervisor.lifecycle().launch_observed());

    assert_eq!(scenario.supervisor.lifecycle().exit_code(), Some(7));

    assert!(scenario.supervisor.lifecycle().stop_reason().is_none());

    scenario.remove();
    scenario.finish();
}

#[test]
fn creation_failure_is_not_automatically_retried() {
    let mut scenario = Scenario::new(vec![failure(
        Operation::Create,
        RuntimeError::UncertainOutcome,
    )]);

    assert_eq!(
        scenario.supervisor.prepare(budget()).unwrap_err(),
        SupervisorError::Runtime(RuntimeError::UncertainOutcome)
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn rejects_created_sandbox_with_wrong_attempt() {
    let mut scenario = Scenario::new(vec![(
        Operation::Create,
        Ok(RuntimeObservation::new(
            stale_identity(),
            RuntimeState::NeverStarted,
        )),
    )]);

    assert_eq!(
        scenario.supervisor.prepare(budget()).unwrap_err(),
        SupervisorError::Lifecycle(LifecycleError::IdentityMismatch)
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn rejects_sandbox_already_running_after_creation() {
    let mut scenario = Scenario::new(vec![success(Operation::Create, RuntimeState::Running)]);

    assert_eq!(
        scenario.supervisor.prepare(budget()).unwrap_err(),
        SupervisorError::UnexpectedObservation
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn policy_verification_failure_prevents_launch() {
    let mut scenario = Scenario::new(vec![
        creation(),
        failure(Operation::VerifyReady, RuntimeError::PolicyMismatch),
    ]);

    scenario.prepare();

    assert_eq!(
        scenario.supervisor.start(budget()).unwrap_err(),
        SupervisorError::Runtime(RuntimeError::PolicyMismatch)
    );

    assert!(!scenario.supervisor.lifecycle().launch_requested());

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn rejects_wrong_identity_during_verification() {
    let mut scenario = Scenario::new(vec![
        creation(),
        (
            Operation::VerifyReady,
            Ok(RuntimeObservation::new(
                stale_identity(),
                RuntimeState::NeverStarted,
            )),
        ),
    ]);

    scenario.prepare();

    assert_eq!(
        scenario.supervisor.start(budget()).unwrap_err(),
        SupervisorError::Lifecycle(LifecycleError::IdentityMismatch)
    );

    assert!(!scenario.supervisor.lifecycle().launch_requested());

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn rejects_running_state_before_launch_intent() {
    let mut scenario = Scenario::new(vec![
        creation(),
        success(Operation::VerifyReady, RuntimeState::Running),
    ]);

    scenario.prepare();

    assert_eq!(
        scenario.supervisor.start(budget()).unwrap_err(),
        SupervisorError::UnexpectedObservation
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn startup_timeout_preserves_launch_intent() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        failure(Operation::Start, RuntimeError::DeadlineExceeded),
    ]);

    scenario.prepare();

    assert_eq!(
        scenario.supervisor.start(budget()).unwrap_err(),
        SupervisorError::Runtime(RuntimeError::DeadlineExceeded)
    );

    assert!(scenario.supervisor.lifecycle().launch_requested());

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn stop_before_creation_has_no_runtime_side_effect() {
    let mut scenario = Scenario::new(vec![]);

    let accepted = scenario
        .supervisor
        .stop(StopReason::UserCancelled, budget())
        .unwrap();

    assert_eq!(accepted, StopReason::UserCancelled);

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::AbortedBeforeCreation
    );

    assert!(scenario.supervisor.prepare(budget()).is_err());

    scenario.finish();
}

#[test]
fn stops_created_sandbox_without_launching() {
    let mut scenario = Scenario::new(vec![
        creation(),
        success(Operation::Terminate, RuntimeState::NeverStarted),
        removal(),
    ]);

    scenario.prepare();

    scenario
        .supervisor
        .stop(StopReason::UserCancelled, budget())
        .unwrap();

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::Quiescent
    );

    assert_eq!(
        scenario.supervisor.lifecycle().quiescence(),
        Some(QuiescenceEvidence::NeverStarted)
    );

    assert!(!scenario.supervisor.lifecycle().launch_requested());

    assert!(scenario.supervisor.start(budget()).is_err());

    scenario.remove();
    scenario.finish();
}

#[test]
fn stop_preserves_first_reason_until_verified_termination() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        startup(),
        success(Operation::Terminate, RuntimeState::Running),
        success(
            Operation::Inspect,
            RuntimeState::ProcessExited { exit_code: 143 },
        ),
        success(
            Operation::Terminate,
            RuntimeState::Quiescent { exit_code: 143 },
        ),
        removal(),
    ]);

    scenario.prepare();
    scenario.start();

    let first = scenario
        .supervisor
        .stop(StopReason::UserCancelled, budget())
        .unwrap();

    assert_eq!(first, StopReason::UserCancelled);

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::Stopping
    );

    assert!(scenario.supervisor.remove(budget()).is_err());

    scenario.poll();

    let second = scenario
        .supervisor
        .stop(StopReason::DeadlineExceeded, budget())
        .unwrap();

    assert_eq!(second, StopReason::UserCancelled);

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::Quiescent
    );

    scenario.remove();
    scenario.finish();
}

#[test]
fn main_process_exit_does_not_allow_removal() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        success(
            Operation::Start,
            RuntimeState::ProcessExited { exit_code: 0 },
        ),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::ProcessExited
    );

    assert!(scenario.supervisor.remove(budget()).is_err());

    assert!(scenario.supervisor.lifecycle().quiescence().is_none());

    scenario.finish();
}

#[test]
fn conflicting_exit_evidence_requires_reconciliation() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        success(
            Operation::Start,
            RuntimeState::ProcessExited { exit_code: 7 },
        ),
        success(Operation::Inspect, RuntimeState::Quiescent { exit_code: 0 }),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.poll(budget()).unwrap_err(),
        SupervisorError::Lifecycle(LifecycleError::ConflictingEvidence)
    );

    assert_eq!(scenario.supervisor.lifecycle().exit_code(), Some(7));

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn rejects_runtime_observation_with_stale_fence() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        startup(),
        (
            Operation::Inspect,
            Ok(RuntimeObservation::new(
                stale_identity(),
                RuntimeState::Quiescent { exit_code: 0 },
            )),
        ),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.poll(budget()).unwrap_err(),
        SupervisorError::Lifecycle(LifecycleError::IdentityMismatch)
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn unexpected_sandbox_disappearance_is_not_success() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        startup(),
        success(Operation::Inspect, RuntimeState::Removed),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.poll(budget()).unwrap_err(),
        SupervisorError::UnexpectedObservation
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn removal_failure_requires_reconciliation() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        success(Operation::Start, RuntimeState::Quiescent { exit_code: 0 }),
        failure(Operation::Remove, RuntimeError::UncertainOutcome),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.remove(budget()).unwrap_err(),
        SupervisorError::Runtime(RuntimeError::UncertainOutcome)
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn removal_requires_verified_absence() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        success(Operation::Start, RuntimeState::Quiescent { exit_code: 0 }),
        success(Operation::Remove, RuntimeState::Quiescent { exit_code: 0 }),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.remove(budget()).unwrap_err(),
        SupervisorError::UnexpectedObservation
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn expired_creation_deadline_prevents_runtime_call() {
    let mut scenario = Scenario::new(vec![]);

    assert_eq!(
        scenario.supervisor.prepare(Instant::now()).unwrap_err(),
        SupervisorError::DeadlineElapsed
    );

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::Reserved
    );

    scenario.finish();
}

#[test]
fn expired_active_deadline_requires_reconciliation() {
    let mut scenario = Scenario::new(vec![creation(), verification(), startup()]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.poll(Instant::now()).unwrap_err(),
        SupervisorError::DeadlineElapsed
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn rejects_duplicate_creation_and_launch() {
    let mut scenario = Scenario::new(vec![creation(), verification(), startup()]);

    scenario.prepare();

    assert!(scenario.supervisor.prepare(budget()).is_err());

    scenario.start();

    assert!(scenario.supervisor.start(budget()).is_err());

    assert_eq!(
        scenario.supervisor.lifecycle().phase(),
        SandboxPhase::Running
    );

    scenario.finish();
}

#[test]
fn rejects_never_started_after_observed_launch() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        startup(),
        success(Operation::Terminate, RuntimeState::NeverStarted),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario
            .supervisor
            .stop(StopReason::UserCancelled, budget(),)
            .unwrap_err(),
        SupervisorError::Lifecycle(LifecycleError::ConflictingEvidence)
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn rejects_running_observation_after_process_exit() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        success(
            Operation::Start,
            RuntimeState::ProcessExited { exit_code: 0 },
        ),
        success(Operation::Inspect, RuntimeState::Running),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.poll(budget()).unwrap_err(),
        SupervisorError::UnexpectedObservation
    );

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn inspection_failure_does_not_prove_termination() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        startup(),
        failure(Operation::Inspect, RuntimeError::Unavailable),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario.supervisor.poll(budget()).unwrap_err(),
        SupervisorError::Runtime(RuntimeError::Unavailable)
    );

    assert!(scenario.supervisor.lifecycle().quiescence().is_none());

    scenario.assert_quarantined();
    scenario.finish();
}

#[test]
fn termination_failure_preserves_stop_reason() {
    let mut scenario = Scenario::new(vec![
        creation(),
        verification(),
        startup(),
        failure(Operation::Terminate, RuntimeError::UncertainOutcome),
    ]);

    scenario.prepare();
    scenario.start();

    assert_eq!(
        scenario
            .supervisor
            .stop(StopReason::PolicyRevoked, budget(),)
            .unwrap_err(),
        SupervisorError::Runtime(RuntimeError::UncertainOutcome)
    );

    assert_eq!(
        scenario.supervisor.lifecycle().stop_reason(),
        Some(StopReason::PolicyRevoked)
    );

    scenario.assert_quarantined();
    scenario.finish();
}
