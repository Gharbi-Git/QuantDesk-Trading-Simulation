use std::error::Error;
use std::fmt;
use std::sync::atomic::AtomicBool;
use std::time::{Duration, Instant};

use super::attempt_cgroup::{AttemptCgroupPlan, CgroupDriver, CgroupPlanError};

use super::cgroup_events::CgroupEvents;

use super::cgroup_observer::{AttemptParent, ParentError};

use super::docker_container::{
    ContainerCreationReceipt, ContainerLaunchMode, CreationError, CreationRequest,
    create_gated_reference_unstarted,
};

use super::docker_engine::verify_engine;

use super::docker_image::verify_image;

use super::docker_inspection::{
    ContainerPresence, InspectionError, ProcessObservation, VerificationRequest,
    verify_container_absence_output, verify_container_removal_response, verify_created,
};

use super::docker_source::{SourceVolumePlan, TrustedStagingReceipt};

use super::docker_start::{ReferenceExit, StartError};

use super::owned_termination::TerminationDeadlines;
use super::reference_binding::{
    GateControl, RuntimeBinding, RuntimeBindingError, execute_bound_reference,
};
use crate::worker::lease_guard::LeasePermit;

use super::docker_transport::{DockerTransport, TransportError};

use super::sandbox_lifecycle::{QuiescenceEvidence, SandboxLifecycle, SandboxPhase};

use super::sandbox_specification::{ApprovedEnvironment, SandboxSpecification};
mod prelaunch_cleanup;

const QUIESCENCE_CONFIRMATION_DELAY: Duration = Duration::from_millis(50);
const REMOVAL_CONFIRMATION_DELAY: Duration = Duration::from_millis(50);

// ---------------------------------------------------------------------
// Owned execution errors
// ---------------------------------------------------------------------

#[derive(Debug)]
pub enum OwnedAttemptError {
    InvalidLifecycle,
    InvalidBinding,
    AlreadyPrepared,
    AlreadyLaunched,
    ParentUnavailable,
    CreationUnavailable,
    ParentPopulated,
    ParentFrozen,
    EngineVerificationFailed,
    UnsupportedDriver,
    DeadlineExceeded,
    ImageVerificationFailed,
    TerminalObservationMismatch,
    ContainerStillPresent,

    Planning(CgroupPlanError),

    Parent(ParentError),

    Creation(CreationError),

    Inspection(InspectionError),

    Startup(StartError),

    RuntimeBinding(RuntimeBindingError),
    Transport(TransportError),
}
impl From<TransportError> for OwnedAttemptError {
    fn from(error: TransportError) -> Self {
        Self::Transport(error)
    }
}

impl fmt::Display for OwnedAttemptError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Owned reference attempt failed: {self:?}")
    }
}

impl Error for OwnedAttemptError {}

impl From<CgroupPlanError> for OwnedAttemptError {
    fn from(error: CgroupPlanError) -> Self {
        Self::Planning(error)
    }
}

impl From<ParentError> for OwnedAttemptError {
    fn from(error: ParentError) -> Self {
        Self::Parent(error)
    }
}

impl From<CreationError> for OwnedAttemptError {
    fn from(error: CreationError) -> Self {
        Self::Creation(error)
    }
}

impl From<InspectionError> for OwnedAttemptError {
    fn from(error: InspectionError) -> Self {
        Self::Inspection(error)
    }
}

impl From<StartError> for OwnedAttemptError {
    fn from(error: StartError) -> Self {
        Self::Startup(error)
    }
}

impl From<RuntimeBindingError> for OwnedAttemptError {
    fn from(error: RuntimeBindingError) -> Self {
        Self::RuntimeBinding(error)
    }
}

pub type OwnedAttemptResult<T> = Result<T, OwnedAttemptError>;

// ---------------------------------------------------------------------
// Parent observation classification
// ---------------------------------------------------------------------

/// Native parent population status.
///
/// Empty is not equivalent to authorization to
/// remove the execution container.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ParentPopulation {
    Populated,
    Empty,
}

fn classify_parent(events: CgroupEvents) -> OwnedAttemptResult<ParentPopulation> {
    if events.frozen() {
        return Err(OwnedAttemptError::ParentFrozen);
    }

    if events.populated() {
        Ok(ParentPopulation::Populated)
    } else {
        Ok(ParentPopulation::Empty)
    }
}

