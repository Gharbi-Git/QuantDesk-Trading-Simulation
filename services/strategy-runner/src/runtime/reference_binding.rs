//! M05 — Native gated reference execution.
//!
//! Establishes trusted launcher readiness and native
//! process membership before authorizing execution.
//!
//! Requires exclusive trusted control of the Docker
//! engine, host process namespace and cgroup hierarchy.
//!
//! Release acknowledgement is not quiescence evidence.
//! This module never authorizes resource removal.

use std::error::Error;
use std::fmt;
use std::fs::File;
use std::io::Read;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};

use rustix::fs::{Mode, OFlags, fstatfs, open, openat};

use super::attempt_cgroup::{MAX_MEMBERSHIP_BYTES, parse_unified_membership};

use super::cgroup_events::CgroupEvents;

use super::cgroup_observer::{AttemptParent, CgroupPath, ParentError};

use super::docker_container::{ContainerCreationReceipt, ContainerLaunchMode};

use super::docker_engine::verify_engine;
use super::docker_image::VerifiedImage;

use super::docker_inspection::{
    InspectionError, InspectionExpectation, ProcessObservation, VerificationRequest,
    verify_container_observation, verify_unstarted_configuration_for_mode,
};

use super::docker_start::{ReferenceExit, StartError};

use super::docker_transport::{CapturedOutput, DockerTransport};

use super::reference_gate::{
    GATE_EXIT_CANCELLED, GATE_EXIT_FAILURE, GATE_EXIT_TIMEOUT, GateError, MAX_COMMAND_LINE_BYTES,
    MAX_STATUS_BYTES, gate_signal_handlers_ready,
};

use super::native_execution_watchdog::{
    NativeExecutionWatchdog, NativeWatchdogError, NativeWatchdogReport,
};
use super::sandbox_lifecycle::{SandboxIdentity, SandboxLifecycle, SandboxPhase, StopReason};
use super::script_gate::ScriptGateCommand;

const PROC_ROOT: &str = "/proc";

const PROC_SUPER_MAGIC: u64 = 0x0000_9fa0;

const POLL_INTERVAL: Duration = Duration::from_millis(50);

// ---------------------------------------------------------------------
// Runtime binding errors
// ---------------------------------------------------------------------

#[derive(Debug)]
pub enum RuntimeBindingError {
    InvalidBinding,
    InvalidLifecycle,
    InvalidProcessIdentity,
    ProcessOpenFailed,
    ProcessReadFailed,
    WrongFilesystem,
    InvalidMembership,
    MembershipMismatch,
    ParentNotPopulated,
    ParentAlreadyPopulated,
    ParentFrozen,
    LaunchChanged,
    MissingRunningObservation,
    EngineVerificationFailed,
    TransportFailed,
    InvalidMutationResponse,
    LifecycleTransitionFailed,
    CancelledBeforeLaunch,
    CancelledBeforeRelease,
    GateExitedBeforeRelease(i32),
    GateOutcomeUncertain(i32),
    StillRunningAfterStop,
    DeadlineExceeded,

    Watchdog(NativeWatchdogError),
    Gate(GateError),
    Parent(ParentError),
    Inspection(InspectionError),
    Startup(StartError),
}

impl fmt::Display for RuntimeBindingError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Runtime binding failed: {self:?}")
    }
}

impl Error for RuntimeBindingError {}

impl From<ParentError> for RuntimeBindingError {
    fn from(error: ParentError) -> Self {
        Self::Parent(error)
    }
}

impl From<InspectionError> for RuntimeBindingError {
    fn from(error: InspectionError) -> Self {
        Self::Inspection(error)
    }
}

impl From<StartError> for RuntimeBindingError {
    fn from(error: StartError) -> Self {
        Self::Startup(error)
    }
}

impl From<GateError> for RuntimeBindingError {
    fn from(error: GateError) -> Self {
        Self::Gate(error)
    }
}

impl From<NativeWatchdogError> for RuntimeBindingError {
    fn from(error: NativeWatchdogError) -> Self {
        Self::Watchdog(error)
    }
}

pub type RuntimeBindingResult<T> = Result<T, RuntimeBindingError>;

// ---------------------------------------------------------------------
// Verified runtime binding
// ---------------------------------------------------------------------

