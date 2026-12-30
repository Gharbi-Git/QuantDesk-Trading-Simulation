//! M05 complete trusted SCRIPT attempt integration.
//!
//! Connects immutable source provisioning to the
//! existing native Python execution supervisor.
//!
//! Source preparation and execution authority are
//! both single-use.
//!
//! No externally supplied staging receipt is accepted.
//!
//! The caller must retain the preparation owner and
//! execution owner until all lifecycle obligations
//! have been resolved.
//!
//! Durable leases, crash recovery and independent
//! watchdog enforcement are separate responsibilities.

use std::error::Error;
use std::fmt;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Instant;

use super::docker_container::CreationRequest;

use super::docker_image::{ImageError, verify_image};

use super::docker_source::{SourceBindingError, SourceVolumePlan};

use super::docker_start::ReferenceExit;

use super::docker_transport::{
    DockerTransport, OwnedSourcePreparation, SourcePreparationError, SourcePreparationPhase,
    dispose_verified_prepared_volume,
};

use super::owned_reference_supervisor::{OwnedReferenceSupervisor, ReferenceSupervisionError};

use super::sandbox_lifecycle::SandboxPhase;

use super::sandbox_specification::{ApprovedEnvironment, SandboxSpecification};

type ScriptAttemptResult<T> = Result<T, ScriptAttemptError>;

// ---------------------------------------------------------
// Integration errors
// ---------------------------------------------------------

#[derive(Debug)]
pub enum ScriptAttemptError {
    InvalidBinding,

    PreparationAlreadyRequested,

    SourceNotPrepared,

    ExecutionAlreadyClaimed,

    CancelledBeforePreparation,

    SourceDisposalNotPermitted,

    SourceDisposalAlreadyRequested,

    Plan(SourceBindingError),

    Image(ImageError),

    Source(SourcePreparationError),

    Execution(ReferenceSupervisionError),
}

impl fmt::Display for ScriptAttemptError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Owned SCRIPT attempt failed: {self:?}")
    }
}

impl Error for ScriptAttemptError {}

impl From<SourceBindingError> for ScriptAttemptError {
    fn from(error: SourceBindingError) -> Self {
        Self::Plan(error)
    }
}

impl From<ImageError> for ScriptAttemptError {
    fn from(error: ImageError) -> Self {
        Self::Image(error)
    }
}

impl From<SourcePreparationError> for ScriptAttemptError {
    fn from(error: SourcePreparationError) -> Self {
        Self::Source(error)
    }
}

impl From<ReferenceSupervisionError> for ScriptAttemptError {
    fn from(error: ReferenceSupervisionError) -> Self {
        Self::Execution(error)
    }
}

// ---------------------------------------------------------
// Source disposal lifecycle
// ---------------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SourceDisposition {
    /// Source remains allocated and must not
    /// be considered disposed.
    Retained,

    /// Disposal has been requested but verified
    /// absence has not been established.
    ReconciliationRequired,

    /// Exact source volume absence was established.
    Removed,
}

// ---------------------------------------------------------
// Unified preparation owner
// ---------------------------------------------------------

pub struct OwnedScriptAttempt<'a> {
    specification: &'a SandboxSpecification,

    approved_environment: &'a ApprovedEnvironment,

    expected_base_reference: &'a str,

    source: OwnedSourcePreparation,

    preparation_requested: bool,

    execution_claimed: bool,
}

impl<'a> OwnedScriptAttempt<'a> {
    /// Constructs an attempt from an already validated
    /// SCRIPT specification and trusted infrastructure
    /// configuration.
    ///
    /// No Docker resources are allocated here.
    pub fn new(
        specification: &'a SandboxSpecification,
        approved_environment: &'a ApprovedEnvironment,
        expected_base_reference: &'a str,
        engine_id: &str,
        approved_provisioner_image_id: &str,
    ) -> ScriptAttemptResult<Self> {
        if specification.mode() != "SCRIPT"
            || specification.approved_environment() != approved_environment
        {
            return Err(ScriptAttemptError::InvalidBinding);
        }

        let plan = SourceVolumePlan::new(specification, engine_id)?;

        let source = OwnedSourcePreparation::new(plan, approved_provisioner_image_id)?;

        Ok(Self {
            specification,

            approved_environment,

            expected_base_reference,

            source,

            preparation_requested: false,

            execution_claimed: false,
        })
    }