fn require_empty_parent(events: CgroupEvents) -> OwnedAttemptResult<()> {
    match classify_parent(events)? {
        ParentPopulation::Empty => Ok(()),

        ParentPopulation::Populated => Err(OwnedAttemptError::ParentPopulated),
    }
}
fn require_matching_terminal_observation(
    observation: &ProcessObservation,
    expected_started_at: &str,
    expected_exit_code: i32,
) -> OwnedAttemptResult<()> {
    match observation {
        ProcessObservation::Exited {
            exit_code,
            started_at,
            ..
        } if *exit_code == expected_exit_code && started_at == expected_started_at => Ok(()),

        _ => Err(OwnedAttemptError::TerminalObservationMismatch),
    }
}

fn check_deadline(deadline: Instant) -> OwnedAttemptResult<()> {
    if Instant::now() >= deadline {
        Err(OwnedAttemptError::DeadlineExceeded)
    } else {
        Ok(())
    }
}

// ---------------------------------------------------------------------
// Trusted reference execution inputs
// ---------------------------------------------------------------------

pub struct ReferenceRunRequest<'a> {
    pub specification: &'a SandboxSpecification,

    pub approved_environment: &'a ApprovedEnvironment,

    pub expected_base_reference: &'a str,

    pub staging_receipt: &'a TrustedStagingReceipt,
}

// ---------------------------------------------------------------------
// Owned reference execution attempt
// ---------------------------------------------------------------------

/// Owns the native resources for exactly one attempt.
///
/// Preconditions:
///
/// - The worker and Docker engine operate on the
///   same trusted Linux host.
/// - The worker has the appropriate trusted host
///   PID and cgroup namespace visibility.
/// - The administrator has configured the writable
///   QuantDesk cgroup subtree.
/// - All Docker and cgroup mutations are exclusively
///   controlled by trusted infrastructure.
/// - Researcher code has no infrastructure authority.
///
/// This object never removes resources implicitly
/// when dropped. Uncertain allocations must be
/// preserved for later reconciliation.
pub struct OwnedReferenceAttempt {
    lifecycle: SandboxLifecycle,

    cgroup_plan: AttemptCgroupPlan,

    parent: Option<AttemptParent>,

    creation: Option<ContainerCreationReceipt>,

    runtime_binding: Option<RuntimeBinding>,

    preparation_requested: bool,

    launch_requested: bool,
    gate_lease: Option<LeasePermit>,
}

