//! Asynchronous orchestration of one owned native
//! reference execution attempt.
//!
//! OwnedReferenceAttempt remains the sole authority
//! over the sandbox lifecycle and native resources.
//!
//! Source-volume preservation is verified separately
//! after independently established sandbox removal.
//!
//! This supervisor does not authorize arbitrary Python,
//! publish QEC outcomes or implement an independent
//! host watchdog.

use std::error::Error;
use std::fmt;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};

use super::docker_container::CreationRequest;

use super::docker_engine::verify_engine;

use super::docker_source::{
    PreparedSourceBinding, SourceBindingError, SourceVolumePlan, TrustedStagingReceipt,
    verify_source_volume_document,
};

use super::docker_start::ReferenceExit;

use super::docker_transport::DockerTransport;

use super::owned_reference_attempt::{
    OwnedAttemptError, OwnedReferenceAttempt, ReferenceRunRequest,
};

use super::owned_termination::TerminationDeadlines;
use super::sandbox_lifecycle::{SandboxLifecycle, SandboxPhase};

const QUIESCENCE_POLL_INTERVAL: Duration = Duration::from_millis(50);
const MAX_TERMINATION_RESERVE: Duration = Duration::from_secs(15);

/// Split the caller's post-execution budget without extending either
/// absolute deadline.
fn split_termination_deadlines(
    execution_deadline: Instant,
    cleanup_deadline: Instant,
) -> ReferenceSupervisionResult<TerminationDeadlines> {
    let available = cleanup_deadline
        .checked_duration_since(execution_deadline)
        .ok_or(ReferenceSupervisionError::InvalidCleanupDeadline)?;

    let reserve = (available / 2).min(MAX_TERMINATION_RESERVE);

    if reserve.is_zero() {
        return Err(ReferenceSupervisionError::InvalidCleanupDeadline);
    }

    let termination_deadline = execution_deadline
        .checked_add(reserve)
        .ok_or(ReferenceSupervisionError::InvalidCleanupDeadline)?;

    if termination_deadline >= cleanup_deadline {
        return Err(ReferenceSupervisionError::InvalidCleanupDeadline);
    }

    TerminationDeadlines::new(execution_deadline, termination_deadline)
        .map_err(|_| ReferenceSupervisionError::InvalidCleanupDeadline)
}

// ---------------------------------------------------------------------
// Supervision stages
// ---------------------------------------------------------------------

/// Identifies the orchestration operation that failed.
///
/// These stages are diagnostic information, not an
/// independent sandbox lifecycle.

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ReferenceSupervisionStage {
    Reservation,

    Preparation,

    Execution,

    PrelaunchCleanup,

    Quiescence,

    RemovalRequest,

    RemovalVerification,

    SourcePreservation,
}

// ---------------------------------------------------------------------
// Supervision errors
// ---------------------------------------------------------------------

#[derive(Debug)]
pub enum ReferenceSupervisionError {
    AlreadyInvoked,

    CancelledBeforePreparation,

    ExecutionDeadlineElapsed,

    InvalidCleanupDeadline,

    UnexpectedFinalPhase(SandboxPhase),

    Operation {
        stage: ReferenceSupervisionStage,
        error: OwnedAttemptError,
    },

    SourceVerification {
        stage: ReferenceSupervisionStage,
        error: SourceBindingError,
    },
}

impl fmt::Display for ReferenceSupervisionError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::AlreadyInvoked => {
                formatter.write_str("Native reference supervision was already invoked.")
            }

            Self::CancelledBeforePreparation => {
                formatter.write_str("Native reference execution was cancelled before preparation.")
            }

            Self::ExecutionDeadlineElapsed => {
                formatter.write_str("Native reference execution deadline elapsed.")
            }

            Self::InvalidCleanupDeadline => {
                formatter.write_str("Cleanup deadline must follow the execution deadline.")
            }

            Self::UnexpectedFinalPhase(phase) => {
                write!(
                    formatter,
                    "Unexpected final native sandbox phase: {phase:?}"
                )
            }

            Self::Operation { stage, error } => {
                write!(
                    formatter,
                    "Native reference supervision failed during {stage:?}: {error}"
                )
            }

            Self::SourceVerification { stage, error } => {
                write!(
                    formatter,
                    "Native source verification failed during {stage:?}: {error}"
                )
            }
        }
    }
}