    pub fn source(&self) -> &OwnedSourcePreparation {
        &self.source
    }

    pub fn preparation_requested(&self) -> bool {
        self.preparation_requested
    }

    pub fn execution_claimed(&self) -> bool {
        self.execution_claimed
    }

    /// Performs one-use source preparation.
    ///
    /// The Python runtime image is verified before
    /// allocating source resources.
    ///
    /// Source preparation independently revalidates
    /// the original immutable ZIP and metadata.
    ///
    /// Cancellation observed before provisioning
    /// prevents source allocation.
    ///
    /// Once provisioning begins, the existing
    /// bounded source preparation lifecycle owns
    /// its completion and reconciliation obligations.
    pub async fn prepare(
        &mut self,
        transport: &DockerTransport,
        metadata_bytes: &[u8],
        archive_bytes: &[u8],
        cancellation: &AtomicBool,
        deadline: Instant,
    ) -> ScriptAttemptResult<()> {
        self.prepare_market(transport,metadata_bytes,archive_bytes,&[],cancellation,deadline).await
    }

    pub async fn prepare_market(&mut self,transport:&DockerTransport,metadata_bytes:&[u8],archive_bytes:&[u8],
        datasets:&[crate::runtime::market_datasets::Input],cancellation:&AtomicBool,deadline:Instant)->ScriptAttemptResult<()>{
        if self.preparation_requested {
            return Err(ScriptAttemptError::PreparationAlreadyRequested);
        }

        self.preparation_requested = true;

        if cancellation.load(Ordering::Acquire) {
            return Err(ScriptAttemptError::CancelledBeforePreparation);
        }

        verify_image(
            transport,
            self.source.plan().engine_id(),
            self.approved_environment,
            self.expected_base_reference,
            deadline,
        )
        .await?;

        if cancellation.load(Ordering::Acquire) {
            return Err(ScriptAttemptError::CancelledBeforePreparation);
        }

        self.source
            .prepare_market(transport, metadata_bytes, archive_bytes,datasets, deadline)
            .await?;

        if self.source.phase() != SourcePreparationPhase::Prepared
            || self.source.receipt().is_none()
        {
            return Err(ScriptAttemptError::SourceNotPrepared);
        }

        Ok(())
    }

    /// Claims the one-time native execution authority.
    ///
    /// The returned execution owner borrows the
    /// original source preparation owner.
    ///
    /// It cannot accept a fabricated or substituted
    /// staging receipt from its caller.
    ///
    /// Dropping the execution owner does not restore
    /// the consumed execution authority.
    pub fn claim_execution(&mut self) -> ScriptAttemptResult<OwnedScriptExecution<'_>> {
        if self.execution_claimed {
            return Err(ScriptAttemptError::ExecutionAlreadyClaimed);
        }

        if self.source.phase() != SourcePreparationPhase::Prepared {
            return Err(ScriptAttemptError::SourceNotPrepared);
        }

        let plan = SourceVolumePlan::new(self.specification, self.source.plan().engine_id())?;

        if plan.name() != self.source.plan().name()
            || plan.subpath() != self.source.plan().subpath()
            || plan.labels() != self.source.plan().labels()
        {
            return Err(ScriptAttemptError::InvalidBinding);
        }

        // Consume the handoff before constructing
        // the execution owner.
        self.execution_claimed = true;

        let receipt = self
            .source
            .receipt()
            .ok_or(ScriptAttemptError::SourceNotPrepared)?;

        let supervisor = OwnedReferenceSupervisor::new(CreationRequest {
            specification: self.specification,

            approved_environment: self.approved_environment,

            expected_base_reference: self.expected_base_reference,

            source_plan: plan,

            staging_receipt: receipt,
        })?;

        Ok(OwnedScriptExecution {
            source: &self.source,

            supervisor,

            source_disposition: SourceDisposition::Retained,
        })
    }
}

// ---------------------------------------------------------
// Unified execution owner
// ---------------------------------------------------------

pub struct OwnedScriptExecution<'a> {
    source: &'a OwnedSourcePreparation,

    supervisor: OwnedReferenceSupervisor<'a>,

    source_disposition: SourceDisposition,
}

