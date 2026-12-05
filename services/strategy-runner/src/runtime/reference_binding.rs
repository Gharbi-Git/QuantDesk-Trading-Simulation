//! M05 — Independent native reference process binding.
//!
//! Correlates independently verified Docker process
//! observations with genuine Linux process membership.
//!
//! Requires the worker to operate in the same trusted
//! host PID and cgroup namespaces as the Docker daemon.
//!
//! Observed membership is not a complete historical
//! placement guarantee or proof of closed admission.
//!
//! Fast exits without verified membership fail closed.

use std::error::Error;
use std::fmt;
use std::fs::File;
use std::io::Read;
use std::sync::atomic::AtomicBool;
use std::time::{Duration, Instant};

use rustix::fs::{Mode, OFlags, fstatfs, open, openat};

use super::attempt_cgroup::{MAX_MEMBERSHIP_BYTES, parse_unified_membership};

use super::cgroup_events::CgroupEvents;

use super::cgroup_observer::{AttemptParent, CgroupPath, ParentError};

use super::docker_container::ContainerCreationReceipt;

use super::docker_image::VerifiedImage;

use super::docker_inspection::{
    InspectionError, InspectionExpectation, ProcessObservation, VerificationRequest,
    verify_container_observation, verify_unstarted_configuration,
};

use super::docker_start::{ReferenceExit, StartError, start_reference_cancellable};

use super::docker_transport::DockerTransport;

use super::sandbox_lifecycle::{SandboxIdentity, SandboxLifecycle};

const PROC_ROOT: &str = "/proc";

const PROC_SUPER_MAGIC: u64 = 0x0000_9fa0;

const POLL_INTERVAL: Duration = Duration::from_millis(50);

// ---------------------------------------------------------------------
// Runtime binding errors
// ---------------------------------------------------------------------

#[derive(Debug)]
pub enum RuntimeBindingError {
    InvalidBinding,
    InvalidProcessIdentity,
    ProcessOpenFailed,
    ProcessReadFailed,
    WrongFilesystem,
    InvalidMembership,
    MembershipMismatch,
    ParentNotPopulated,
    ParentFrozen,
    LaunchChanged,
    MissingRunningObservation,
    TransportFailed,
    DeadlineExceeded,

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

pub type RuntimeBindingResult<T> = Result<T, RuntimeBindingError>;

// ---------------------------------------------------------------------
// Verified membership evidence
// ---------------------------------------------------------------------

/// Evidence produced only after independent Docker
/// inspection and native process membership checks.
///
/// Not independently sufficient for quiescence.
#[derive(Debug)]
pub struct RuntimeBinding {
    identity: SandboxIdentity,

    parent: CgroupPath,

    process_path: CgroupPath,

    pid: u32,

    started_at: String,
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

    /// Confirms that evidence belongs to the same
    /// immutable creation receipt and parent plan.
    pub fn matches(&self, creation: &ContainerCreationReceipt) -> bool {
        let plan = creation.plan().cgroup_plan();

        self.identity == *creation.identity()
            && &self.parent == plan.kernel_parent()
            && plan
                .verify_membership_path(creation.identity().runtime_id(), &self.process_path)
                .is_ok()
    }
}

// ---------------------------------------------------------------------
// Pinned Linux process directory
// ---------------------------------------------------------------------

/// Holds the original procfs process directory.
///
/// Opening the directory does not prevent PID reuse,
/// but operations on the original descriptor must
/// never silently observe a replacement process.
struct PinnedProcess {
    directory: File,
}

impl PinnedProcess {
    fn open(pid: u32) -> RuntimeBindingResult<Self> {
        validate_pid(pid)?;

        let root = open(
            PROC_ROOT,
            OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
            Mode::empty(),
        )
        .map_err(|_| RuntimeBindingError::ProcessOpenFailed)?;

        let root = File::from(root);

        ensure_procfs(&root)?;

        let directory = openat(
            &root,
            pid.to_string().as_str(),
            OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
            Mode::empty(),
        )
        .map_err(|_| RuntimeBindingError::ProcessOpenFailed)?;

        let directory = File::from(directory);

        ensure_procfs(&directory)?;

        Ok(Self { directory })
    }

