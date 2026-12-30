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

use crate::worker::contracts::NativeProcessObservation;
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
use super::execution_output::OutputEvidence;
use super::native_output::CaptureSession;

use super::reference_gate::{
    GATE_EXIT_CANCELLED, GATE_EXIT_FAILURE, GATE_EXIT_TIMEOUT, GateError, MAX_COMMAND_LINE_BYTES,
    MAX_STATUS_BYTES, bootstrap_signal_handlers_ready, gate_signal_handlers_ready,
};

use super::native_execution_watchdog::{
    NativeExecutionWatchdog, NativeWatchdogError, NativeWatchdogReport,
};
use super::owned_termination::{
    TerminationContext, TerminationDeadlines, TerminationError, TerminationReport,
    terminate_owned_execution,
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
    LaunchJournalUnavailable,
    LifecycleTransitionFailed,
    CancelledBeforeLaunch,
    CancelledBeforeRelease,
    UnexpectedGateOom,
    GateExitedBeforeRelease(i32),
    GateOutcomeUncertain(i32),
    StillRunningAfterStop,
    DeadlineExceeded,
    Termination(Box<TerminationError>),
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

impl From<TerminationError> for RuntimeBindingError {
    fn from(error: TerminationError) -> Self {
        Self::Termination(Box::new(error))
    }
}

pub type RuntimeBindingResult<T> = Result<T, RuntimeBindingError>;

// ---------------------------------------------------------------------
// Verified runtime binding
// ---------------------------------------------------------------------

/// Membership established while the trusted launcher
/// was waiting for authorization.
///
/// Retained by the owner before release, including on
/// subsequent observation or termination failures.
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
    watchdog_failure: Option<NativeWatchdogError>,
    termination_report: Option<TerminationReport>,
    capture: Option<CaptureSession>,
    output: Option<OutputEvidence>,
    release_requested: bool,
    release_acknowledged: bool,
    verified_exit: Option<ReferenceExit>,
    script_observed: Option<NativeProcessObservation>,
    exit_observed: Option<NativeProcessObservation>,
}

impl RuntimeBinding {
    pub fn script_observation(&self) -> Option<&NativeProcessObservation> {
        self.script_observed.as_ref()
    }
    pub fn exit_observation(&self) -> Option<&NativeProcessObservation> {
        self.exit_observed.as_ref()
    }
    fn bootstrap_ready(&self, process: &PinnedProcess, gate: &ScriptGateCommand) -> bool {
        // The original proc directory stays pinned across exec. A different
        // process, a substituted argv, or an unhandled release signal cannot
        // authorize the next mutation. No researcher code runs at this stage.
        if process.membership().ok().as_ref() != Some(&self.process_path) {
            return false;
        }
        let Ok(argv) = process.read_file("cmdline", MAX_COMMAND_LINE_BYTES) else {
            return false;
        };
        if !gate.matches_bootstrap_command_line(&argv) {
            return false;
        }
        let Ok(status) = process.read_file("status", MAX_STATUS_BYTES) else {
            return false;
        };
        if !matches!(bootstrap_signal_handlers_ready(&status), Ok(true)) {
            return false;
        }
        // Establish readiness for the replacement, not the previous gate.
        process.membership().ok().as_ref() == Some(&self.process_path)
            && process
                .read_file("cmdline", MAX_COMMAND_LINE_BYTES)
                .is_ok_and(|argv| gate.matches_bootstrap_command_line(&argv))
    }
    fn record_verified_exit(&mut self, exit: ReferenceExit) {
        self.verified_exit = Some(exit);
        if self.script_observed.is_some() && self.release_acknowledged {
            self.exit_observed = NativeProcessObservation::now(
                "VERIFIED_INITIAL_EXIT",
                self.identity.runtime_id(),
                self.pid,
            );
        }
    }
    pub fn output(&self) -> Option<&OutputEvidence> {
        self.output.as_ref()
    }
    pub fn release_requested(&self) -> bool {
        self.release_requested
    }
    pub fn release_acknowledged(&self) -> bool {
        self.release_acknowledged
    }
    pub fn verified_exit(&self) -> Option<&ReferenceExit> {
        self.verified_exit.as_ref()
    }