impl OwnedScriptExecution<'_> {
    pub fn source(&self) -> &OwnedSourcePreparation {
        self.source
    }

    pub fn supervisor(&self) -> &OwnedReferenceSupervisor<'_> {
        &self.supervisor
    }

    pub(crate) fn bind_gate_lease(
        &mut self,
        permit: crate::worker::lease_guard::LeasePermit,
    ) -> ScriptAttemptResult<()> {
        self.supervisor.bind_gate_lease(permit)?;
        Ok(())
    }

    pub fn execution_result(&self) -> super::local_execution_result::LocalExecutionResult<'_> {
        let mut result = self.supervisor.execution_result();
        if self.requires_reconciliation() {
            result.requires_reconciliation = true;
            result.outcome = super::local_execution_result::LocalOutcome::ReconciliationRequired;
        }
        result
    }

    pub fn source_disposition(&self) -> SourceDisposition {
        self.source_disposition
    }

    pub fn requires_reconciliation(&self) -> bool {
        self.source.requires_reconciliation()
            || self.supervisor.requires_reconciliation()
            || self.source_disposition == SourceDisposition::ReconciliationRequired
    }

    /// Executes the existing native supervision
    /// lifecycle using the actual receipt issued
    /// during source preparation.
    ///
    /// The execution and cleanup deadlines are
    /// deliberately separate.
    ///
    /// A nonzero researcher exit code is execution
    /// evidence, not automatically an infrastructure
    /// or cleanup failure.
    pub async fn run(
        &mut self,
        transport: &DockerTransport,
        cgroup_owner_uid: u32,
        cancellation: &AtomicBool,
        execution_deadline: Instant,
        cleanup_deadline: Instant,
    ) -> ScriptAttemptResult<ReferenceExit> {
        let result = self
            .supervisor
            .run(
                transport,
                cgroup_owner_uid,
                cancellation,
                execution_deadline,
                cleanup_deadline,
            )
            .await?;

        Ok(result)
    }

    /// Whether explicit source disposal can be
    /// requested safely through this owner.
    ///
    /// Requires verified native sandbox removal,
    /// verified source preservation and no unresolved
    /// reconciliation obligation.
    pub fn can_dispose_source(&self) -> bool {
        if self.source_disposition != SourceDisposition::Retained
            || self.supervisor.lifecycle().phase() != SandboxPhase::Removed
            || self.supervisor.requires_reconciliation()
            || self.source.requires_reconciliation()
        {
            return false;
        }

        self.supervisor
            .source_preservation()
            .is_some_and(|binding| {
                binding.plan().name() == self.source.plan().name()
                    && binding.plan().subpath() == self.source.plan().subpath()
                    && binding.plan().labels() == self.source.plan().labels()
            })
    }

    /// Collect the native bytes only once verified execution resources are gone.
    pub async fn collect_workspace(&self, transport: &DockerTransport, deadline: Instant) -> ScriptAttemptResult<Vec<u8>> {
        if !self.can_dispose_source() || !self.source.plan().native_workspace() { return Err(ScriptAttemptError::SourceDisposalNotPermitted); }
        Ok(self.source.collect_workspace(transport, deadline).await?)
    }

    /// Explicitly disposes of the source volume after
    /// verified sandbox closure.
    ///
    /// No automatic removal occurs on Drop.
    ///
    /// An interrupted or unsuccessful disposal
    /// must not be automatically retried.
    pub async fn dispose_source(
        &mut self,
        transport: &DockerTransport,
        deadline: Instant,
    ) -> ScriptAttemptResult<()> {
        if self.source_disposition != SourceDisposition::Retained {
            return Err(ScriptAttemptError::SourceDisposalAlreadyRequested);
        }

        if !self.can_dispose_source() {
            return Err(ScriptAttemptError::SourceDisposalNotPermitted);
        }

        // Establish uncertainty before attempting
        // the separate source disposal operation.
        self.source_disposition = SourceDisposition::ReconciliationRequired;

        self.source.stop_keeper(transport, deadline).await?;
        dispose_verified_prepared_volume(transport, self.source.plan(), deadline).await?;

        self.source_disposition = SourceDisposition::Removed;

        Ok(())
    }
}