impl Error for ReferenceSupervisionError {
    fn source(&self) -> Option<&(dyn Error + 'static)> {
        match self {
            Self::Operation { error, .. } => Some(error),

            Self::SourceVerification { error, .. } => Some(error),

            _ => None,
        }
    }
}

pub type ReferenceSupervisionResult<T> = Result<T, ReferenceSupervisionError>;

fn operation_error(
    stage: ReferenceSupervisionStage,
    error: OwnedAttemptError,
) -> ReferenceSupervisionError {
    ReferenceSupervisionError::Operation { stage, error }
}

fn source_error(
    stage: ReferenceSupervisionStage,
    error: SourceBindingError,
) -> ReferenceSupervisionError {
    ReferenceSupervisionError::SourceVerification { stage, error }
}

// ---------------------------------------------------------------------
// Reconciliation classification
// ---------------------------------------------------------------------

/// Sandbox closure and source preservation are
/// separate evidence requirements.
///
/// A removed sandbox must never be reopened simply
/// because its source volume could not be verified.
fn requires_reconciliation(invoked: bool, phase: SandboxPhase, source_verified: bool) -> bool {
    if !invoked {
        return false;
    }

    match phase {
        SandboxPhase::AbortedBeforeCreation => false,

        SandboxPhase::Removed => !source_verified,

        _ => true,
    }
}

// ---------------------------------------------------------------------
// Post-removal source preservation
// ---------------------------------------------------------------------

fn check_source_deadline(deadline: Instant) -> Result<(), SourceBindingError> {
    if Instant::now() >= deadline {
        Err(SourceBindingError::DeadlineExceeded)
    } else {
        Ok(())
    }
}

/// Validates the independently observed source-volume
/// response using the original immutable plan and
/// trusted staging receipt.
///
/// Unexpected diagnostic output is rejected even
/// when the Docker operation reported success.
fn verify_preservation_document(
    stdout: &[u8],
    stderr: &[u8],
    plan: SourceVolumePlan,
    receipt: &TrustedStagingReceipt,
) -> Result<PreparedSourceBinding, SourceBindingError> {
    if !stderr.is_empty() {
        return Err(SourceBindingError::InvalidResponse(
            "Unexpected source-volume inspection diagnostic output.",
        ));
    }

    verify_source_volume_document(stdout, plan, receipt)
}

/// Independently verifies the expected Docker engine
/// and its native cgroup driver.
async fn verify_preservation_engine(
    transport: &DockerTransport,
    engine_id: &str,
    expected_driver: &str,
    deadline: Instant,
) -> Result<(), SourceBindingError> {
    check_source_deadline(deadline)?;

    let engine = verify_engine(transport, engine_id, deadline).await?;

    if engine.cgroup_driver() != expected_driver {
        return Err(SourceBindingError::PolicyMismatch(
            "Docker cgroup driver changed during source verification.",
        ));
    }

    check_source_deadline(deadline)?;

    Ok(())
}

/// Reinspects the exact expected source volume after
/// sandbox removal has already been established.
///
/// This function:
///
/// - Does not allocate source volumes.
/// - Does not remove source volumes.
/// - Does not recreate missing source volumes.
/// - Does not retry uncertain operations.
/// - Does not trust researcher-provided volume names.
///
/// The returned binding proves matching metadata
/// under the trusted-provisioner assumptions.
///
/// Docker volume metadata cannot independently prove
/// that the volume was never replaced or that its
/// file contents remain byte-for-byte unchanged.
async fn verify_preserved_source(
    transport: &DockerTransport,
    plan: SourceVolumePlan,
    receipt: &TrustedStagingReceipt,
    expected_driver: &str,
    deadline: Instant,
) -> Result<PreparedSourceBinding, SourceBindingError> {
    check_source_deadline(deadline)?;

    // Verify the expected engine before trusting
    // the independent volume inspection.
    verify_preservation_engine(transport, plan.engine_id(), expected_driver, deadline).await?;

    // Inspect the deterministic volume derived
    // from the original fenced execution attempt.
    let output = transport.inspect_source_volume(&plan, deadline).await?;

    check_source_deadline(deadline)?;

    // Independently validate:
    //
    // - Exact volume name.
    // - Local driver.
    // - Local scope.
    // - Absence of custom driver options.
    // - Ownership labels.
    // - Engine and attempt identity.
    // - Fencing generation.
    // - Archive digest and entry-point identity.
    // - Trusted staging receipt.
    let binding = verify_preservation_document(output.stdout(), output.stderr(), plan, receipt)?;

    // Confirm that the same expected engine and
    // driver remain available after inspection.
    verify_preservation_engine(
        transport,
        binding.plan().engine_id(),
        expected_driver,
        deadline,
    )
    .await?;

    check_source_deadline(deadline)?;

    Ok(binding)
}