/// Membership established while the trusted launcher
/// was waiting for authorization.
///
/// Returned to the owner only after release has been
/// acknowledged and terminal process state observed.
///
/// Does not independently prove continuous placement,
/// successful script execution or quiescence.
#[derive(Debug)]
pub struct RuntimeBinding {
    identity: SandboxIdentity,
    parent: CgroupPath,
    process_path: CgroupPath,
    pid: u32,
    started_at: String,
    watchdog_report: Option<NativeWatchdogReport>,
}

impl RuntimeBinding {
    pub fn identity(&self) -> &SandboxIdentity {
        &self.identity
    }

    pub fn parent(&self) -> &CgroupPath {
        &self.parent
    }

    pub fn process_path(&self) -> &CgroupPath {
        &self.process_path
    }

    pub fn pid(&self) -> u32 {
        self.pid
    }

    pub fn started_at(&self) -> &str {
        &self.started_at
    }

    pub fn matches(&self, creation: &ContainerCreationReceipt) -> bool {
        let plan = creation.plan().cgroup_plan();

        creation.plan().launch_mode() == ContainerLaunchMode::GatedReference
            && self.identity == *creation.identity()
            && &self.parent == plan.kernel_parent()
            && plan
                .verify_membership_path(creation.identity().runtime_id(), &self.process_path)
                .is_ok()
    }
    /// Returns historical watchdog evidence retained
    /// following verified terminal process observation.
    pub fn watchdog_report(&self) -> Option<&NativeWatchdogReport> {
        self.watchdog_report.as_ref()
    }
}

// ---------------------------------------------------------------------
// Pinned Linux process directory
// ---------------------------------------------------------------------

struct PinnedProcess {
    directory: File,
}

impl PinnedProcess {
    fn open(pid: u32) -> RuntimeBindingResult<Self> {
        validate_pid(pid)?;

        let root = File::from(
            open(
                PROC_ROOT,
                OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
                Mode::empty(),
            )
            .map_err(|_| RuntimeBindingError::ProcessOpenFailed)?,
        );

        ensure_procfs(&root)?;

        let directory = File::from(
            openat(
                &root,
                pid.to_string().as_str(),
                OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
                Mode::empty(),
            )
            .map_err(|_| RuntimeBindingError::ProcessOpenFailed)?,
        );

        ensure_procfs(&directory)?;

        Ok(Self { directory })
    }

    fn read_file(&self, name: &str, maximum: usize) -> RuntimeBindingResult<Vec<u8>> {
        let descriptor = openat(
            &self.directory,
            name,
            OFlags::RDONLY | OFlags::NOFOLLOW | OFlags::CLOEXEC | OFlags::NONBLOCK,
            Mode::empty(),
        )
        .map_err(|_| RuntimeBindingError::ProcessReadFailed)?;

        let file = File::from(descriptor);

        ensure_procfs(&file)?;

        let metadata = file
            .metadata()
            .map_err(|_| RuntimeBindingError::ProcessReadFailed)?;

        if !metadata.is_file() {
            return Err(RuntimeBindingError::ProcessReadFailed);
        }

        let mut bytes = Vec::with_capacity(256);

        file.take((maximum + 1) as u64)
            .read_to_end(&mut bytes)
            .map_err(|_| RuntimeBindingError::ProcessReadFailed)?;

        if bytes.len() > maximum {
            return Err(RuntimeBindingError::ProcessReadFailed);
        }

        Ok(bytes)
    }

    fn membership(&self) -> RuntimeBindingResult<CgroupPath> {
        let bytes = self.read_file("cgroup", MAX_MEMBERSHIP_BYTES)?;

        parse_unified_membership(&bytes).map_err(|_| RuntimeBindingError::InvalidMembership)
    }

    fn gate_ready(&self, expected_gate: &ScriptGateCommand) -> RuntimeBindingResult<bool> {
        let command_line = self.read_file("cmdline", MAX_COMMAND_LINE_BYTES)?;

        // Independently verify the original pinned
        // Linux process against the complete expected
        // immutable general launcher command.
        expected_gate
            .verify_command_line(&command_line)
            .map_err(|_| GateError::InvalidCommandLine)?;

        // Exact command-line evidence alone is
        // insufficient. Both signal handlers must
        // also be installed and available.
        let status = self.read_file("status", MAX_STATUS_BYTES)?;

        Ok(gate_signal_handlers_ready(&status)?)
    }
}

fn validate_pid(pid: u32) -> RuntimeBindingResult<()> {
    if pid == 0 || pid > i32::MAX as u32 {
        Err(RuntimeBindingError::InvalidProcessIdentity)
    } else {
        Ok(())
    }
}