    pub(super) async fn finalize_output(&mut self, deadline: Instant, verified: bool) {
        if let Some(capture) = self.capture.take() {
            self.output = Some(
                capture
                    .finish(deadline, verified && self.release_acknowledged)
                    .await,
            );
        }
    }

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
    /// Returns historical watchdog evidence retained after observation.
    pub fn watchdog_report(&self) -> Option<&NativeWatchdogReport> {
        self.watchdog_report.as_ref()
    }

    /// Historical failure to finalize watchdog evidence.
    pub fn watchdog_failure(&self) -> Option<&NativeWatchdogError> {
        self.watchdog_failure.as_ref()
    }

    /// Historical coordinated termination evidence, not removal authority.
    pub fn termination_report(&self) -> Option<&TerminationReport> {
        self.termination_report.as_ref()
    }
}

// ---------------------------------------------------------------------
// Pinned Linux process directory
// ---------------------------------------------------------------------

pub(super) struct PinnedProcess {
    directory: File,
}

impl PinnedProcess {
    pub(super) fn open(pid: u32) -> RuntimeBindingResult<Self> {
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

    pub(super) fn membership(&self) -> RuntimeBindingResult<CgroupPath> {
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
        ProcessObservation::Running {
            pid, started_at, ..
        } if *pid == expected_pid && started_at == expected_started_at => Ok(()),

        _ => Err(RuntimeBindingError::LaunchChanged),
    }
}

// The gate must remain healthy until release. An OOM observation can
// identify the original running process but must never authorize release.
fn require_healthy_gate_launch(
    observation: &ProcessObservation,
    expected_pid: u32,
    expected_started_at: &str,
) -> RuntimeBindingResult<()> {
    require_same_launch(observation, expected_pid, expected_started_at)?;

    if matches!(
        observation,
        ProcessObservation::Running {
            oom_killed: true,
            ..
        }
    ) {
        return Err(RuntimeBindingError::UnexpectedGateOom);
    }

    Ok(())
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
/// Read-only execution observation, without removal authority.
#[derive(Debug)]
enum ReleasedOutcome {
    Terminal(ProcessObservation),
    Stop(StopReason),
}

/// Check the watchdog first, then the supervisor's deadline and cancellation.
fn pending_stop(
    watchdog: &NativeExecutionWatchdog,
    cancellation: &AtomicBool,
    deadline: Instant,
    capture: Option<&CaptureSession>,
) -> Option<StopReason> {
    match watchdog.stop_reason() {
        Ok(Some(reason)) => return Some(reason),
        Ok(None) => {}
        Err(_) => return Some(StopReason::InfrastructureFailure),
    }

    if Instant::now() >= deadline {
        return Some(StopReason::DeadlineExceeded);
    }

    if cancellation_requested(cancellation) {
        watchdog.note_cancellation();

        return Some(StopReason::UserCancelled);
    }

    capture.and_then(|capture| latch_capture_stop(watchdog, capture))
}

fn latch_capture_stop(
    watchdog: &NativeExecutionWatchdog,
    capture: &CaptureSession,
) -> Option<StopReason> {
    let reason = capture.stop_reason()?;
    match watchdog.note_output_stop(reason) {
        Ok((accepted, newly_latched)) => {
            if newly_latched && reason == StopReason::ResourceLimit {
                capture.record_output_stop();
            }
            accepted
        }
        Err(_) => Some(StopReason::InfrastructureFailure),
    }
}

/// Wait for a stop decision without issuing Docker mutations.
async fn wait_for_stop_request(
    watchdog: &NativeExecutionWatchdog,
    cancellation: &AtomicBool,
    deadline: Instant,
    capture: Option<&CaptureSession>,
) -> StopReason {
    loop {
        if let Some(reason) = pending_stop(watchdog, cancellation, deadline, capture) {
            return reason;
        }

        let remaining = deadline.saturating_duration_since(Instant::now());
        tokio::time::sleep(POLL_INTERVAL.min(remaining)).await;
    }
}

/// Preserve the accepted watchdog decision. Independently verified Docker
/// OOM evidence is also sufficient to classify a resource-limit stop.
fn select_stop_reason(
    outcome: &ReleasedOutcome,
    watchdog_reason: Option<StopReason>,
) -> Option<StopReason> {
    if let Some(reason) = watchdog_reason {
        return Some(reason);
    }

    match outcome {
        ReleasedOutcome::Stop(reason) => Some(*reason),
        ReleasedOutcome::Terminal(ProcessObservation::Exited {
            oom_killed: true, ..
        }) => Some(StopReason::ResourceLimit),
        ReleasedOutcome::Terminal(_) => None,
    }
}

/// Observes a released execution and returns terminal evidence or a stop
/// decision. Only read-only Docker inspection is raced against cancellation.
#[allow(clippy::too_many_arguments)] // Each argument is an existing verified native authority; no implicit globals.
async fn observe_released_execution(
    transport: &DockerTransport,
    creation: &ContainerCreationReceipt,
    image: &VerifiedImage,
    binding: &mut RuntimeBinding,
    watchdog: &NativeExecutionWatchdog,
    cancellation: &AtomicBool,
    deadline: Instant,
) -> RuntimeBindingResult<ReleasedOutcome> {
    let mut sampling_failed = false;

    loop {
        let observation = tokio::select! {
            biased;

            result = inspect_process(transport, creation, image, deadline) => {
                match result {
                    Ok(observation) => observation,

                    Err(RuntimeBindingError::DeadlineExceeded) => {
                        return Ok(ReleasedOutcome::Stop(StopReason::DeadlineExceeded));
                    }

                    Err(
                        RuntimeBindingError::TransportFailed
                        | RuntimeBindingError::EngineVerificationFailed,
                    ) => {
                        let reason = pending_stop(watchdog, cancellation, deadline, binding.capture.as_ref())
                            .unwrap_or(StopReason::InfrastructureFailure);
                        return Ok(ReleasedOutcome::Stop(reason));
                    }

                    // Contradictory identity or configuration evidence is not
                    // silently converted into a verified termination.
                    Err(error) => return Err(error),
                }
            }

            reason = wait_for_stop_request(watchdog, cancellation, deadline, binding.capture.as_ref()) => {
                return Ok(ReleasedOutcome::Stop(reason));
            }
        };

        match observation {
            ProcessObservation::NeverStarted => {
                return Err(RuntimeBindingError::LaunchChanged);
            }

            ProcessObservation::Exited { ref started_at, .. } => {
                require_terminal_launch(started_at, Some(binding.started_at()))?;

                // Cgroup disappearance alone does not establish an observation
                // failure: the original process may have exited naturally.
                return Ok(ReleasedOutcome::Terminal(observation));
            }

            ProcessObservation::Running { oom_killed, .. } => {
                require_same_launch(&observation, binding.pid(), binding.started_at())?;

                if let Some(reason) =
                    pending_stop(watchdog, cancellation, deadline, binding.capture.as_ref())
                {
                    return Ok(ReleasedOutcome::Stop(reason));
                }

                if oom_killed {
                    // Docker may observe OOM before updating its running state.
                    // Retain a native sample if the original cgroup still exists,
                    // but do not let its disappearance erase the verified OOM
                    // observation. The owned coordinator must independently
                    // establish exit and whole-subtree quiescence.
                    let _ = watchdog.sample_running();
                    return Ok(ReleasedOutcome::Stop(StopReason::ResourceLimit));
                }

                if sampling_failed {
                    // A second inspection confirms that the original process
                    // remains active after a native sampling failure.
                    if watchdog.record_sampling_failure().is_err() {
                        return Ok(ReleasedOutcome::Stop(StopReason::InfrastructureFailure));
                    }

                    let reason =
                        pending_stop(watchdog, cancellation, deadline, binding.capture.as_ref())
                            .unwrap_or(StopReason::InfrastructureFailure);

                    return Ok(ReleasedOutcome::Stop(reason));
                }

                match watchdog.sample_running() {
                    Ok(None) => {}
                    Ok(Some(_)) => {
                        sampling_failed = true;
                        continue;
                    }
                    Err(_) => {
                        return Ok(ReleasedOutcome::Stop(StopReason::InfrastructureFailure));
                    }
                }

                if let Some(reason) =
                    pending_stop(watchdog, cancellation, deadline, binding.capture.as_ref())
                {
                    return Ok(ReleasedOutcome::Stop(reason));
                }
            }
        }

        tokio::select! {
            reason = wait_for_stop_request(watchdog, cancellation, deadline, binding.capture.as_ref()) => {
                return Ok(ReleasedOutcome::Stop(reason));
            }

            _ = tokio::time::sleep(POLL_INTERVAL) => {}
        }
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
pub(super) struct GateControl<'a> {
    pub cancellation: &'a AtomicBool,
    pub lease: Option<&'a crate::worker::lease_guard::LeasePermit>,
}

pub(super) async fn execute_bound_reference(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: VerificationRequest<'_>,
    parent: &mut AttemptParent,
    control: GateControl<'_>,
    deadlines: TerminationDeadlines,
    binding_slot: &mut Option<RuntimeBinding>,
) -> RuntimeBindingResult<ReferenceExit> {
    let deadline = deadlines.execution();
    let cancellation = control.cancellation;

    if binding_slot.is_some() {
        return Err(RuntimeBindingError::InvalidLifecycle);
    }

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
        ProcessObservation::Running {
            pid,
            started_at,
            oom_killed,
        } => {
            lifecycle
                .observe_started(creation.identity())
                .map_err(|_| RuntimeBindingError::LifecycleTransitionFailed)?;

            if oom_killed {
                return Err(RuntimeBindingError::UnexpectedGateOom);
            }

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
            deadlines.termination(),
        )
        .await?;

        return Err(RuntimeBindingError::CancelledBeforeRelease);
    }

    // Retain the original process descriptor
    // throughout all readiness checks and release.
    let process = PinnedProcess::open(pid)?;

    let binding = loop {
        check_deadline(deadline)?;

        let observation = inspect_process(transport, creation, &image, deadline).await?;

        if matches!(observation, ProcessObservation::Exited { .. }) {
            let exit = record_exit(lifecycle, creation, observation, Some(&started_at))?;

            return Err(RuntimeBindingError::GateExitedBeforeRelease(exit.exit_code));
        }

        require_healthy_gate_launch(&observation, pid, &started_at)?;

        if cancellation_requested(cancellation) {
            stop_and_record(
                transport,
                lifecycle,
                creation,
                &image,
                &started_at,
                deadlines.termination(),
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

        require_healthy_gate_launch(&second_observation, pid, &started_at)?;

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
                    deadlines.termination(),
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
                    watchdog_failure: None,
                    termination_report: None,
                    capture: None,
                    output: None,
                    release_requested: false,
                    release_acknowledged: false,
                    verified_exit: None,
                    script_observed: None,
                    exit_observed: None,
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
            deadlines.termination(),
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
            deadlines.termination(),
        )
        .await?;

        return Err(RuntimeBindingError::CancelledBeforeRelease);
    }

    // Retain the binding before the first trusted interpreter transition.
    let binding = binding_slot.insert(binding);

    // Attach to the exact running, verified, silent gate before authorizing
    // researcher source. The log driver remains disabled. An unavailable
    // capture channel cannot authorize release.
    let capture = CaptureSession::start(
        transport,
        creation,
        binding.identity(),
        request.specification.limits().max_output_bytes as usize,
        deadline,
    )
    .await;
    let pre_release_stop: RuntimeBindingResult<Option<StopReason>> = async {
        match capture {
            Ok(capture) => {
                binding.capture = Some(capture);
                // Recheck the launch, native placement and gate readiness after
                // attaching; a successful HTTP upgrade is not launch authority.
                let observation = inspect_process(transport, creation, &image, deadline).await?;
                require_healthy_gate_launch(&observation, pid, &started_at)?;
                let (membership, ready) =
                    observe_gate_membership(&process, creation, parent, &expected_gate)?;
                if &membership != binding.process_path() || !ready {
                    return Err(RuntimeBindingError::InvalidBinding);
                }
                Ok(pending_stop(
                    &watchdog,
                    cancellation,
                    deadline,
                    binding.capture.as_ref(),
                ))
            }
            Err(issue) => {
                binding.output = Some(OutputEvidence::unavailable(issue));
                let reason =
                    pending_stop(&watchdog, cancellation, deadline, None).unwrap_or_else(|| {
                        watchdog
                            .note_output_stop(StopReason::InfrastructureFailure)
                            .ok()
                            .and_then(|(reason, _)| reason)
                            .unwrap_or(StopReason::InfrastructureFailure)
                    });
                Ok(Some(reason))
            }
        }
    }
    .await;

    let release_deadline = match control.lease {
        Some(lease) => lease.deadline().map(|d| d.min(deadline)),
        None => Some(deadline),
    };
    let outcome = match (
        pre_release_stop.map(|stop| {
            stop.or_else(|| {
                pending_stop(&watchdog, cancellation, deadline, binding.capture.as_ref())
            })
        }),
        release_deadline,
    ) {
        (Err(error), _) => Err(error),
        (Ok(Some(reason)), _) => {
            // The original gate was bound, so the owned termination coordinator
            // can stop it without releasing researcher source.
            Ok(ReleasedOutcome::Stop(reason))
        }
        (Ok(None), None) => Ok(ReleasedOutcome::Stop(StopReason::InfrastructureFailure)),
        (Ok(None), Some(release_deadline)) => {
            async {
                // Stage one replaces the initial gate with a trusted, silent
                // script-specific interpreter. It cannot execute researcher source
                // until the second release, even for an empty script.
                if let Some(reason) =
                    pending_stop(&watchdog, cancellation, deadline, binding.capture.as_ref())
                {
                    return Ok(ReleasedOutcome::Stop(reason));
                }
                if control
                    .lease
                    .is_some_and(|lease| lease.deadline().is_none())
                {
                    return Ok(ReleasedOutcome::Stop(StopReason::InfrastructureFailure));
                }
                let first = transport
                    .release_created_container(creation, cancellation, release_deadline)
                    .await
                    .map_err(|_| RuntimeBindingError::TransportFailed)?;
                verify_mutation_response(&first, creation)?;

                // There is no observation race: the replacement cannot proceed
                // until we have independently observed its exact argv and both
                // signal handlers. Do not retry an uncertain mutation.
                loop {
                    if let Some(reason) =
                        pending_stop(&watchdog, cancellation, deadline, binding.capture.as_ref())
                    {
                        return Ok(ReleasedOutcome::Stop(reason));
                    }
                    if Instant::now() >= release_deadline
                        || control
                            .lease
                            .is_some_and(|lease| lease.deadline().is_none())
                    {
                        return Ok(ReleasedOutcome::Stop(StopReason::InfrastructureFailure));
                    }
                    let observation =
                        inspect_process(transport, creation, &image, release_deadline).await?;
                    require_healthy_gate_launch(&observation, binding.pid(), binding.started_at())?;
                    if binding.bootstrap_ready(&process, &expected_gate) {
                        break;
                    }
                    wait_for_next_observation(release_deadline).await?;
                }

                // A durable launch intent is mandatory before the second mutation,
                // which alone authorizes execution of the selected source.
                if let Some(lease) = control.lease {
                    lease
                        .persist_launch_intent()
                        .await
                        .map_err(|_| RuntimeBindingError::LaunchJournalUnavailable)?;
                }
                if let Some(reason) =
                    pending_stop(&watchdog, cancellation, deadline, binding.capture.as_ref())
                {
                    return Ok(ReleasedOutcome::Stop(reason));
                }
                if Instant::now() >= release_deadline
                    || control
                        .lease
                        .is_some_and(|lease| lease.deadline().is_none())
                {
                    return Ok(ReleasedOutcome::Stop(StopReason::InfrastructureFailure));
                }
                require_live_parent(parent.observe()?)?;
                if !binding.bootstrap_ready(&process, &expected_gate) {
                    return Err(RuntimeBindingError::InvalidBinding);
                }
                // Record the observation before releasing source; publish it only
                // after the second mutation is acknowledged and journaled.
                let observed = NativeProcessObservation::now(
                    "PINNED_SCRIPT_ARGV",
                    binding.identity.runtime_id(),
                    binding.pid,
                )
                .ok_or(RuntimeBindingError::InvalidProcessIdentity)?;
                binding.release_requested = true;
                binding
                    .capture
                    .as_ref()
                    .expect("capture established before release")
                    .authorize_release();
                let second = transport
                    .release_script_bootstrap(creation, cancellation, release_deadline)
                    .await
                    .map_err(|_| RuntimeBindingError::TransportFailed)?;
                verify_mutation_response(&second, creation)?;
                binding.release_acknowledged = true;
                binding.script_observed = Some(observed.clone());
                if let Some(lease) = control.lease {
                    lease
                        .persist_launch_ack()
                        .await
                        .map_err(|_| RuntimeBindingError::LaunchJournalUnavailable)?;
                    if !lease.acknowledgement_valid(release_deadline) {
                        let reason = pending_stop(
                            &watchdog,
                            cancellation,
                            deadline,
                            binding.capture.as_ref(),
                        )
                        .unwrap_or(StopReason::InfrastructureFailure);
                        return Ok(ReleasedOutcome::Stop(reason));
                    }
                    lease.observe_start(observed);
                }

                #[cfg(test)]
                if super::owned_termination::TerminationFault::CrashAfterVerifiedRelease
                    .is_set(transport)
                {
                    println!("M05_E64_WORKER_EXIT_AFTER_VERIFIED_RELEASE");
                    std::process::exit(73);
                }

                observe_released_execution(
                    transport,
                    creation,
                    &image,
                    binding,
                    &watchdog,
                    cancellation,
                    deadline,
                )
                .await
            }
            .await
        }
    };

    // Capture the stop decision before awaiting watchdog finalization, so
    // a later deadline tick cannot replace an accepted decision.
    let decision = match &outcome {
        Ok(ReleasedOutcome::Stop(reason)) => Some(*reason),
        Ok(ReleasedOutcome::Terminal(_)) => {
            let existing = watchdog.stop_reason().unwrap_or(None);
            existing.or_else(|| {
                binding
                    .capture
                    .as_ref()
                    .and_then(|capture| latch_capture_stop(&watchdog, capture))
            })
        }
        Err(_) => None,
    };

    match watchdog.finish().await {
        Ok(report) => binding.watchdog_report = Some(report),
        Err(error) => binding.watchdog_failure = Some(error),
    }

    // Contradictory or uncertain release evidence remains a reconciliation
    // obligation. The owner retains the original binding and available report.
    let outcome = outcome?;

    let requested_reason = select_stop_reason(&outcome, decision).or_else(|| {
        binding
            .watchdog_failure
            .as_ref()
            .map(|_| StopReason::InfrastructureFailure)
    });

    if let Some(reason) = requested_reason {
        let report = terminate_owned_execution(
            TerminationContext {
                transport,
                lifecycle,
                creation,
                image: &image,
                binding,
                parent,
            },
            deadlines,
            reason,
        )
        .await?;

        let exit = report.exit.clone();
        binding.record_verified_exit(exit.clone());
        binding.termination_report = Some(report);

        // Verified exit evidence allows the existing owner to perform
        // independent cleanup. The lifecycle retains the stop classification.
        return Ok(exit);
    }

    match outcome {
        ReleasedOutcome::Terminal(observation) => {
            let exit = record_exit(lifecycle, creation, observation, Some(binding.started_at()))?;

            binding.record_verified_exit(exit.clone());
            if binding.script_observation().is_some() {
                Ok(exit)
            } else {
                verify_released_exit(exit, false)
            }
        }
        ReleasedOutcome::Stop(_) => Err(RuntimeBindingError::InvalidLifecycle),
    }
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
            oom_killed: false,
            started_at: started_at.to_owned(),
        };

        assert!(require_same_launch(&observation, 1234, started_at,).is_ok());
    }

    #[test]
    fn running_oom_identifies_launch_but_cannot_authorize_gate_release() {
        let started_at = "2026-12-05T12:00:00Z";
        let observation = ProcessObservation::Running {
            pid: 1234,
            started_at: started_at.to_owned(),
            oom_killed: true,
        };

        assert!(require_same_launch(&observation, 1234, started_at).is_ok());
        assert!(matches!(
            require_healthy_gate_launch(&observation, 1234, started_at),
            Err(RuntimeBindingError::UnexpectedGateOom)
        ));
        assert!(matches!(
            require_same_launch(&observation, 4321, started_at),
            Err(RuntimeBindingError::LaunchChanged)
        ));
    }

    #[test]
    fn rejects_pid_timestamp_and_state_substitution() {
        let started_at = "2026-12-05T12:00:00Z";

        for observation in [
            ProcessObservation::Running {
                pid: 4321,
                oom_killed: false,
                started_at: started_at.to_owned(),
            },
            ProcessObservation::Running {
                pid: 1234,
                oom_killed: false,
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

    #[test]
    fn natural_exit_without_stop_remains_unclassified() {
        let outcome = ReleasedOutcome::Terminal(ProcessObservation::Exited {
            exit_code: 0,
            oom_killed: false,
            started_at: "original-launch".to_owned(),
        });

        assert_eq!(select_stop_reason(&outcome, None), None);
    }

    #[test]
    fn ordinary_nonzero_exit_is_not_a_resource_violation() {
        let outcome = ReleasedOutcome::Terminal(ProcessObservation::Exited {
            exit_code: 1,
            oom_killed: false,
            started_at: "original-launch".to_owned(),
        });

        assert_eq!(select_stop_reason(&outcome, None), None);
    }

    #[test]
    fn independently_observed_oom_establishes_resource_stop() {
        let outcome = ReleasedOutcome::Terminal(ProcessObservation::Exited {
            exit_code: 137,
            oom_killed: true,
            started_at: "original-launch".to_owned(),
        });

        assert_eq!(
            select_stop_reason(&outcome, None),
            Some(StopReason::ResourceLimit),
        );
    }

    #[test]
    fn preserves_first_latched_watchdog_stop() {
        let outcome = ReleasedOutcome::Stop(StopReason::DeadlineExceeded);

        assert_eq!(
            select_stop_reason(&outcome, Some(StopReason::UserCancelled)),
            Some(StopReason::UserCancelled),
        );
    }

    #[test]
    fn preserves_explicit_stop_without_watchdog_report() {
        for reason in [
            StopReason::UserCancelled,
            StopReason::DeadlineExceeded,
            StopReason::ResourceLimit,
            StopReason::InfrastructureFailure,
        ] {
            let outcome = ReleasedOutcome::Stop(reason);

            assert_eq!(select_stop_reason(&outcome, None), Some(reason));
        }
    }
}