    /// Reads fresh membership through the original
    /// pinned process directory.
    fn membership(&self) -> RuntimeBindingResult<CgroupPath> {
        let descriptor = openat(
            &self.directory,
            "cgroup",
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
            return Err(RuntimeBindingError::InvalidMembership);
        }

        let mut bytes = Vec::with_capacity(256);

        file.take((MAX_MEMBERSHIP_BYTES + 1) as u64)
            .read_to_end(&mut bytes)
            .map_err(|_| RuntimeBindingError::ProcessReadFailed)?;

        parse_unified_membership(&bytes).map_err(|_| RuntimeBindingError::InvalidMembership)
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
// Evidence classification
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

// ---------------------------------------------------------------------
// Independent Docker observation
// ---------------------------------------------------------------------

async fn inspect_process(
    transport: &DockerTransport,
    creation: &ContainerCreationReceipt,
    image: &VerifiedImage,
    deadline: Instant,
) -> RuntimeBindingResult<ProcessObservation> {
    check_deadline(deadline)?;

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
// Verify actual running process membership
// ---------------------------------------------------------------------

async fn observe_running_binding(
    transport: &DockerTransport,
    creation: &ContainerCreationReceipt,
    image: &VerifiedImage,
    parent: &AttemptParent,
    deadline: Instant,
) -> RuntimeBindingResult<RuntimeBinding> {
    let plan = creation.plan().cgroup_plan();

    if parent.path() != plan.kernel_parent() {
        return Err(RuntimeBindingError::InvalidBinding);
    }

    loop {
        check_deadline(deadline)?;

        let observation = inspect_process(transport, creation, image, deadline).await?;

        match observation {
            ProcessObservation::NeverStarted => {
                let remaining = deadline.saturating_duration_since(Instant::now());

                tokio::time::sleep(POLL_INTERVAL.min(remaining)).await;
            }

            ProcessObservation::Exited { .. } => {
                // A terminal Docker state without
                // observed native membership is
                // not sufficient evidence.
                return Err(RuntimeBindingError::MissingRunningObservation);
            }

            ProcessObservation::Running { pid, started_at } => {
                // Pin the actual Linux process
                // identified by Docker.
                let process = PinnedProcess::open(pid)?;

                let first_membership = process.membership()?;

                plan.verify_membership_path(creation.identity().runtime_id(), &first_membership)
                    .map_err(|_| RuntimeBindingError::MembershipMismatch)?;

                // Independently observe the original
                // allocated parent hierarchy.
                require_live_parent(parent.observe()?)?;

                // Inspect Docker again and confirm
                // that the same launch remains active.
                let second_observation =
                    inspect_process(transport, creation, image, deadline).await?;

                require_same_launch(&second_observation, pid, &started_at)?;

                // Read membership again through the
                // original process descriptor.
                let second_membership = process.membership()?;

                if first_membership != second_membership {
                    return Err(RuntimeBindingError::MembershipMismatch);
                }

                plan.verify_membership_path(creation.identity().runtime_id(), &second_membership)
                    .map_err(|_| RuntimeBindingError::MembershipMismatch)?;

                require_live_parent(parent.observe()?)?;

                check_deadline(deadline)?;

                return Ok(RuntimeBinding {
                    identity: creation.identity().clone(),

                    parent: parent.path().clone(),

                    process_path: second_membership,

                    pid,

                    started_at,
                });
            }
        }
    }
}

// ---------------------------------------------------------------------
// Owned reference execution with native binding
// ---------------------------------------------------------------------

/// Executes the existing reference-only startup path
/// while independently observing host membership.
///
/// If the observer fails, the execution future is
/// still awaited. We do not drop an in-flight Docker
/// start or termination operation merely because
/// membership could not be verified.
///
/// This function never authorizes quiescence or
/// resource removal.
pub(super) async fn execute_bound_reference(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: VerificationRequest<'_>,
    parent: &AttemptParent,
    cancellation: &AtomicBool,
    deadline: Instant,
) -> RuntimeBindingResult<(ReferenceExit, RuntimeBinding)> {
    check_deadline(deadline)?;

    let creation = request.creation;

    if parent.path() != creation.plan().cgroup_plan().kernel_parent() {
        return Err(RuntimeBindingError::InvalidBinding);
    }

    // Establish trusted image expectations for
    // the independent runtime observer.
    let image = verify_unstarted_configuration(transport, lifecycle, &request, deadline).await?;

    check_deadline(deadline)?;

    let observation = observe_running_binding(transport, creation, &image, parent, deadline);

    let execution =
        start_reference_cancellable(transport, lifecycle, request, cancellation, deadline);

    tokio::pin!(observation);
    tokio::pin!(execution);

    tokio::select! {
        biased;

        binding_result = &mut observation => {
            // Preserve lifecycle processing even
            // when independent observation fails.
            let exit = execution.await?;

            let binding = binding_result?;

            if !binding.matches(creation) {
                return Err(
                    RuntimeBindingError::InvalidBinding
                );
            }

            Ok((exit, binding))
        }

        execution_result = &mut execution => {
            // Execution may finish before membership
            // has been independently established.
            execution_result?;

            Err(
                RuntimeBindingError::MissingRunningObservation
            )
        }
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
    #[ignore = "requires trusted host PID and cgroup namespaces"]
    fn reads_pinned_live_process_membership() {
        let process = PinnedProcess::open(std::process::id()).unwrap();

        let first = process.membership().unwrap();

        let second = process.membership().unwrap();

        assert_eq!(first, second,);

        let observer = super::super::cgroup_observer::CgroupObserver::open(first.clone()).unwrap();

        require_live_parent(observer.observe().unwrap()).unwrap();

        println!("KERNEL_MEMBERSHIP={}", first.as_str(),);

        println!("PASS genuine pinned procfs membership");

        println!("PASS stable process directory observation");

        println!("PASS corresponding live cgroup");

        println!("M05_PINNED_PROCESS_MEMBERSHIP_OK");
    }
}