fn ensure_procfs(file: &File) -> RuntimeBindingResult<()> {
    let information = fstatfs(file).map_err(|_| RuntimeBindingError::ProcessReadFailed)?;

    if information.f_type as u64 != PROC_SUPER_MAGIC {
        return Err(RuntimeBindingError::WrongFilesystem);
    }

    Ok(())
}

// ---------------------------------------------------------------------
// Parent and process evidence
// ---------------------------------------------------------------------

fn require_live_parent(events: CgroupEvents) -> RuntimeBindingResult<()> {
    if events.frozen() {
        return Err(RuntimeBindingError::ParentFrozen);
    }

    if !events.populated() {
        return Err(RuntimeBindingError::ParentNotPopulated);
    }

    Ok(())
}

fn require_initial_empty_parent(events: CgroupEvents) -> RuntimeBindingResult<()> {
    if events.frozen() {
        return Err(RuntimeBindingError::ParentFrozen);
    }

    if events.populated() {
        return Err(RuntimeBindingError::ParentAlreadyPopulated);
    }

    Ok(())
}

fn require_same_launch(
    observation: &ProcessObservation,
    expected_pid: u32,
    expected_started_at: &str,
) -> RuntimeBindingResult<()> {
    match observation {
        ProcessObservation::Running { pid, started_at }
            if *pid == expected_pid && started_at == expected_started_at =>
        {
            Ok(())
        }

        _ => Err(RuntimeBindingError::LaunchChanged),
    }
}

fn check_deadline(deadline: Instant) -> RuntimeBindingResult<()> {
    if Instant::now() < deadline {
        Ok(())
    } else {
        Err(RuntimeBindingError::DeadlineExceeded)
    }
}

async fn wait_for_next_observation(deadline: Instant) -> RuntimeBindingResult<()> {
    check_deadline(deadline)?;

    let remaining = deadline.saturating_duration_since(Instant::now());

    tokio::time::sleep(POLL_INTERVAL.min(remaining)).await;

    check_deadline(deadline)
}

// ---------------------------------------------------------------------
// Gate authorization decisions
// ---------------------------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum GateAction {
    Wait,
    Cancel,
    Release,
}

fn gate_action(ready: bool, cancelled: bool) -> GateAction {
    if cancelled {
        GateAction::Cancel
    } else if ready {
        GateAction::Release
    } else {
        GateAction::Wait
    }
}

fn cancellation_requested(cancellation: &AtomicBool) -> bool {
    cancellation.load(Ordering::Acquire)
}

// ---------------------------------------------------------------------
// Strict mutation response verification
// ---------------------------------------------------------------------

fn verify_identity_response(bytes: &[u8], expected_identity: &str) -> RuntimeBindingResult<()> {
    let response =
        std::str::from_utf8(bytes).map_err(|_| RuntimeBindingError::InvalidMutationResponse)?;

    let identity = response
        .strip_suffix("\r\n")
        .or_else(|| response.strip_suffix('\n'))
        .unwrap_or(response);

    if expected_identity.len() != 64
        || !expected_identity
            .bytes()
            .all(|byte| byte.is_ascii_digit() || matches!(byte, b'a'..=b'f'))
        || identity != expected_identity
    {
        return Err(RuntimeBindingError::InvalidMutationResponse);
    }

    Ok(())
}
pub(super) fn verify_mutation_response(
    output: &CapturedOutput,
    creation: &ContainerCreationReceipt,
) -> RuntimeBindingResult<()> {
    if !output.stderr().is_empty() {
        return Err(RuntimeBindingError::InvalidMutationResponse);
    }

    verify_identity_response(output.stdout(), creation.identity().runtime_id())
}

// ---------------------------------------------------------------------
// Independent engine and Docker observation
// ---------------------------------------------------------------------

pub(super) async fn inspect_process(
    transport: &DockerTransport,
    creation: &ContainerCreationReceipt,
    image: &VerifiedImage,
    deadline: Instant,
) -> RuntimeBindingResult<ProcessObservation> {
    check_deadline(deadline)?;

    let engine_id = creation
        .plan()
        .labels()
        .get("io.quantdesk.engine")
        .ok_or(RuntimeBindingError::InvalidBinding)?;

    let engine = verify_engine(transport, engine_id, deadline)
        .await
        .map_err(|_| RuntimeBindingError::EngineVerificationFailed)?;

    if engine.cgroup_driver() != creation.plan().cgroup_plan().driver().as_str() {
        return Err(RuntimeBindingError::EngineVerificationFailed);
    }

    let output = transport
        .inspect_created_container(creation, deadline)
        .await
        .map_err(|_| RuntimeBindingError::TransportFailed)?;

    if !output.stderr().is_empty() {
        return Err(RuntimeBindingError::TransportFailed);
    }

    let observation = verify_container_observation(
        output.stdout(),
        InspectionExpectation {
            plan: creation.plan(),
            identity: creation.identity(),
            image_environment: image.environment_variables(),
            image_labels: image.image_labels(),
        },
    )?;

    check_deadline(deadline)?;

    Ok(observation)
}