// ---------------------------------------------------------------------
// Native asynchronous supervisor
// ---------------------------------------------------------------------

/// Coordinates one immutable native reference attempt.
///
/// The creation request is consumed exactly once before
/// external operations begin.
///
/// Lifecycle transitions remain exclusively owned by
/// OwnedReferenceAttempt.
///
/// Source preservation evidence is retained separately
/// from the closed native sandbox lifecycle.
///
/// No external mutation is automatically retried.
/// Failed or abandoned attempts must be retained for
/// separately authorized reconciliation.
///
/// The caller must not abort the supervision future as
/// a substitute for cooperative cancellation.
///
/// Dropping a future does not establish infrastructure
/// cleanup or source preservation.
///
/// An independent watchdog and durable recovery authority
/// remain required before production execution.
pub struct OwnedReferenceSupervisor<'a> {
    request: Option<CreationRequest<'a>>,

    attempt: OwnedReferenceAttempt,

    source_preservation: Option<PreparedSourceBinding>,
    environment_digest: String,
    runtime_image_id: String,
}

impl<'a> OwnedReferenceSupervisor<'a> {
    /// Constructs a new unused execution reservation.
    ///
    /// No Docker or native filesystem operation occurs.
    pub fn new(request: CreationRequest<'a>) -> ReferenceSupervisionResult<Self> {
        if !request
            .source_plan
            .matches_specification(request.specification)
        {
            return Err(operation_error(
                ReferenceSupervisionStage::Reservation,
                OwnedAttemptError::InvalidBinding,
            ));
        }

        let lifecycle = SandboxLifecycle::new(request.specification.attempt().clone());

        let attempt = OwnedReferenceAttempt::new(lifecycle, &request.source_plan)
            .map_err(|error| operation_error(ReferenceSupervisionStage::Reservation, error))?;

        Ok(Self {
            environment_digest: request.specification.environment().digest.clone(),
            runtime_image_id: request.specification.image_id().to_owned(),
            request: Some(request),

            attempt,

            source_preservation: None,
        })
    }

    pub(crate) fn bind_gate_lease(
        &mut self,
        permit: crate::worker::lease_guard::LeasePermit,
    ) -> ReferenceSupervisionResult<()> {
        self.attempt
            .bind_gate_lease(permit)
            .map_err(|error| operation_error(ReferenceSupervisionStage::Reservation, error))
    }

    /// Provides read-only access to the authoritative
    /// native sandbox lifecycle.
    pub fn environment_digest(&self) -> &str {
        &self.environment_digest
    }
    pub fn runtime_image_id(&self) -> &str {
        &self.runtime_image_id
    }

    pub fn lifecycle(&self) -> &SandboxLifecycle {
        self.attempt.lifecycle()
    }

