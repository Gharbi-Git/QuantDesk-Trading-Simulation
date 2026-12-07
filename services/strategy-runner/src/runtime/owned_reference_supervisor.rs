//! Asynchronous orchestration of one owned native
//! reference execution attempt.
//!
//! OwnedReferenceAttempt remains the sole authority
//! over the sandbox lifecycle and native resources.
//!
//! This supervisor does not authorize arbitrary Python,
//! publish QEC outcomes or implement an independent
//! host watchdog.

use std::error::Error;
use std::fmt;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};

use super::docker_container::CreationRequest;

use super::docker_start::ReferenceExit;

use super::docker_transport::DockerTransport;

use super::owned_reference_attempt::{
    OwnedAttemptError, OwnedReferenceAttempt, ReferenceRunRequest,
};

use super::sandbox_lifecycle::{SandboxLifecycle, SandboxPhase};

const QUIESCENCE_POLL_INTERVAL: Duration = Duration::from_millis(50);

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

    Quiescence,

    RemovalRequest,

    RemovalVerification,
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
        }
    }
}

impl Error for ReferenceSupervisionError {
    fn source(&self) -> Option<&(dyn Error + 'static)> {
        match self {
            Self::Operation { error, .. } => Some(error),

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
/// No external mutation is automatically retried.
/// Failed or abandoned attempts must be retained for
/// separately authorized reconciliation.
///
/// The caller must not abort the supervision future as
/// a substitute for cooperative cancellation. Dropping
/// a future does not establish infrastructure cleanup.
///
/// An independent watchdog and durable recovery authority
/// remain required before production execution.
pub struct OwnedReferenceSupervisor<'a> {
    request: Option<CreationRequest<'a>>,

    attempt: OwnedReferenceAttempt,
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
            request: Some(request),

            attempt,
        })
    }

    /// Provides read-only access to the authoritative
    /// native sandbox lifecycle.
    pub fn lifecycle(&self) -> &SandboxLifecycle {
        self.attempt.lifecycle()
    }

    /// Provides read-only access to retained native
    /// resource and process evidence.
    pub fn attempt(&self) -> &OwnedReferenceAttempt {
        &self.attempt
    }

    /// Indicates that the one-use request was consumed.
    ///
    /// This does not prove that external resources
    /// were successfully created.
    pub fn was_invoked(&self) -> bool {
        self.request.is_none()
    }

    /// Indicates that an invoked attempt has not
    /// reached a verified closed lifecycle.
    ///
    /// This is deliberately conservative. It may also
    /// identify failures that occurred before allocation.
    ///
    /// This method does not authorize recovery,
    /// capacity release or infrastructure mutation.
    pub fn requires_reconciliation(&self) -> bool {
        self.was_invoked() && !self.lifecycle().phase().is_closed()
    }

    // -----------------------------------------------------------------
    // One-use request admission
    // -----------------------------------------------------------------

    fn claim_request(
        &mut self,
        cancellation: &AtomicBool,
        execution_deadline: Instant,
        cleanup_deadline: Instant,
    ) -> ReferenceSupervisionResult<CreationRequest<'a>> {
        if self.request.is_none() {
            return Err(ReferenceSupervisionError::AlreadyInvoked);
        }

        if cancellation.load(Ordering::Acquire) {
            return Err(ReferenceSupervisionError::CancelledBeforePreparation);
        }

        if Instant::now() >= execution_deadline {
            return Err(ReferenceSupervisionError::ExecutionDeadlineElapsed);
        }

        if cleanup_deadline <= execution_deadline {
            return Err(ReferenceSupervisionError::InvalidCleanupDeadline);
        }

        // Consume the request before any external
        // operation can be performed.
        //
        // Even if the supervision future is abandoned,
        // this supervisor cannot invoke the attempt again.
        self.request
            .take()
            .ok_or(ReferenceSupervisionError::AlreadyInvoked)
    }

    // -----------------------------------------------------------------
    // Complete native reference orchestration
    // -----------------------------------------------------------------

    /// Executes one approved reference attempt and
    /// verifies complete sandbox removal.
    ///
    /// execution_deadline bounds preparation and
    /// reference execution.
    ///
    /// cleanup_deadline provides a separate absolute
    /// deadline for quiescence and resource removal.
    ///
    /// The cancellation flag must remain monotonic
    /// throughout this attempt.
    ///
    /// Once execution returns verified exit evidence,
    /// cancellation does not interrupt required cleanup.
    ///
    /// A successful return proves the existing native
    /// sandbox removal contract. It does not establish
    /// source-volume preservation, artifact publication,
    /// or a successful public QEC execution outcome.
    pub async fn run(
        &mut self,
        transport: &DockerTransport,
        owner_uid: u32,
        cancellation: &AtomicBool,
        execution_deadline: Instant,
        cleanup_deadline: Instant,
    ) -> ReferenceSupervisionResult<ReferenceExit> {
        let request = self.claim_request(cancellation, execution_deadline, cleanup_deadline)?;

        // Retain the immutable trusted references
        // needed throughout the execution lifecycle.
        let specification = request.specification;

        let approved_environment = request.approved_environment;

        let expected_base_reference = request.expected_base_reference;

        let staging_receipt = request.staging_receipt;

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
        // Stage 2: controlled reference execution
        // -------------------------------------------------------------

        let exit = self
            .attempt
            .execute_reference(
                transport,
                reference_request(),
                cancellation,
                execution_deadline,
            )
            .await
            .map_err(|error| operation_error(ReferenceSupervisionStage::Execution, error))?;

        // -------------------------------------------------------------
        // Stage 3: whole-sandbox quiescence
        // -------------------------------------------------------------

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
                    // Descendants may still be terminating.
                    //
                    // Only this explicitly retryable
                    // observation is repeated.
                    //
                    // No create, launch, stop or removal
                    // mutation is repeated here.
                    let remaining = cleanup_deadline.saturating_duration_since(Instant::now());

                    let delay = QUIESCENCE_POLL_INTERVAL.min(remaining);

                    if !delay.is_zero() {
                        tokio::time::sleep(delay).await;
                    }

                    // The next native observation
                    // independently validates the deadline.
                }

                Err(error) => {
                    return Err(operation_error(
                        ReferenceSupervisionStage::Quiescence,
                        error,
                    ));
                }
            }
        }

        // -------------------------------------------------------------
        // Stage 4: request exact container removal
        // -------------------------------------------------------------

        self.attempt
            .request_container_removal(transport, cleanup_deadline)
            .await
            .map_err(|error| operation_error(ReferenceSupervisionStage::RemovalRequest, error))?;

        // -------------------------------------------------------------
        // Stage 5: independent removal verification
        // -------------------------------------------------------------

        self.attempt
            .finalize_removal(transport, cleanup_deadline)
            .await
            .map_err(|error| {
                operation_error(ReferenceSupervisionStage::RemovalVerification, error)
            })?;

        // The owned attempt is the sole authority over
        // whether the sandbox was successfully removed.
        let final_phase = self.lifecycle().phase();

        if final_phase != SandboxPhase::Removed {
            return Err(ReferenceSupervisionError::UnexpectedFinalPhase(final_phase));
        }

        Ok(exit)
    }
}

// ---------------------------------------------------------------------
// Native supervision contract tests
// ---------------------------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    use crate::runtime::docker_source::{SourceVolumePlan, TrustedStagingReceipt};

    use crate::runtime::sandbox_lifecycle::AttemptIdentity;

    use crate::runtime::sandbox_specification::{
        ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
        EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES,
        RESOURCE_PROFILE_ID, STANDARD_SCRIPT_LIMITS, SandboxSpecification, SourceSelection,
    };

    use crate::runtime::source_archive::{ArchiveMetadata, validate_source_archive};

    use crate::runtime::validated_workspace::validate_workspace_paths;

    use crate::runtime::workspace_manifest::validate_workspace_hierarchy;

    use serde_json::json;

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

        // Synthetic test-only image identity.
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
        //
        // This does not claim that a Docker volume
        // exists or that source staging occurred.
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

        // A consumed request without verified closure
        // must not be silently treated as finalized.
        assert!(supervisor.requires_reconciliation());

        let second = supervisor.claim_request(&cancellation, execution_deadline, cleanup_deadline);

        assert!(matches!(
            second,
            Err(ReferenceSupervisionError::AlreadyInvoked),
        ));
    }
}