// ---------------------------------------------------------------------
// Terminal process observation
// ---------------------------------------------------------------------

fn require_terminal_launch(
    observed_started_at: &str,
    expected_started_at: Option<&str>,
) -> RuntimeBindingResult<()> {
    if expected_started_at.is_some_and(|expected| observed_started_at != expected) {
        return Err(RuntimeBindingError::LaunchChanged);
    }

    Ok(())
}

fn record_exit(
    lifecycle: &mut SandboxLifecycle,
    creation: &ContainerCreationReceipt,
    observation: ProcessObservation,
    expected_started_at: Option<&str>,
) -> RuntimeBindingResult<ReferenceExit> {
    match observation {
        ProcessObservation::Exited {
            exit_code,
            oom_killed,
            started_at,
        } => {
            require_terminal_launch(&started_at, expected_started_at)?;

            lifecycle
                .observe_process_exit(creation.identity(), exit_code)
                .map_err(|_| RuntimeBindingError::LifecycleTransitionFailed)?;

            Ok(ReferenceExit {
                exit_code,
                oom_killed,
            })
        }

        ProcessObservation::Running { .. } => Err(RuntimeBindingError::StillRunningAfterStop),

        ProcessObservation::NeverStarted => Err(RuntimeBindingError::LaunchChanged),
    }
}

/// A release response does not prove that the
/// interpreter replacement actually succeeded.
fn verify_released_exit(
    exit: ReferenceExit,
    cancellation_observed: bool,
) -> RuntimeBindingResult<ReferenceExit> {
    if matches!(exit.exit_code, GATE_EXIT_TIMEOUT | GATE_EXIT_FAILURE)
        || (exit.exit_code == GATE_EXIT_CANCELLED && !cancellation_observed)
    {
        return Err(RuntimeBindingError::GateOutcomeUncertain(exit.exit_code));
    }

    Ok(exit)
}

async fn stop_and_record(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    creation: &ContainerCreationReceipt,
    image: &VerifiedImage,
    started_at: &str,
    deadline: Instant,
) -> RuntimeBindingResult<ReferenceExit> {
    check_deadline(deadline)?;

    // Record cancellation intent before issuing
    // the mutating Docker command.
    lifecycle
        .request_stop(StopReason::UserCancelled)
        .map_err(|_| RuntimeBindingError::LifecycleTransitionFailed)?;

    let output = transport
        .stop_created_container(creation, deadline)
        .await
        .map_err(|_| RuntimeBindingError::TransportFailed)?;

    verify_mutation_response(&output, creation)?;

    let terminal = inspect_process(transport, creation, image, deadline).await?;

    record_exit(lifecycle, creation, terminal, Some(started_at))
}

// ---------------------------------------------------------------------
// Native trusted launcher observation
// ---------------------------------------------------------------------

fn observe_gate_membership(
    process: &PinnedProcess,
    creation: &ContainerCreationReceipt,
    parent: &AttemptParent,
    expected_gate: &ScriptGateCommand,
) -> RuntimeBindingResult<(CgroupPath, bool)> {
    let plan = creation.plan().cgroup_plan();

    if parent.path() != plan.kernel_parent() {
        return Err(RuntimeBindingError::InvalidBinding);
    }

    let membership = process.membership()?;

    plan.verify_membership_path(creation.identity().runtime_id(), &membership)
        .map_err(|_| RuntimeBindingError::MembershipMismatch)?;

    require_live_parent(parent.observe()?)?;

    // Verify both the original native process
    // placement and the immutable selected
    // Python launcher command.
    let ready = process.gate_ready(expected_gate)?;

    Ok((membership, ready))
}