    /// Local execution evidence only. The .NET API will later establish the
    /// authoritative public outcome from fenced, durable worker reports.
    pub fn execution_result(&self) -> super::local_execution_result::LocalExecutionResult<'_> {
        super::local_execution_result::LocalExecutionResult::from_supervisor(self)
    }

    /// Provides read-only access to retained native
    /// resource and process evidence.
    pub fn attempt(&self) -> &OwnedReferenceAttempt {
        &self.attempt
    }

    #[cfg(test)]
    pub(in crate::runtime) fn assert_uncertain_kill_guards(&mut self) {
        self.attempt.assert_uncertain_kill_guards();
    }

    /// Returns independently verified post-removal
    /// source-volume metadata evidence.
    ///
    /// This is not proof of source-volume deletion,
    /// durable recovery authority or content integrity.
    pub fn source_preservation(&self) -> Option<&PreparedSourceBinding> {
        self.source_preservation.as_ref()
    }

    /// Indicates that the one-use request was consumed.
    ///
    /// This does not prove that external resources
    /// were successfully created.
    pub fn was_invoked(&self) -> bool {
        self.request.is_none()
    }

    /// Indicates that an invoked attempt has unresolved
    /// sandbox or source-preservation obligations.
    ///
    /// A closed Removed lifecycle still requires
    /// reconciliation if source preservation was not
    /// independently verified.
    ///
    /// This method does not authorize recovery,
    /// capacity release or infrastructure mutation.
    pub fn requires_reconciliation(&self) -> bool {
        requires_reconciliation(
            self.was_invoked(),
            self.lifecycle().phase(),
            self.source_preservation.is_some(),
        )
    }

    // -----------------------------------------------------------------
    // One-use request admission
    // -----------------------------------------------------------------

    fn claim_request(
        &mut self,
        cancellation: &AtomicBool,
        execution_deadline: Instant,
        cleanup_deadline: Instant,
    ) -> ReferenceSupervisionResult<(CreationRequest<'a>, TerminationDeadlines)> {
        if self.request.is_none() {
            return Err(ReferenceSupervisionError::AlreadyInvoked);
        }

        if cancellation.load(Ordering::Acquire) {
            return Err(ReferenceSupervisionError::CancelledBeforePreparation);
        }

        if Instant::now() >= execution_deadline {
            return Err(ReferenceSupervisionError::ExecutionDeadlineElapsed);
        }

        // Reserve termination and cleanup time before consuming authority.
        let deadlines = split_termination_deadlines(execution_deadline, cleanup_deadline)?;

        let request = self
            .request
            .take()
            .ok_or(ReferenceSupervisionError::AlreadyInvoked)?;

        Ok((request, deadlines))
    }

    // -----------------------------------------------------------------
    // Complete native reference orchestration
    // -----------------------------------------------------------------

    /// Executes one approved reference attempt.
    ///
    /// Success requires both verified sandbox removal
    /// and independently verified source preservation.
    ///
    /// execution_deadline bounds preparation and
    /// reference execution.
    ///
    /// cleanup_deadline bounds the termination reserve,
    /// independent quiescence, resource removal and
    /// source-volume verification.
    ///
    /// The cancellation flag must remain monotonic
    /// throughout this attempt.
    ///
    /// Once execution returns verified exit evidence,
    /// cancellation does not interrupt required cleanup.
    ///
    /// This method does not establish artifact publication
    /// or a successful public QEC execution outcome.
    pub async fn run(
        &mut self,
        transport: &DockerTransport,
        owner_uid: u32,
        cancellation: &AtomicBool,
        execution_deadline: Instant,
        cleanup_deadline: Instant,
    ) -> ReferenceSupervisionResult<ReferenceExit> {
        self.run_with_prepared_observer(
            transport,
            owner_uid,
            cancellation,
            execution_deadline,
            cleanup_deadline,
            |_| {},
        )
        .await
    }

    /// Executes one owned reference attempt and notifies
    /// a trusted observer after verified preparation.
    ///
    /// The observer runs exactly once, after successful
    /// native preparation and before any launch request.
    ///
    /// The observer receives read-only lifecycle evidence.
    ///
    /// It cannot directly transition the lifecycle or
    /// obtain mutable access to native resources.
    ///
    /// The observer may request cooperative cancellation
    /// through the existing cancellation flag.
    ///
    /// This interface is restricted to trusted worker code.
    /// Observers must be synchronous, bounded, nonblocking
    /// and must not panic.
    ///
    /// No researcher-provided callback may be executed here.
    pub async fn run_with_prepared_observer<F>(
        &mut self,
        transport: &DockerTransport,
        owner_uid: u32,
        cancellation: &AtomicBool,
        execution_deadline: Instant,
        cleanup_deadline: Instant,
        prepared_observer: F,
    ) -> ReferenceSupervisionResult<ReferenceExit>
    where
        F: FnOnce(&SandboxLifecycle),
    {
        let (request, deadlines) =
            self.claim_request(cancellation, execution_deadline, cleanup_deadline)?;

        // Retain the immutable trusted references
        // needed throughout the execution lifecycle.
        let specification = request.specification;

        let approved_environment = request.approved_environment;

        let expected_base_reference = request.expected_base_reference;

        let staging_receipt = request.staging_receipt;

        // Reconstruct the same deterministic source
        // plan before the original creation request
        // is consumed by native preparation.
        //
        // The engine identity comes from the original
        // trusted source plan, not a new user input.
        let preservation_plan =
            SourceVolumePlan::new(specification, request.source_plan.engine_id())
                .map_err(|error| source_error(ReferenceSupervisionStage::Reservation, error))?;

        let reference_request = || ReferenceRunRequest {
            specification,

            approved_environment,

            expected_base_reference,

            staging_receipt,
        };

        // -------------------------------------------------------------
        // Stage 1: native preparation and container creation
        // -------------------------------------------------------------

        self.attempt
            .prepare(transport, request, owner_uid, execution_deadline)
            .await
            .map_err(|error| operation_error(ReferenceSupervisionStage::Preparation, error))?;
        // -------------------------------------------------------------
        // Verified preparation notification
        // -------------------------------------------------------------

        // Native preparation has completed successfully.
        //
        // The observer receives only read-only lifecycle
        // evidence and executes before the launch operation.
        //
        // Cooperative cancellation remains authoritative
        // through the existing cancellation flag.
        prepared_observer(self.attempt.lifecycle());
        // -------------------------------------------------------------
        // Stage 2: controlled reference execution
        // -------------------------------------------------------------
        let execution = self
            .attempt
            .execute_reference(transport, reference_request(), cancellation, deadlines)
            .await;

        // Preserve the original execution result separately
        // from infrastructure cleanup evidence.
        //
        // A cancelled unstarted execution must not receive
        // a fabricated process exit code.
        let exit = match execution {
            Ok(exit) => {
                // -----------------------------------------------------
                // Stage 3: whole-sandbox quiescence
                // -----------------------------------------------------

                loop {
                    let result = self
                        .attempt
                        .establish_quiescence(transport, reference_request(), cleanup_deadline)
                        .await;

                    match result {
                        Ok(_) => {
                            break;
                        }

                        Err(OwnedAttemptError::ParentPopulated) => {
                            // Descendants may still be stopping.
                            // Only this observation is retryable.
                            let remaining =
                                cleanup_deadline.saturating_duration_since(Instant::now());

                            let delay = QUIESCENCE_POLL_INTERVAL.min(remaining);

                            if !delay.is_zero() {
                                tokio::time::sleep(delay).await;
                            }
                        }

                        Err(error) => {
                            return Err(operation_error(
                                ReferenceSupervisionStage::Quiescence,
                                error,
                            ));
                        }
                    }
                }

                // -----------------------------------------------------
                // Stage 4: exact container removal
                // -----------------------------------------------------

                self.attempt
                    .request_container_removal(transport, cleanup_deadline)
                    .await
                    .map_err(|error| {
                        operation_error(ReferenceSupervisionStage::RemovalRequest, error)
                    })?;

                // -----------------------------------------------------
                // Stage 5: independent removal verification
                // -----------------------------------------------------

                self.attempt
                    .finalize_removal(transport, cleanup_deadline)
                    .await
                    .map_err(|error| {
                        operation_error(ReferenceSupervisionStage::RemovalVerification, error)
                    })?;

                Ok(exit)
            }

            Err(error) => {
                // Automatic pre-launch cleanup is permitted
                // only for explicitly recognized cancellation
                // or deadline outcomes without launch intent.
                let Some(reason) = self.attempt.prelaunch_cleanup_reason(&error) else {
                    return Err(operation_error(ReferenceSupervisionStage::Execution, error));
                };

                // Use the separate cleanup deadline even if
                // the execution deadline has already expired.
                self.attempt
                    .cleanup_unstarted(transport, reference_request(), reason, cleanup_deadline)
                    .await
                    .map_err(|cleanup_error| {
                        operation_error(ReferenceSupervisionStage::PrelaunchCleanup, cleanup_error)
                    })?;

                // Preserve the original execution error.
                //
                // Continue to independent source preservation
                // before returning it to the caller.
                Err(operation_error(ReferenceSupervisionStage::Execution, error))
            }
        };

        let final_phase = self.lifecycle().phase();

        if final_phase != SandboxPhase::Removed {
            return Err(ReferenceSupervisionError::UnexpectedFinalPhase(final_phase));
        }

        // -------------------------------------------------------------
        // Stage 6: independent source-volume preservation
        // -------------------------------------------------------------

        // The native sandbox is now closed.
        //
        // Source verification failure must not reopen
        // that lifecycle or retry container removal.
        //
        // Until evidence is retained below,
        // requires_reconciliation() remains true.
        let expected_driver = self.attempt.cgroup_plan().driver().as_str();

        let preservation = verify_preserved_source(
            transport,
            preservation_plan,
            staging_receipt,
            expected_driver,
            cleanup_deadline,
        )
        .await
        .map_err(|error| source_error(ReferenceSupervisionStage::SourcePreservation, error))?;

        self.source_preservation = Some(preservation);

        // -------------------------------------------------------------
        // Stage 7: verified orchestration completion
        // -------------------------------------------------------------

        exit
    }
}