impl OwnedReferenceAttempt {
    /// Consumes an unused execution reservation.
    ///
    /// No filesystem or Docker operations occur
    /// during construction.
    pub fn new(
        lifecycle: SandboxLifecycle,
        source_plan: &SourceVolumePlan,
    ) -> OwnedAttemptResult<Self> {
        if lifecycle.phase() != SandboxPhase::Reserved
            || lifecycle.stop_reason().is_some()
            || lifecycle.launch_requested()
            || lifecycle.launch_observed()
        {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        if lifecycle.attempt() != source_plan.attempt() {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        let cgroup_plan = AttemptCgroupPlan::new(source_plan, CgroupDriver::CgroupFs)?;

        Ok(Self {
            lifecycle,
            cgroup_plan,
            parent: None,
            creation: None,
            runtime_binding: None,
            preparation_requested: false,
            launch_requested: false,
            gate_lease: None,
        })
    }

    pub(crate) fn bind_gate_lease(&mut self, permit: LeasePermit) -> OwnedAttemptResult<()> {
        if self.preparation_requested || self.launch_requested || self.gate_lease.is_some() {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }
        self.gate_lease = Some(permit);
        Ok(())
    }

    /// Read-only access to lifecycle state.
    ///
    /// External callers cannot directly transition
    /// the lifecycle owned by this object.
    pub fn lifecycle(&self) -> &SandboxLifecycle {
        &self.lifecycle
    }

    /// Returns the immutable attempt cgroup plan.
    pub fn cgroup_plan(&self) -> &AttemptCgroupPlan {
        &self.cgroup_plan
    }

    /// Returns the retained Docker creation receipt.
    pub fn creation(&self) -> Option<&ContainerCreationReceipt> {
        self.creation.as_ref()
    }

    /// Returns independently verified runtime
    /// membership evidence, when available.
    ///
    /// This evidence does not independently
    /// authorize quiescence or resource removal.
    pub fn runtime_binding(&self) -> Option<&RuntimeBinding> {
        self.runtime_binding.as_ref()
    }

    /// Historical native kill acknowledgement, including uncertain failures.
    pub fn tree_kill_state(&self) -> Option<super::cgroup_observer::TreeKillState> {
        self.parent.as_ref().map(AttemptParent::tree_kill_state)
    }

    #[cfg(test)]
    pub(in crate::runtime) fn assert_uncertain_kill_guards(&mut self) {
        let parent = self
            .parent
            .as_mut()
            .expect("Missing retained attempt parent");
        assert!(matches!(
            parent.request_tree_kill(Instant::now() + std::time::Duration::from_secs(1)),
            Err(ParentError::KillAlreadyRequested)
        ));
        assert!(matches!(
            parent.remove_empty(),
            Err(ParentError::KillUnresolved)
        ));
    }

    // -----------------------------------------------------------------
    // Native preparation and Docker creation
    // -----------------------------------------------------------------

    /// Provisions the original parent before
    /// allocating the execution container.
    ///
    /// Once preparation intent has been recorded,
    /// this object never automatically retries.
    pub async fn prepare(
        &mut self,
        transport: &DockerTransport,
        request: CreationRequest<'_>,
        owner_uid: u32,
        deadline: Instant,
    ) -> OwnedAttemptResult<()> {
        if self.preparation_requested {
            return Err(OwnedAttemptError::AlreadyPrepared);
        }

        if self.lifecycle.phase() != SandboxPhase::Reserved
            || self.lifecycle.stop_reason().is_some()
        {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        if self.lifecycle.attempt() != request.specification.attempt()
            || !request
                .source_plan
                .matches_specification(request.specification)
            || !self.cgroup_plan.matches_source(&request.source_plan)
            || request.approved_environment != request.specification.approved_environment()
        {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        check_deadline(deadline)?;

        // Verify the expected Docker engine and
        // driver before mutating native resources.
        let engine = verify_engine(transport, request.source_plan.engine_id(), deadline)
            .await
            .map_err(|_| OwnedAttemptError::EngineVerificationFailed)?;

        if engine.cgroup_driver() != self.cgroup_plan.driver().as_str() {
            return Err(OwnedAttemptError::UnsupportedDriver);
        }

        check_deadline(deadline)?;

        // From here onward, preparation may leave
        // native resources requiring reconciliation.
        self.preparation_requested = true;

        let result = self
            .prepare_inner(transport, request, owner_uid, deadline)
            .await;

        if result.is_err() {
            let _ = self.lifecycle.mark_uncertain();
        }

        result
    }

    async fn prepare_inner(
        &mut self,
        transport: &DockerTransport,
        request: CreationRequest<'_>,
        owner_uid: u32,
        deadline: Instant,
    ) -> OwnedAttemptResult<()> {
        let specification = request.specification;

        let approved_environment = request.approved_environment;

        let expected_base_reference = request.expected_base_reference;

        let staging_receipt = request.staging_receipt;

        check_deadline(deadline)?;

        // Exclusively allocate and pin the native
        // parent before any container is created.
        let parent = transport.with_native_authority(deadline, true, || {
            AttemptParent::provision(&self.cgroup_plan, owner_uid)
        })??;

        self.parent = Some(parent);

        self.require_original_empty_parent()?;

        check_deadline(deadline)?;

        // The existing Docker creation implementation
        // independently verifies the approved image,
        // prepared source and engine configuration.
        let creation =
            create_gated_reference_unstarted(transport, &mut self.lifecycle, request, deadline)
                .await?;

        // Retain the creation receipt immediately.
        // Any subsequent verification failure must
        // preserve the exact allocated identity.
        self.creation = Some(creation);

        let creation = self
            .creation
            .as_ref()
            .ok_or(OwnedAttemptError::CreationUnavailable)?;

        if creation.plan().cgroup_plan() != &self.cgroup_plan
            || creation.identity().attempt() != self.lifecycle.attempt()
        {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        // Independently verify the complete
        // unstarted Docker container configuration.
        verify_created(
            transport,
            &mut self.lifecycle,
            VerificationRequest {
                creation,

                specification,

                approved_environment,

                expected_base_reference,

                staging_receipt,
            },
            deadline,
        )
        .await?;

        if self.lifecycle.phase() != SandboxPhase::Created {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        // Container creation alone must not populate
        // the original attempt hierarchy.
        self.require_original_empty_parent()?;

        check_deadline(deadline)?;

        Ok(())
    }

    // -----------------------------------------------------------------
    // Controlled reference execution
    // -----------------------------------------------------------------

    /// Starts a validated Python SCRIPT entry point
    /// through the trusted execution gate.
    ///
    /// Independently verifies the original container
    /// identity, native process membership and exact
    /// immutable launcher command before release.
    ///
    /// The historical method name is retained for
    /// internal compatibility.
    ///
    /// This interface is restricted to trusted worker
    /// infrastructure. It does not authorize users,
    /// projects or unrestricted researcher execution.
    ///
    /// A process that exits before native membership
    /// has been established requires reconciliation.
    pub async fn execute_reference(
        &mut self,
        transport: &DockerTransport,
        request: ReferenceRunRequest<'_>,
        cancellation: &AtomicBool,
        deadlines: TerminationDeadlines,
    ) -> OwnedAttemptResult<ReferenceExit> {
        let deadline = deadlines.execution();

        if self.launch_requested {
            return Err(OwnedAttemptError::AlreadyLaunched);
        }

        if self.lifecycle.phase() != SandboxPhase::Created || self.runtime_binding.is_some() {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        if self.lifecycle.attempt() != request.specification.attempt() {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        check_deadline(deadline)?;

        if let Err(error) = self.require_original_empty_parent() {
            let _ = self.lifecycle.mark_uncertain();

            return Err(error);
        }

        check_deadline(deadline)?;

        let creation = self
            .creation
            .as_ref()
            .ok_or(OwnedAttemptError::CreationUnavailable)?;

        let parent = self
            .parent
            .as_mut()
            .ok_or(OwnedAttemptError::ParentUnavailable)?;

        if creation.plan().cgroup_plan() != &self.cgroup_plan
            || creation.identity().attempt() != self.lifecycle.attempt()
            || parent.path() != self.cgroup_plan.kernel_parent()
        {
            let _ = self.lifecycle.mark_uncertain();

            return Err(OwnedAttemptError::InvalidBinding);
        }

        // The owner permits one launch and retains the original native
        // binding even when release or subsequent execution fails.
        self.launch_requested = true;

        let result = execute_bound_reference(
            transport,
            &mut self.lifecycle,
            VerificationRequest {
                creation,
                specification: request.specification,
                approved_environment: request.approved_environment,
                expected_base_reference: request.expected_base_reference,
                staging_receipt: request.staging_receipt,
            },
            parent,
            GateControl {
                cancellation,
                lease: self.gate_lease.as_ref(),
            },
            deadlines,
            &mut self.runtime_binding,
        )
        .await;

        let exit = match result {
            Ok(exit) => exit,

            Err(error) => {
                // Do not leave a detached reader alive after uncertain execution.
                if let Some(binding) = self.runtime_binding.as_mut() {
                    binding.finalize_output(Instant::now(), false).await;
                }
                if self.lifecycle.launch_requested() {
                    let _ = self.lifecycle.mark_uncertain();
                }

                return Err(OwnedAttemptError::RuntimeBinding(error));
            }
        };

        if !self
            .runtime_binding
            .as_ref()
            .is_some_and(|binding| binding.matches(creation))
        {
            let _ = self.lifecycle.mark_uncertain();

            return Err(OwnedAttemptError::InvalidBinding);
        }

        if self.lifecycle.phase() != SandboxPhase::ProcessExited {
            let _ = self.lifecycle.mark_uncertain();

            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        Ok(exit)
    }

    // -----------------------------------------------------------------
    // Independent terminal parent observation
    // -----------------------------------------------------------------

    /// Observes the original attempt parent only
    /// after verified process exit and independently
    /// established runtime membership.
    ///
    /// A populated parent is not automatically an
    /// infrastructure failure: descendants may
    /// still be terminating.
    ///
    /// Missing, replaced, frozen or unreadable
    /// parents require reconciliation.
    ///
    /// Missing runtime membership evidence also
    /// requires reconciliation.
    ///
    /// Empty is deliberately not converted into
    /// QuiescenceEvidence at this checkpoint.
    pub fn observe_terminal_parent(
        &mut self,
        deadline: Instant,
    ) -> OwnedAttemptResult<ParentPopulation> {
        if self.lifecycle.phase() != SandboxPhase::ProcessExited {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        let result = self.observe_terminal_parent_inner(deadline);

        if result.is_err() {
            let _ = self.lifecycle.mark_uncertain();
        }

        result
    }

    fn observe_terminal_parent_inner(
        &self,
        deadline: Instant,
    ) -> OwnedAttemptResult<ParentPopulation> {
        check_deadline(deadline)?;

        let creation = self
            .creation
            .as_ref()
            .ok_or(OwnedAttemptError::CreationUnavailable)?;

        // A terminal parent observation is only
        // accepted when the running process was
        // previously bound to the original attempt.
        let binding = self
            .runtime_binding
            .as_ref()
            .ok_or(OwnedAttemptError::RuntimeBinding(
                RuntimeBindingError::MissingRunningObservation,
            ))?;

        // Independently verify all retained bindings.
        if creation.identity().attempt() != self.lifecycle.attempt()
            || creation.plan().cgroup_plan() != &self.cgroup_plan
            || !binding.matches(creation)
            || binding.parent() != self.cgroup_plan.kernel_parent()
        {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        // Read current kernel evidence from the
        // original pinned parent, not a replacement.
        let events = self.observe_original_parent()?;

        let population = classify_parent(events)?;

        check_deadline(deadline)?;

        // This result does not transition the
        // sandbox lifecycle to Quiescent.
        Ok(population)
    }

    /// Establishes trusted whole-sandbox quiescence.
    ///
    /// Requires:
    /// - The original execution has reached ProcessExited.
    /// - The original runtime binding is retained.
    /// - The exact Docker container remains inspectable.
    /// - The Docker process remains terminal across two observations.
    /// - The original pinned cgroup parent is empty and unfrozen
    ///   across two observations.
    ///
    /// A populated parent is retryable because descendants
    /// may still be terminating.
    ///
    /// No resource removal occurs here.
    pub async fn establish_quiescence(
        &mut self,
        transport: &DockerTransport,
        request: ReferenceRunRequest<'_>,
        deadline: Instant,
    ) -> OwnedAttemptResult<QuiescenceEvidence> {
        if self.lifecycle.phase() != SandboxPhase::ProcessExited
            || !self.launch_requested
            || !self.lifecycle.launch_requested()
            || !self.lifecycle.launch_observed()
            || self.lifecycle.exit_code().is_none()
            || self.lifecycle.quiescence().is_some()
        {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        let result = self
            .establish_quiescence_inner(transport, request, deadline)
            .await;

        match result {
            Ok(evidence) => Ok(evidence),

            // Descendants may still be terminating.
            // Preserve ProcessExited so observation
            // can be retried safely.
            Err(error @ OwnedAttemptError::ParentPopulated) => Err(error),

            // Any contradictory or uncertain evidence
            // requires reconciliation.
            Err(error) => {
                if let Some(binding) = self.runtime_binding.as_mut() {
                    binding.finalize_output(Instant::now(), false).await;
                }
                let _ = self.lifecycle.mark_uncertain();

                Err(error)
            }
        }
    }

    async fn establish_quiescence_inner(
        &mut self,
        transport: &DockerTransport,
        request: ReferenceRunRequest<'_>,
        deadline: Instant,
    ) -> OwnedAttemptResult<QuiescenceEvidence> {
        check_deadline(deadline)?;

        let creation = self
            .creation
            .as_ref()
            .ok_or(OwnedAttemptError::CreationUnavailable)?;

        let binding = self
            .runtime_binding
            .as_ref()
            .ok_or(OwnedAttemptError::InvalidBinding)?;

        let parent = self
            .parent
            .as_ref()
            .ok_or(OwnedAttemptError::ParentUnavailable)?;

        if creation.identity().attempt() != self.lifecycle.attempt()
            || creation.plan().launch_mode() != ContainerLaunchMode::GatedReference
            || creation.plan().cgroup_plan() != &self.cgroup_plan
            || !binding.matches(creation)
            || binding.parent() != self.cgroup_plan.kernel_parent()
            || parent.path() != self.cgroup_plan.kernel_parent()
            || request.specification.attempt() != self.lifecycle.attempt()
            || request.approved_environment != request.specification.approved_environment()
        {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        let expected_exit_code = self
            .lifecycle
            .exit_code()
            .ok_or(OwnedAttemptError::InvalidLifecycle)?;

        let engine_id = creation
            .plan()
            .labels()
            .get("io.quantdesk.engine")
            .ok_or(OwnedAttemptError::InvalidBinding)?;

        // Reverify the approved immutable runtime image.
        let image = verify_image(
            transport,
            engine_id,
            request.approved_environment,
            request.expected_base_reference,
            deadline,
        )
        .await
        .map_err(|_| OwnedAttemptError::ImageVerificationFailed)?;

        if image.image_id() != creation.plan().image_id() {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        let mut confirmed_exit: Option<ProcessObservation> = None;

        // Require two independently verified terminal
        // observations separated by a short interval.
        for observation_index in 0..2 {
            check_deadline(deadline)?;

            // Reuses the exact Docker identity,
            // configuration and engine verification.
            let observation =
                super::reference_binding::inspect_process(transport, creation, &image, deadline)
                    .await?;

            require_matching_terminal_observation(
                &observation,
                binding.started_at(),
                expected_exit_code,
            )?;

            if let Some(previous) = &confirmed_exit {
                if previous != &observation {
                    return Err(OwnedAttemptError::TerminalObservationMismatch);
                }
            } else {
                confirmed_exit = Some(observation);
            }

            // Reads the original pinned parent.
            // populated=0 includes its descendant hierarchy.
            // frozen=0 is mandatory.
            self.require_original_empty_parent()?;

            check_deadline(deadline)?;

            if observation_index == 0 {
                let remaining = deadline.saturating_duration_since(Instant::now());

                let delay = QUIESCENCE_CONFIRMATION_DELAY.min(remaining);

                if delay.is_zero() {
                    return Err(OwnedAttemptError::DeadlineExceeded);
                }

                tokio::time::sleep(delay).await;

                check_deadline(deadline)?;
            }
        }

        // The exact container remained exited and
        // the same original parent remained empty.
        //
        // Only now can lifecycle record whole-sandbox
        // quiescence.
        self.lifecycle
            .observe_quiescence(creation.identity(), QuiescenceEvidence::AllProcessesStopped)
            .map_err(|_| OwnedAttemptError::InvalidLifecycle)?;

        Ok(QuiescenceEvidence::AllProcessesStopped)
    }
    // -----------------------------------------------------------------
    // Controlled container removal
    // -----------------------------------------------------------------

    /// Records one-use removal intent and requests removal
    /// of the exact container retained by this attempt.
    ///
    /// Requires independently established whole-sandbox
    /// quiescence and the original empty, unfrozen parent.
    ///
    /// A successful Docker response does not prove absence.
    /// The lifecycle remains Removing until independent
    /// absence and native cleanup are verified.
    ///
    /// No automatic retry is permitted.
    pub async fn request_container_removal(
        &mut self,
        transport: &DockerTransport,
        deadline: Instant,
    ) -> OwnedAttemptResult<()> {
        if self.lifecycle.phase() != SandboxPhase::Quiescent
            || !self.has_verified_removal_evidence()
        {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        // Drain only after independently verified quiescence and before
        // removing the original container. Reserve time for required cleanup.
        // Missing output is explicit evidence, never removal authority.
        if let Some(binding) = self.runtime_binding.as_mut() {
            let drain_deadline = deadline
                .checked_sub(Duration::from_secs(1))
                .unwrap_or_else(Instant::now);
            binding.finalize_output(drain_deadline, true).await;
        }
        let result = self
            .request_container_removal_inner(transport, deadline)
            .await;

        if result.is_err() {
            let _ = self.lifecycle.mark_uncertain();
        }

        result
    }

    async fn request_container_removal_inner(
        &mut self,
        transport: &DockerTransport,
        deadline: Instant,
    ) -> OwnedAttemptResult<()> {
        check_deadline(deadline)?;

        let creation = self
            .creation
            .as_ref()
            .ok_or(OwnedAttemptError::CreationUnavailable)?;

        // Both quiescence paths must retain the original
        // trusted container and pinned native parent.
        //
        // Previously running executions must additionally
        // retain the original runtime binding.
        self.require_removal_bindings(creation)?;

        verify_attempt_engine(
            transport,
            creation,
            self.cgroup_plan.driver().as_str(),
            deadline,
        )
        .await?;

        // Immediately recheck the original native parent
        // before the irreversible removal operation.
        self.require_original_empty_parent()?;

        check_deadline(deadline)?;

        // Record removal intent before external mutation.
        self.lifecycle
            .begin_remove()
            .map_err(|_| OwnedAttemptError::InvalidLifecycle)?;

        let removal_output = transport
            .remove_created_container(creation, deadline)
            .await?;

        if !removal_output.stderr().is_empty() {
            return Err(OwnedAttemptError::Inspection(
                InspectionError::InvalidResponse,
            ));
        }

        verify_container_removal_response(
            removal_output.stdout(),
            creation.identity().runtime_id(),
        )?;

        // A successful removal acknowledgement is not
        // independent evidence of container absence.
        //
        // Remain in SandboxPhase::Removing.
        Ok(())
    }
    // -----------------------------------------------------------------
    // Independent removal verification and finalization
    // -----------------------------------------------------------------
    /// Independently verifies Docker absence, rejects
    /// attempt replacements, removes the original native
    /// parent and finalizes the lifecycle.
    ///
    /// Requires:
    /// - The lifecycle is Removing.
    /// - Whole-sandbox quiescence was established.
    /// - The original creation receipt remains retained.
    /// - The original runtime binding remains valid.
    /// - The expected Docker engine remains available.
    ///
    /// Two independent Docker absence observations are
    /// required, separated by a short confirmation delay.
    ///
    /// Native parent removal is performed only after
    /// Docker absence has been established.
    ///
    /// No Docker or cgroup removal operation is retried.
    pub async fn finalize_removal(
        &mut self,
        transport: &DockerTransport,
        deadline: Instant,
    ) -> OwnedAttemptResult<()> {
        if self.lifecycle.phase() != SandboxPhase::Removing || !self.has_verified_removal_evidence()
        {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        let result = self.finalize_removal_inner(transport, deadline).await;

        if result.is_err() {
            let _ = self.lifecycle.mark_uncertain();
        }

        result
    }

    async fn finalize_removal_inner(
        &mut self,
        transport: &DockerTransport,
        deadline: Instant,
    ) -> OwnedAttemptResult<()> {
        check_deadline(deadline)?;

        let creation = self
            .creation
            .as_ref()
            .ok_or(OwnedAttemptError::CreationUnavailable)?;

        // Revalidate the exact retained associations
        // using the established quiescence classification.
        self.require_removal_bindings(creation)?;

        // Independently verify the expected Docker engine.
        verify_attempt_engine(
            transport,
            creation,
            self.cgroup_plan.driver().as_str(),
            deadline,
        )
        .await?;

        // First independent Docker absence observation.
        observe_container_absence(transport, creation, deadline).await?;

        check_deadline(deadline)?;

        // Require another independent observation after
        // a short confirmation interval.
        let remaining = deadline.saturating_duration_since(Instant::now());

        let delay = REMOVAL_CONFIRMATION_DELAY.min(remaining);

        if delay.is_zero() {
            return Err(OwnedAttemptError::DeadlineExceeded);
        }

        tokio::time::sleep(delay).await;

        check_deadline(deadline)?;

        // Second independent Docker absence observation.
        observe_container_absence(transport, creation, deadline).await?;

        // Verify that the observations came from the
        // original expected Docker engine.
        verify_attempt_engine(
            transport,
            creation,
            self.cgroup_plan.driver().as_str(),
            deadline,
        )
        .await?;

        check_deadline(deadline)?;

        // Remove only the original pinned native parent.
        //
        // The native operation independently verifies
        // ownership, directory identity, population
        // and freeze state.
        let parent = self
            .parent
            .as_mut()
            .ok_or(OwnedAttemptError::ParentUnavailable)?;
        transport.with_native_authority(deadline, false, || parent.remove_empty())??;

        // Finalize only after verified Docker absence
        // and verified native parent removal.
        self.lifecycle
            .observe_removed(creation.identity())
            .map_err(|_| OwnedAttemptError::InvalidLifecycle)?;

        Ok(())
    }

    // -----------------------------------------------------------------
    // Internal native observation helpers
    // -----------------------------------------------------------------

    fn observe_original_parent(&self) -> OwnedAttemptResult<CgroupEvents> {
        let parent = self
            .parent
            .as_ref()
            .ok_or(OwnedAttemptError::ParentUnavailable)?;

        if parent.path() != self.cgroup_plan.kernel_parent() {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        // AttemptParent independently checks the
        // pinned identity and infrastructure owner.
        Ok(parent.observe()?)
    }

    fn require_original_empty_parent(&self) -> OwnedAttemptResult<()> {
        require_empty_parent(self.observe_original_parent()?)
    }
}

// ---------------------------------------------------------------------
// Regression tests
// ---------------------------------------------------------------------
// ---------------------------------------------------------------------
// Trusted Docker engine verification
// ---------------------------------------------------------------------

async fn verify_attempt_engine(
    transport: &DockerTransport,
    creation: &ContainerCreationReceipt,
    expected_driver: &str,
    deadline: Instant,
) -> OwnedAttemptResult<()> {
    check_deadline(deadline)?;

    let engine_id = creation
        .plan()
        .labels()
        .get("io.quantdesk.engine")
        .ok_or(OwnedAttemptError::InvalidBinding)?;

    let engine = verify_engine(transport, engine_id, deadline)
        .await
        .map_err(|_| OwnedAttemptError::EngineVerificationFailed)?;

    if engine.cgroup_driver() != expected_driver {
        return Err(OwnedAttemptError::UnsupportedDriver);
    }

    check_deadline(deadline)?;

    Ok(())
}

// ---------------------------------------------------------------------
// Independent Docker absence verification
// ---------------------------------------------------------------------

async fn observe_container_absence(
    transport: &DockerTransport,
    creation: &ContainerCreationReceipt,
    deadline: Instant,
) -> OwnedAttemptResult<()> {
    check_deadline(deadline)?;

    let expected_id = creation.identity().runtime_id();

    // -------------------------------------------------------------
    // 1. Exact immutable runtime ID
    // -------------------------------------------------------------

    let exact_output = transport
        .list_created_container_by_id(creation, deadline)
        .await?;

    if !exact_output.stderr().is_empty() {
        return Err(OwnedAttemptError::Inspection(
            InspectionError::InvalidResponse,
        ));
    }

    match verify_container_absence_output(exact_output.stdout(), expected_id)? {
        ContainerPresence::Absent => {}

        ContainerPresence::Present => {
            return Err(OwnedAttemptError::ContainerStillPresent);
        }
    }

    check_deadline(deadline)?;

    // -------------------------------------------------------------
    // 2. Immutable attempt labels
    // -------------------------------------------------------------

    let attempt_output = transport
        .list_attempt_containers(creation, deadline)
        .await?;

    if !attempt_output.stderr().is_empty() {
        return Err(OwnedAttemptError::Inspection(
            InspectionError::InvalidResponse,
        ));
    }

    match verify_container_absence_output(attempt_output.stdout(), expected_id)? {
        ContainerPresence::Absent => {}

        ContainerPresence::Present => {
            return Err(OwnedAttemptError::ContainerStillPresent);
        }
    }

    check_deadline(deadline)?;

    // -------------------------------------------------------------
    // 3. Deterministic attempt container name
    // -------------------------------------------------------------

    let named_output = transport.list_named_containers(creation, deadline).await?;

    if !named_output.stderr().is_empty() {
        return Err(OwnedAttemptError::Inspection(
            InspectionError::InvalidResponse,
        ));
    }

    match verify_container_absence_output(named_output.stdout(), expected_id)? {
        ContainerPresence::Absent => {}

        ContainerPresence::Present => {
            return Err(OwnedAttemptError::ContainerStillPresent);
        }
    }

    check_deadline(deadline)?;

    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;

    use crate::runtime::cgroup_events::parse_cgroup_events;

    fn events(populated: bool, frozen: bool) -> CgroupEvents {
        let document = format!(
            "populated {}\nfrozen {}\n",
            u8::from(populated),
            u8::from(frozen),
        );

        parse_cgroup_events(document.as_bytes()).unwrap()
    }

    #[test]
    fn accepts_empty_unfrozen_parent() {
        let evidence = events(false, false);

        assert_eq!(classify_parent(evidence).unwrap(), ParentPopulation::Empty,);

        assert!(require_empty_parent(evidence).is_ok());
    }

    #[test]
    fn distinguishes_populated_parent_from_empty() {
        let evidence = events(true, false);

        assert_eq!(
            classify_parent(evidence).unwrap(),
            ParentPopulation::Populated,
        );

        assert!(matches!(
            require_empty_parent(evidence),
            Err(OwnedAttemptError::ParentPopulated)
        ));
    }

    #[test]
    fn rejects_frozen_parent_even_when_empty() {
        for populated in [false, true] {
            let evidence = events(populated, true);

            assert!(matches!(
                classify_parent(evidence),
                Err(OwnedAttemptError::ParentFrozen)
            ));

            assert!(matches!(
                require_empty_parent(evidence),
                Err(OwnedAttemptError::ParentFrozen)
            ));
        }
    }

    #[test]
    fn rejects_expired_observation_deadline() {
        assert!(matches!(
            check_deadline(Instant::now()),
            Err(OwnedAttemptError::DeadlineExceeded)
        ));
    }
    #[test]
    fn accepts_exact_terminal_docker_observation() {
        let observation = ProcessObservation::Exited {
            exit_code: 42,
            oom_killed: false,
            started_at: "2026-12-06T12:00:00Z".to_owned(),
        };

        assert!(
            require_matching_terminal_observation(&observation, "2026-12-06T12:00:00Z", 42,)
                .is_ok()
        );
    }

    #[test]
    fn rejects_terminal_exit_code_substitution() {
        let observation = ProcessObservation::Exited {
            exit_code: 1,
            oom_killed: false,
            started_at: "2026-12-06T12:00:00Z".to_owned(),
        };

        assert!(matches!(
            require_matching_terminal_observation(&observation, "2026-12-06T12:00:00Z", 42,),
            Err(OwnedAttemptError::TerminalObservationMismatch)
        ));
    }

    #[test]
    fn rejects_terminal_launch_timestamp_substitution() {
        let observation = ProcessObservation::Exited {
            exit_code: 42,
            oom_killed: false,
            started_at: "2026-12-06T12:00:01Z".to_owned(),
        };

        assert!(matches!(
            require_matching_terminal_observation(&observation, "2026-12-06T12:00:00Z", 42,),
            Err(OwnedAttemptError::TerminalObservationMismatch)
        ));
    }

    #[test]
    fn rejects_running_or_never_started_observation() {
        for observation in [
            ProcessObservation::NeverStarted,
            ProcessObservation::Running {
                pid: 1234,
                oom_killed: false,
                started_at: "2026-12-06T12:00:00Z".to_owned(),
            },
        ] {
            assert!(matches!(
                require_matching_terminal_observation(&observation, "2026-12-06T12:00:00Z", 42,),
                Err(OwnedAttemptError::TerminalObservationMismatch)
            ));
        }
    }
}