// ---------------------------------------------------------------------
// Post-release process observation
// ---------------------------------------------------------------------
struct ReleasedExecutionContext<'a> {
    binding: &'a RuntimeBinding,
    watchdog: &'a NativeExecutionWatchdog,
}
async fn observe_released_execution(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    creation: &ContainerCreationReceipt,
    image: &VerifiedImage,
    context: ReleasedExecutionContext<'_>,
    cancellation: &AtomicBool,
    deadline: Instant,
) -> RuntimeBindingResult<ReferenceExit> {
    let ReleasedExecutionContext { binding, watchdog } = context;
    loop {
        check_deadline(deadline)?;

        let observation = inspect_process(transport, creation, image, deadline).await?;

        match observation {
            ProcessObservation::NeverStarted => {
                return Err(RuntimeBindingError::LaunchChanged);
            }

            ProcessObservation::Exited { .. } => {
                // Preserve existing natural exit
                // precedence over later cancellation.
                let exit =
                    record_exit(lifecycle, creation, observation, Some(binding.started_at()))?;

                return verify_released_exit(exit, false);
            }

            ProcessObservation::Running { .. } => {
                require_same_launch(&observation, binding.pid(), binding.started_at())?;

                if cancellation_requested(cancellation) {
                    watchdog.note_cancellation();

                    // Existing supervisor remains
                    // the only termination owner.
                    let exit = stop_and_record(
                        transport,
                        lifecycle,
                        creation,
                        image,
                        binding.started_at(),
                        deadline,
                    )
                    .await?;

                    return verify_released_exit(exit, true);
                }

                // Observe resource accounting from
                // the original pinned child cgroup.
                //
                // No Docker command is issued by
                // the native watchdog.
                let sampling_failure = watchdog.sample_running()?;

                if sampling_failure.is_some() {
                    // The process may have exited
                    // between Docker inspection and
                    // native resource observation.
                    //
                    // Confirm its actual state
                    // before recording a failure.
                    let current = inspect_process(transport, creation, image, deadline).await?;

                    match current {
                        ProcessObservation::Exited { .. } => {
                            let exit = record_exit(
                                lifecycle,
                                creation,
                                current,
                                Some(binding.started_at()),
                            )?;

                            return verify_released_exit(exit, false);
                        }

                        ProcessObservation::Running { .. } => {
                            require_same_launch(&current, binding.pid(), binding.started_at())?;

                            if cancellation_requested(cancellation) {
                                watchdog.note_cancellation();

                                let exit = stop_and_record(
                                    transport,
                                    lifecycle,
                                    creation,
                                    image,
                                    binding.started_at(),
                                    deadline,
                                )
                                .await?;

                                return verify_released_exit(exit, true);
                            }

                            // Genuine observation failure
                            // for an independently observed
                            // still-running execution.
                            watchdog.record_sampling_failure()?;
                        }

                        ProcessObservation::NeverStarted => {
                            return Err(RuntimeBindingError::LaunchChanged);
                        }
                    }
                }
            }
        }

        wait_for_next_observation(deadline).await?;
    }
}

// ---------------------------------------------------------------------
// Controlled gated reference execution
// ---------------------------------------------------------------------