// ---------------------------------------------------------------------
// Native supervision contract tests
// ---------------------------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    use crate::runtime::sandbox_lifecycle::AttemptIdentity;

    use crate::runtime::sandbox_specification::{
        ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
        EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES,
        RESOURCE_PROFILE_ID, STANDARD_SCRIPT_LIMITS, SandboxSpecification, SourceSelection,
    };

    use crate::runtime::source_archive::{ArchiveMetadata, validate_source_archive};

    use crate::runtime::validated_workspace::validate_workspace_paths;

    use crate::runtime::workspace_manifest::validate_workspace_hierarchy;

    use serde_json::{Value, json};

    const PORTABLE_ARCHIVE: &[u8] =
        include_bytes!("../../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

    const PORTABLE_METADATA: &[u8] =
        include_bytes!("../../../../tests/contracts/fixtures/source-archives/v1/portable.json");

    fn fixture() -> (
        SandboxSpecification,
        ApprovedEnvironment,
        SourceVolumePlan,
        TrustedStagingReceipt,
    ) {
        let attempt =
            AttemptIdentity::new("execution-001", "attempt-001", "worker-linux-001", 1).unwrap();

        let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

        let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

        let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

        let workspace = validate_workspace_paths(&hierarchy).unwrap();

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

        let specification = SandboxSpecification::new(
            LaunchRequest {
                attempt,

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
            },
            &approved,
            &workspace,
        )
        .unwrap();

        let plan = SourceVolumePlan::new(&specification, "test-engine-001").unwrap();

        // Synthetic test-only receipt.
        let receipt = TrustedStagingReceipt {
            attempt: plan.attempt().clone(),

            engine_id: plan.engine_id().to_owned(),

            volume_name: plan.name().to_owned(),

            workspace_subpath: plan.subpath().to_owned(),

            archive_digest: plan.archive_digest().to_owned(),

            entry_point_file_id: plan.entry_point_file_id().to_owned(),

            entry_point_path: plan.entry_point_path().to_owned(),
        };

        (specification, approved, plan, receipt)
    }

    fn supervisor<'a>(
        specification: &'a SandboxSpecification,
        approved: &'a ApprovedEnvironment,
        source_plan: SourceVolumePlan,
        staging_receipt: &'a TrustedStagingReceipt,
    ) -> OwnedReferenceSupervisor<'a> {
        OwnedReferenceSupervisor::new(CreationRequest {
            specification,

            approved_environment: approved,

            expected_base_reference: "test-reference",

            source_plan,

            staging_receipt,
        })
        .unwrap()
    }

    fn deadlines() -> (Instant, Instant) {
        let now = Instant::now();

        (now + Duration::from_secs(60), now + Duration::from_secs(90))
    }

    fn volume_document(plan: &SourceVolumePlan) -> Value {
        json!({
            "Name": plan.name(),
            "Driver": "local",
            "Scope": "local",
            "Labels": plan.labels(),
            "Options": null,
            "Mountpoint": "/var/lib/docker/volumes/example/_data"
        })
    }

    // -----------------------------------------------------------------
    // Existing E1 regression tests
    // -----------------------------------------------------------------

    #[test]
    fn starts_with_one_unused_native_reservation() {
        let (specification, approved, plan, receipt) = fixture();

        let supervisor = supervisor(&specification, &approved, plan, &receipt);

        assert_eq!(supervisor.lifecycle().phase(), SandboxPhase::Reserved,);

        assert_eq!(supervisor.lifecycle().attempt(), specification.attempt(),);

        assert!(!supervisor.was_invoked());

        assert!(!supervisor.requires_reconciliation());

        assert!(supervisor.attempt().creation().is_none());

        assert!(supervisor.attempt().runtime_binding().is_none());

        assert!(supervisor.source_preservation().is_none());
    }

    #[test]
    fn rejects_cancellation_before_preparation() {
        let (specification, approved, plan, receipt) = fixture();

        let mut supervisor = supervisor(&specification, &approved, plan, &receipt);

        let cancellation = AtomicBool::new(true);

        let (execution_deadline, cleanup_deadline) = deadlines();

        let result = supervisor.claim_request(&cancellation, execution_deadline, cleanup_deadline);

        assert!(matches!(
            result,
            Err(ReferenceSupervisionError::CancelledBeforePreparation),
        ));

        assert!(!supervisor.was_invoked());

        assert!(!supervisor.requires_reconciliation());

        assert_eq!(supervisor.lifecycle().phase(), SandboxPhase::Reserved,);
    }

    #[test]
    fn rejects_expired_execution_deadline() {
        let (specification, approved, plan, receipt) = fixture();

        let mut supervisor = supervisor(&specification, &approved, plan, &receipt);

        let cancellation = AtomicBool::new(false);

        let result = supervisor.claim_request(
            &cancellation,
            Instant::now(),
            Instant::now() + Duration::from_secs(30),
        );

        assert!(matches!(
            result,
            Err(ReferenceSupervisionError::ExecutionDeadlineElapsed),
        ));

        assert!(!supervisor.was_invoked());
    }

    #[test]
    fn requires_separate_cleanup_budget() {
        let (specification, approved, plan, receipt) = fixture();

        let mut supervisor = supervisor(&specification, &approved, plan, &receipt);

        let cancellation = AtomicBool::new(false);

        let deadline = Instant::now() + Duration::from_secs(60);

        let result = supervisor.claim_request(&cancellation, deadline, deadline);

        assert!(matches!(
            result,
            Err(ReferenceSupervisionError::InvalidCleanupDeadline),
        ));

        assert!(!supervisor.was_invoked());
    }

    #[test]
    fn rejects_duplicate_invocation_after_request_claim() {
        let (specification, approved, plan, receipt) = fixture();

        let mut supervisor = supervisor(&specification, &approved, plan, &receipt);

        let cancellation = AtomicBool::new(false);

        let (execution_deadline, cleanup_deadline) = deadlines();

        let first = supervisor.claim_request(&cancellation, execution_deadline, cleanup_deadline);

        assert!(first.is_ok());

        assert!(supervisor.was_invoked());

        assert!(supervisor.requires_reconciliation());

        let second = supervisor.claim_request(&cancellation, execution_deadline, cleanup_deadline);

        assert!(matches!(
            second,
            Err(ReferenceSupervisionError::AlreadyInvoked),
        ));
    }

    // -----------------------------------------------------------------
    // E2 source preservation evidence
    // -----------------------------------------------------------------

    #[test]
    fn accepts_matching_source_preservation_document() {
        let (_, _, plan, receipt) = fixture();

        let document = volume_document(&plan);

        let expected_name = plan.name().to_owned();

        let bytes = serde_json::to_vec(&document).unwrap();

        let binding = verify_preservation_document(&bytes, b"", plan, &receipt).unwrap();

        assert_eq!(binding.plan().name(), expected_name,);

        assert_eq!(binding.plan().archive_digest(), receipt.archive_digest,);

        assert_eq!(binding.plan().attempt(), &receipt.attempt,);
    }

    #[test]
    fn rejects_source_inspection_diagnostic_output() {
        let (_, _, plan, receipt) = fixture();

        let document = volume_document(&plan);

        let bytes = serde_json::to_vec(&document).unwrap();

        let result = verify_preservation_document(&bytes, b"unexpected warning", plan, &receipt);

        assert!(matches!(
            result,
            Err(SourceBindingError::InvalidResponse(_)),
        ));
    }

    #[test]
    fn rejects_source_volume_metadata_substitution() {
        let substitutions = [
            ("Name", json!("unexpected-volume")),
            ("Driver", json!("unexpected-driver")),
            ("Scope", json!("global")),
            (
                "Options",
                json!({
                    "device": "/unexpected"
                }),
            ),
        ];

        for (field, value) in substitutions {
            let (_, _, plan, receipt) = fixture();

            let mut document = volume_document(&plan);

            document[field] = value;

            let bytes = serde_json::to_vec(&document).unwrap();

            let result = verify_preservation_document(&bytes, b"", plan, &receipt);

            assert!(
                matches!(result, Err(SourceBindingError::PolicyMismatch(_)),),
                "Unexpected acceptance for field {field}",
            );
        }
    }

    #[test]
    fn rejects_source_ownership_and_fencing_substitution() {
        let substitutions = [
            ("io.quantdesk.engine", "replacement-engine"),
            ("io.quantdesk.execution", "replacement-execution"),
            ("io.quantdesk.attempt", "replacement-attempt"),
            ("io.quantdesk.worker", "replacement-worker"),
            ("io.quantdesk.fence", "2"),
            ("io.quantdesk.source.digest", "replacement-digest"),
            ("io.quantdesk.source.entry-id", "replacement-entry"),
            ("io.quantdesk.source.entry-path", "replacement.py"),
        ];

        for (label, replacement) in substitutions {
            let (_, _, plan, receipt) = fixture();

            let mut document = volume_document(&plan);

            document["Labels"][label] = json!(replacement);

            let bytes = serde_json::to_vec(&document).unwrap();

            let result = verify_preservation_document(&bytes, b"", plan, &receipt);

            assert!(
                matches!(result, Err(SourceBindingError::PolicyMismatch(_)),),
                "Unexpected acceptance for label {label}",
            );
        }
    }

    #[test]
    fn rejects_substituted_staging_receipt() {
        let (_, _, plan, mut receipt) = fixture();

        let document = volume_document(&plan);

        receipt.archive_digest = "replacement-digest".to_owned();

        let bytes = serde_json::to_vec(&document).unwrap();

        let result = verify_preservation_document(&bytes, b"", plan, &receipt);

        assert!(matches!(result, Err(SourceBindingError::ReceiptMismatch),));
    }

    #[test]
    fn rejects_missing_or_malformed_source_document() {
        for bytes in [
            b"".as_slice(),
            b"not-json".as_slice(),
            b"[]".as_slice(),
            b"{}".as_slice(),
        ] {
            let (_, _, plan, receipt) = fixture();

            let result = verify_preservation_document(bytes, b"", plan, &receipt);

            assert!(matches!(
                result,
                Err(SourceBindingError::InvalidResponse(_)),
            ));
        }
    }

    #[test]
    fn rejects_expired_source_verification_deadline() {
        assert!(matches!(
            check_source_deadline(Instant::now()),
            Err(SourceBindingError::DeadlineExceeded),
        ));
    }

    #[test]
    fn removed_sandbox_requires_source_preservation_evidence() {
        assert!(requires_reconciliation(true, SandboxPhase::Removed, false,));

        assert!(!requires_reconciliation(true, SandboxPhase::Removed, true,));
    }

    #[test]
    fn source_evidence_cannot_finalize_unclosed_sandbox() {
        for phase in [
            SandboxPhase::Reserved,
            SandboxPhase::Creating,
            SandboxPhase::Created,
            SandboxPhase::Starting,
            SandboxPhase::Running,
            SandboxPhase::Stopping,
            SandboxPhase::ProcessExited,
            SandboxPhase::Quiescent,
            SandboxPhase::Removing,
            SandboxPhase::ReconciliationRequired,
        ] {
            assert!(requires_reconciliation(true, phase, true,));

            assert!(requires_reconciliation(true, phase, false,));
        }
    }

    #[test]
    fn uninvoked_or_aborted_reservation_does_not_require_sandbox_reconciliation() {
        assert!(!requires_reconciliation(
            false,
            SandboxPhase::Reserved,
            false,
        ));

        assert!(!requires_reconciliation(
            true,
            SandboxPhase::AbortedBeforeCreation,
            false,
        ));
    }

    #[test]
    fn reserves_fifteen_seconds_for_standard_termination() {
        let now = Instant::now();
        let execution = now + Duration::from_secs(60);
        let cleanup = now + Duration::from_secs(120);

        let deadlines = split_termination_deadlines(execution, cleanup).unwrap();

        assert_eq!(deadlines.execution(), execution);
        assert_eq!(deadlines.termination(), now + Duration::from_secs(75));
        assert_eq!(
            cleanup.duration_since(deadlines.termination()),
            Duration::from_secs(45),
        );
    }

    #[test]
    fn divides_short_post_execution_budget() {
        let execution = Instant::now();
        let cleanup = execution + Duration::from_secs(8);

        let deadlines = split_termination_deadlines(execution, cleanup).unwrap();

        assert_eq!(deadlines.termination(), execution + Duration::from_secs(4));
        assert!(deadlines.termination() < cleanup);
    }

    #[test]
    fn rejects_budget_without_separate_deadline_reserves() {
        let now = Instant::now();

        for cleanup in [now, now + Duration::from_nanos(1)] {
            assert!(matches!(
                split_termination_deadlines(now, cleanup),
                Err(ReferenceSupervisionError::InvalidCleanupDeadline),
            ));
        }
    }
}