/// Starts the trusted launcher, independently verifies
/// native membership and releases the reference script.
///
/// A successful result includes a verified process exit
/// and previously established launcher membership.
///
/// No automatic retries or resource removal occur.
pub(super) async fn execute_bound_reference(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: VerificationRequest<'_>,
    parent: &AttemptParent,
    cancellation: &AtomicBool,
    deadline: Instant,
) -> RuntimeBindingResult<(ReferenceExit, RuntimeBinding)> {
    if lifecycle.phase() != SandboxPhase::Created
        || lifecycle.launch_requested()
        || lifecycle.stop_reason().is_some()
    {
        return Err(RuntimeBindingError::InvalidLifecycle);
    }

    let creation = request.creation;

    if creation.plan().launch_mode() != ContainerLaunchMode::GatedReference
        || creation.identity().attempt() != lifecycle.attempt()
        || parent.path() != creation.plan().cgroup_plan().kernel_parent()
    {
        return Err(RuntimeBindingError::InvalidBinding);
    }

    // Construct the expected launcher directly from
    // the authoritative immutable specification.
    //
    // Never reconstruct expected process arguments
    // from an observed native process.
    let expected_gate = ScriptGateCommand::from_specification(request.specification)
        .map_err(|_| RuntimeBindingError::InvalidBinding)?;

    // Retain the original selected entry-point
    // association before allowing startup.
    if creation
        .plan()
        .labels()
        .get("io.quantdesk.source.entry-path")
        .map(String::as_str)
        != Some(expected_gate.relative_entry_point())
    {
        return Err(RuntimeBindingError::InvalidBinding);
    }

    check_deadline(deadline)?;

    if cancellation_requested(cancellation) {
        lifecycle
            .request_stop(StopReason::UserCancelled)
            .map_err(|_| RuntimeBindingError::LifecycleTransitionFailed)?;

        return Err(RuntimeBindingError::CancelledBeforeLaunch);
    }

    // Independently reconstruct and verify the
    // complete gated creation configuration.
    let image = verify_unstarted_configuration_for_mode(
        transport,
        lifecycle,
        &request,
        ContainerLaunchMode::GatedReference,
        deadline,
    )
    .await?;

    require_initial_empty_parent(parent.observe()?)?;

    check_deadline(deadline)?;

    if cancellation_requested(cancellation) {
        lifecycle
            .request_stop(StopReason::UserCancelled)
            .map_err(|_| RuntimeBindingError::LifecycleTransitionFailed)?;

        return Err(RuntimeBindingError::CancelledBeforeLaunch);
    }

    lifecycle
        .begin_start()
        .map_err(|_| RuntimeBindingError::LifecycleTransitionFailed)?;

    // The gate is now allowed to start.
    // The reference script is not yet authorized.
    let output = transport
        .start_created_container(creation, deadline)
        .await
        .map_err(|_| RuntimeBindingError::TransportFailed)?;

    verify_mutation_response(&output, creation)?;

    let initial = inspect_process(transport, creation, &image, deadline).await?;

    let (pid, started_at) = match initial {
        ProcessObservation::Running { pid, started_at } => {
            lifecycle
                .observe_started(creation.identity())
                .map_err(|_| RuntimeBindingError::LifecycleTransitionFailed)?;

            (pid, started_at)
        }

        ProcessObservation::Exited { .. } => {
            let exit = record_exit(lifecycle, creation, initial, None)?;

            return Err(RuntimeBindingError::GateExitedBeforeRelease(exit.exit_code));
        }

        ProcessObservation::NeverStarted => {
            return Err(RuntimeBindingError::MissingRunningObservation);
        }
    };

    // Cancellation is possible before the native
    // process descriptor is even opened.
    if cancellation_requested(cancellation) {
        stop_and_record(
            transport,
            lifecycle,
            creation,
            &image,
            &started_at,
            deadline,
        )
        .await?;

        return Err(RuntimeBindingError::CancelledBeforeRelease);
    }

    // Retain the original process descriptor
    // throughout all readiness checks and release.
    let process = PinnedProcess::open(pid)?;

    let mut binding = loop {
        check_deadline(deadline)?;

        let observation = inspect_process(transport, creation, &image, deadline).await?;

        if matches!(observation, ProcessObservation::Exited { .. }) {
            let exit = record_exit(lifecycle, creation, observation, Some(&started_at))?;

            return Err(RuntimeBindingError::GateExitedBeforeRelease(exit.exit_code));
        }

        require_same_launch(&observation, pid, &started_at)?;

        if cancellation_requested(cancellation) {
            stop_and_record(
                transport,
                lifecycle,
                creation,
                &image,
                &started_at,
                deadline,
            )
            .await?;

            return Err(RuntimeBindingError::CancelledBeforeRelease);
        }

        let (first_membership, first_ready) =
            observe_gate_membership(&process, creation, parent, &expected_gate)?;

        if !first_ready {
            wait_for_next_observation(deadline).await?;
            continue;
        }

        // Confirm the same Docker launch between
        // two observations of the original process.
        let second_observation = inspect_process(transport, creation, &image, deadline).await?;

        require_same_launch(&second_observation, pid, &started_at)?;

        let (second_membership, second_ready) =
            observe_gate_membership(&process, creation, parent, &expected_gate)?;

        if first_membership != second_membership {
            return Err(RuntimeBindingError::MembershipMismatch);
        }

        check_deadline(deadline)?;

        match gate_action(second_ready, cancellation_requested(cancellation)) {
            GateAction::Wait => {
                wait_for_next_observation(deadline).await?;
            }

            GateAction::Cancel => {
                stop_and_record(
                    transport,
                    lifecycle,
                    creation,
                    &image,
                    &started_at,
                    deadline,
                )
                .await?;

                return Err(RuntimeBindingError::CancelledBeforeRelease);
            }

            GateAction::Release => {
                break RuntimeBinding {
                    identity: creation.identity().clone(),
                    parent: parent.path().clone(),
                    process_path: second_membership,
                    pid,
                    started_at: started_at.clone(),
                    watchdog_report: None,
                };
            }
        }
    };

    if !binding.matches(creation) {
        return Err(RuntimeBindingError::InvalidBinding);
    }

    check_deadline(deadline)?;

    // Final cancellation check before committing
    // to the release operation.
    if cancellation_requested(cancellation) {
        stop_and_record(
            transport,
            lifecycle,
            creation,
            &image,
            binding.started_at(),
            deadline,
        )
        .await?;

        return Err(RuntimeBindingError::CancelledBeforeRelease);
    }

    // -----------------------------------------------------
    // E6.2b — Native execution watchdog
    // -----------------------------------------------------

    let watchdog = NativeExecutionWatchdog::arm(creation, binding.process_path(), deadline)?;

    // Resource observation must not substitute for
    // the original trusted process binding.
    //
    // Re-establish native membership following
    // baseline capture and before authorization.
    let current_membership = process.membership()?;

    if &current_membership != binding.process_path() {
        return Err(RuntimeBindingError::MembershipMismatch);
    }

    creation
        .plan()
        .cgroup_plan()
        .verify_membership_path(creation.identity().runtime_id(), &current_membership)
        .map_err(|_| RuntimeBindingError::MembershipMismatch)?;

    require_live_parent(parent.observe()?)?;

    // Re-establish the execution deadline after
    // the additional native observations.
    check_deadline(deadline)?;

    // Preserve cancellation-before-release
    // semantics even during baseline capture.
    if cancellation_requested(cancellation) {
        watchdog.note_cancellation();

        stop_and_record(
            transport,
            lifecycle,
            creation,
            &image,
            binding.started_at(),
            deadline,
        )
        .await?;

        return Err(RuntimeBindingError::CancelledBeforeRelease);
    }

    // One release command, outside the readiness
    // loop. Never retry an uncertain signal delivery.
    let release = transport
        .release_created_container(creation, deadline)
        .await
        .map_err(|_| RuntimeBindingError::TransportFailed)?;

    verify_mutation_response(&release, creation)?;

    // The original process descriptor was retained
    // across authorization. No subsequent launcher
    // command-line check is expected after execv().
    drop(process);

    // Membership is already established, so even
    // an immediately exiting reference script can
    // be observed through its terminal state.

    let exit = observe_released_execution(
        transport,
        lifecycle,
        creation,
        &image,
        ReleasedExecutionContext {
            binding: &binding,
            watchdog: &watchdog,
        },
        cancellation,
        deadline,
    )
    .await?;

    // Terminal process state has been established.
    //
    // Closing the watchdog does not authorize
    // container removal or source disposal.
    // Those remain the existing supervisor's
    // responsibility.
    let report = watchdog.finish().await?;

    binding.watchdog_report = Some(report);

    Ok((exit, binding))
}

// ---------------------------------------------------------------------
// Regression tests
// ---------------------------------------------------------------------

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
    fn rejects_invalid_process_identifiers() {
        assert!(matches!(
            validate_pid(0),
            Err(RuntimeBindingError::InvalidProcessIdentity)
        ));

        assert!(matches!(
            validate_pid(u32::MAX),
            Err(RuntimeBindingError::InvalidProcessIdentity)
        ));

        assert!(validate_pid(1).is_ok());
    }

    #[test]
    fn accepts_only_populated_unfrozen_parent() {
        assert!(require_live_parent(events(true, false)).is_ok());

        assert!(matches!(
            require_live_parent(events(false, false)),
            Err(RuntimeBindingError::ParentNotPopulated)
        ));

        for populated in [false, true] {
            assert!(matches!(
                require_live_parent(events(populated, true)),
                Err(RuntimeBindingError::ParentFrozen)
            ));
        }
    }

    #[test]
    fn accepts_unchanged_running_launch() {
        let started_at = "2026-12-05T12:00:00Z";

        let observation = ProcessObservation::Running {
            pid: 1234,
            started_at: started_at.to_owned(),
        };

        assert!(require_same_launch(&observation, 1234, started_at,).is_ok());
    }

    #[test]
    fn rejects_pid_timestamp_and_state_substitution() {
        let started_at = "2026-12-05T12:00:00Z";

        for observation in [
            ProcessObservation::Running {
                pid: 4321,
                started_at: started_at.to_owned(),
            },
            ProcessObservation::Running {
                pid: 1234,
                started_at: "2026-12-05T12:00:01Z".to_owned(),
            },
            ProcessObservation::NeverStarted,
            ProcessObservation::Exited {
                exit_code: 0,
                oom_killed: false,
                started_at: started_at.to_owned(),
            },
        ] {
            assert!(matches!(
                require_same_launch(&observation, 1234, started_at,),
                Err(RuntimeBindingError::LaunchChanged)
            ));
        }
    }

    #[test]
    fn rejects_expired_runtime_binding_deadline() {
        assert!(matches!(
            check_deadline(Instant::now()),
            Err(RuntimeBindingError::DeadlineExceeded)
        ));
    }

    #[test]
    fn requires_empty_unfrozen_parent_before_start() {
        assert!(require_initial_empty_parent(events(false, false)).is_ok());

        assert!(matches!(
            require_initial_empty_parent(events(true, false)),
            Err(RuntimeBindingError::ParentAlreadyPopulated)
        ));

        for populated in [false, true] {
            assert!(matches!(
                require_initial_empty_parent(events(populated, true)),
                Err(RuntimeBindingError::ParentFrozen)
            ));
        }
    }

    #[test]
    fn cancellation_precedes_gate_authorization() {
        assert_eq!(gate_action(false, false), GateAction::Wait,);

        assert_eq!(gate_action(true, false), GateAction::Release,);

        assert_eq!(gate_action(false, true), GateAction::Cancel,);

        assert_eq!(gate_action(true, true), GateAction::Cancel,);
    }

    #[test]
    fn verifies_exact_mutation_identity_response() {
        let identity = "a".repeat(64);

        for valid in [
            identity.clone(),
            format!("{identity}\n"),
            format!("{identity}\r\n"),
        ] {
            assert!(verify_identity_response(valid.as_bytes(), &identity,).is_ok());
        }

        for invalid in [
            String::new(),
            "a".repeat(12),
            "b".repeat(64),
            format!(" {identity}"),
            format!("{identity} "),
            format!("{identity}\n\n"),
            format!("{identity}\n{identity}"),
        ] {
            assert!(matches!(
                verify_identity_response(invalid.as_bytes(), &identity,),
                Err(RuntimeBindingError::InvalidMutationResponse)
            ));
        }

        assert!(verify_identity_response(&[0xff], &identity).is_err());

        assert!(verify_identity_response(b"short", "short").is_err());
    }

    #[test]
    fn rejects_terminal_launch_timestamp_substitution() {
        let expected = "2026-12-05T12:00:00Z";

        assert!(require_terminal_launch(expected, Some(expected),).is_ok());

        assert!(matches!(
            require_terminal_launch("2026-12-05T12:00:01Z", Some(expected),),
            Err(RuntimeBindingError::LaunchChanged)
        ));
    }

    #[test]
    fn distinguishes_gate_failure_from_released_exit() {
        for exit_code in [GATE_EXIT_TIMEOUT, GATE_EXIT_FAILURE, GATE_EXIT_CANCELLED] {
            assert!(matches!(
                verify_released_exit(
                    ReferenceExit {
                        exit_code,
                        oom_killed: false,
                    },
                    false,
                ),
                Err(RuntimeBindingError::GateOutcomeUncertain(
                    observed
                )) if observed == exit_code
            ));
        }

        let normal = verify_released_exit(
            ReferenceExit {
                exit_code: 0,
                oom_killed: false,
            },
            false,
        )
        .unwrap();

        assert_eq!(normal.exit_code, 0);

        let cancelled = verify_released_exit(
            ReferenceExit {
                exit_code: GATE_EXIT_CANCELLED,
                oom_killed: false,
            },
            true,
        )
        .unwrap();

        assert_eq!(cancelled.exit_code, GATE_EXIT_CANCELLED,);
    }

    #[test]
    #[ignore = "requires trusted host PID and cgroup namespaces"]
    fn reads_pinned_live_process_membership() {
        let process = PinnedProcess::open(std::process::id()).unwrap();

        let first = process.membership().unwrap();
        let second = process.membership().unwrap();

        assert_eq!(first, second);

        let observer = super::super::cgroup_observer::CgroupObserver::open(first.clone()).unwrap();

        require_live_parent(observer.observe().unwrap()).unwrap();

        println!("KERNEL_MEMBERSHIP={}", first.as_str());

        println!("PASS genuine pinned procfs membership");

        println!("PASS stable process directory observation");

        println!("PASS corresponding live cgroup");

        println!("M05_PINNED_PROCESS_MEMBERSHIP_OK");
    }
}
