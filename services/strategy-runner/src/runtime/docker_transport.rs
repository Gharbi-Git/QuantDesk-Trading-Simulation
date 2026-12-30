//! M05 trusted Docker command transport.
//!
//! Exposes allowlisted daemon queries and controlled
//! creation of unstarted execution containers.
//! No researcher-controlled executable, command,
//! Docker endpoint or configuration is accepted.
//!
//! Docker management credentials and access remain
//! outside the researcher sandbox.
//!
//! Killing the local Docker client does not prove
//! cancellation of a daemon-side operation.

use super::docker_container::ContainerCreationReceipt;
use super::docker_container::DockerContainerPlan;
use super::docker_source::SourceVolumePlan;
#[cfg(target_os = "linux")]
pub(super) use owned_source_preparation::dispose_verified_prepared_volume;
#[cfg(target_os = "linux")]
use std::collections::BTreeMap;
use std::error::Error;
use std::fmt;
use std::path::PathBuf;
use std::process::{Command, Stdio};
use std::time::{Duration, Instant};

use super::sandbox_specification::ApprovedEnvironment;
use super::source_provisioning_input::MAX_SOURCE_INPUT_BYTES;
#[cfg(target_os = "linux")]
use crate::worker::lease_guard::{LeaseGuard, LeasePermit};
use crate::worker::lease_guard::{OwnershipDispatchGuard, OwnershipPermit};
use tokio::io::{AsyncRead, AsyncReadExt, AsyncWriteExt};
use tokio::process::{Child, ChildStdin};
use tokio::time::{timeout, timeout_at};

pub const MAX_DOCKER_STDOUT_BYTES: usize = 1024 * 1024;

pub const MAX_DOCKER_STDERR_BYTES: usize = 64 * 1024;

const CLIENT_CLEANUP_TIMEOUT: Duration = Duration::from_secs(1);

const LOCAL_DOCKER_HOST: &str = if cfg!(target_os = "windows") {
    "npipe:////./pipe/dockerDesktopLinuxEngine"
} else {
    "unix:///var/run/docker.sock"
};

const JSON_FORMAT: &str = "{{json .}}";

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DockerQuery {
    Version,
    Info,
}

impl DockerQuery {
    fn arguments(self) -> [&'static str; 3] {
        match self {
            Self::Version => ["version", "--format", JSON_FORMAT],

            Self::Info => ["info", "--format", JSON_FORMAT],
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum OutputStream {
    Stdout,
    Stderr,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TransportError {
    InvalidConfiguration,
    DeadlineExceeded,
    SpawnFailed,
    IoFailure,
    OutputLimitExceeded(OutputStream),
    ClientExit(Option<i32>),
    ClientCleanupUncertain,
}

impl fmt::Display for TransportError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::InvalidConfiguration => {
                formatter.write_str("Invalid trusted Docker transport configuration.")
            }

            Self::DeadlineExceeded => {
                formatter.write_str("Docker client operation exceeded its deadline.")
            }

            Self::SpawnFailed => formatter.write_str("Unable to launch the trusted Docker client."),

            Self::IoFailure => formatter.write_str("Docker client communication failed."),

            Self::OutputLimitExceeded(stream) => {
                write!(
                    formatter,
                    "Docker client {stream:?} exceeded its output limit."
                )
            }

            Self::ClientExit(code) => {
                write!(formatter, "Docker client exited unsuccessfully: {code:?}.")
            }

            Self::ClientCleanupUncertain => {
                formatter.write_str("Docker client termination could not be verified.")
            }
        }
    }
}

impl Error for TransportError {}

pub type TransportResult<T> = Result<T, TransportError>;

/// Bounded raw output from a successful Docker query.
///
/// Output is not automatically printed or interpreted
/// as trusted runtime evidence.
pub struct CapturedOutput {
    stdout: Vec<u8>,
    stderr: Vec<u8>,
}

impl CapturedOutput {
    pub fn stdout(&self) -> &[u8] {
        &self.stdout
    }

    pub fn stderr(&self) -> &[u8] {
        &self.stderr
    }
}

// Avoid exposing daemon metadata or diagnostic
// contents through accidental debug formatting.
impl fmt::Debug for CapturedOutput {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        formatter
            .debug_struct("CapturedOutput")
            .field("stdout_bytes", &self.stdout.len())
            .field("stderr_bytes", &self.stderr.len())
            .finish()
    }
}
#[cfg(target_os = "linux")]
fn remove_created_container_arguments(runtime_id: &str) -> [String; 3] {
    [
        "container".to_owned(),
        "rm".to_owned(),
        runtime_id.to_owned(),
    ]
}
#[cfg(target_os = "linux")]
fn valid_container_runtime_id(runtime_id: &str) -> bool {
    runtime_id.len() == 64
        && runtime_id
            .bytes()
            .all(|byte| byte.is_ascii_digit() || matches!(byte, b'a'..=b'f'))
}

/// Trusted local Docker CLI configuration.
///
/// Both paths must originate from worker
/// infrastructure, never from an execution job.
///
/// The executable, configuration directory and
/// their ancestors must be controlled by trusted
/// infrastructure throughout their use.
pub struct DockerTransport {
    executable: PathBuf,
    config_directory: PathBuf,
    ownership: Option<OwnershipPermit>,
    #[cfg(target_os = "linux")]
    computation: Option<LeasePermit>,
    #[cfg(all(test, target_os = "linux"))]
    pub(super) termination_fault: std::sync::atomic::AtomicU8,
    #[cfg(all(test, target_os = "linux"))]
    pub(super) output_fault: std::sync::atomic::AtomicU8,
}

impl fmt::Debug for DockerTransport {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("DockerTransport")
            .field("attempt_scoped", &self.ownership.is_some())
            .finish_non_exhaustive()
    }
}

enum DispatchAuthority<'a> {
    Unrestricted,
    Ownership(&'a OwnershipPermit),
    #[cfg(target_os = "linux")]
    Execution(&'a LeasePermit),
}

impl DispatchAuthority<'_> {
    fn authorize(&self, deadline: Instant) -> TransportResult<Option<OwnershipDispatchGuard<'_>>> {
        match self {
            Self::Unrestricted => Ok(None),
            Self::Ownership(permit) => permit
                .authorize_dispatch(deadline)
                .map(Some)
                .ok_or(TransportError::DeadlineExceeded),
            #[cfg(target_os = "linux")]
            Self::Execution(permit) => permit
                .authorize_dispatch(deadline)
                .map(Some)
                .ok_or(TransportError::DeadlineExceeded),
        }
    }
}

impl DockerTransport {
    pub fn new(executable: PathBuf, config_directory: PathBuf) -> TransportResult<Self> {
        let transport = Self {
            executable,
            config_directory,
            ownership: None,
            #[cfg(target_os = "linux")]
            computation: None,
            #[cfg(all(test, target_os = "linux"))]
            termination_fault: Default::default(),
            #[cfg(all(test, target_os = "linux"))]
            output_fault: Default::default(),
        };

        transport.validate_configuration()?;

        Ok(transport)
    }

    /// A separate transport per attempt: never attach authority to the shared
    /// host transport (concurrent attempts must not overwrite each other's grants).
    #[cfg(target_os = "linux")]
    pub(crate) fn for_attempt(&self, lease: &LeaseGuard) -> TransportResult<Self> {
        let ownership = lease.ownership_permit();
        if self.ownership.is_some() || ownership.deadline().is_none() {
            return Err(TransportError::DeadlineExceeded);
        }
        let mut scoped = Self::new(self.executable.clone(), self.config_directory.clone())?;
        scoped.ownership = Some(ownership);
        scoped.computation = Some(lease.permit());
        Ok(scoped)
    }

    fn authority(&self, computation: bool) -> DispatchAuthority<'_> {
        #[cfg(target_os = "linux")]
        if computation && let Some(permit) = &self.computation {
            return DispatchAuthority::Execution(permit);
        }
        #[cfg(not(target_os = "linux"))]
        let _ = computation;
        self.ownership.as_ref().map_or(
            DispatchAuthority::Unrestricted,
            DispatchAuthority::Ownership,
        )
    }

    #[cfg(target_os = "linux")]
    pub(super) fn with_native_authority<T>(
        &self,
        deadline: Instant,
        computation: bool,
        action: impl FnOnce() -> T,
    ) -> TransportResult<T> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }
        let authority = self.authority(computation);
        let authorization = authority.authorize(deadline)?;
        let result = action();
        drop(authorization);
        Ok(result)
    }

    async fn run_command(
        &self,
        command: Command,
        deadline: Instant,
        stdout_limit: usize,
        stderr_limit: usize,
    ) -> TransportResult<CapturedOutput> {
        self.run_scoped(command, None, deadline, stdout_limit, stderr_limit, false)
            .await
    }

    async fn run_execution_command(
        &self,
        command: Command,
        deadline: Instant,
        stdout_limit: usize,
        stderr_limit: usize,
    ) -> TransportResult<CapturedOutput> {
        self.run_scoped(command, None, deadline, stdout_limit, stderr_limit, true)
            .await
    }

    async fn run_scoped(
        &self,
        command: Command,
        input: Option<&[u8]>,
        deadline: Instant,
        stdout_limit: usize,
        stderr_limit: usize,
        computation: bool,
    ) -> TransportResult<CapturedOutput> {
        run_command_authorized(
            command,
            input,
            deadline,
            stdout_limit,
            stderr_limit,
            self.authority(computation),
        )
        .await
    }

    pub fn endpoint(&self) -> &'static str {
        LOCAL_DOCKER_HOST
    }

    /// Executes an allowlisted, read-only query.
    ///
    /// The caller must provide a monotonic deadline
    /// and execute this future inside a Tokio runtime
    /// with process I/O and timers enabled.
    ///
    /// No external operation is automatically retried.
    pub async fn query(
        &self,
        query: DockerQuery,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        let command = self.build_command(query);

        self.run_command(
            command,
            deadline,
            MAX_DOCKER_STDOUT_BYTES,
            MAX_DOCKER_STDERR_BYTES,
        )
        .await
    }

    /// Worker startup checks only; no mutation or ownership inference.
    #[cfg(target_os = "linux")]
    pub(crate) async fn verify_worker_dependency(
        &self,
        binding: &super::dependency_environment::DependencyBinding,
        deadline: Instant,
    ) -> Result<(), String> {
        let output = self
            .inspect_dependency_volume(binding, deadline)
            .await
            .map_err(|e| e.to_string())?;
        binding
            .verify_volume_document(output.stdout())
            .map_err(|e| e.to_string())
    }

    /// Dedicated host must not accept work with unknown attempt resources.
    /// Shared dependency volumes are intentionally not included in this check.
    #[cfg(target_os = "linux")]
    pub(crate) async fn verify_worker_idle_inventory(
        &self,
        deadline: Instant,
    ) -> Result<(), String> {
        for args in [
            vec![
                "container",
                "ls",
                "--all",
                "--quiet",
                "--no-trunc",
                "--filter",
                "label=io.quantdesk.execution",
            ],
            vec![
                "volume",
                "ls",
                "--quiet",
                "--filter",
                "label=io.quantdesk.execution",
            ],
            vec![
                "container",
                "ls",
                "--all",
                "--quiet",
                "--no-trunc",
                "--filter",
                "name=quantdesk-m05-dependency-helper-",
            ],
            vec![
                "container",
                "ls",
                "--all",
                "--quiet",
                "--no-trunc",
                "--filter",
                "name=quantdesk-m05-dependency-smoke-",
            ],
        ] {
            let args = args.into_iter().map(str::to_owned).collect::<Vec<_>>();
            let output = owned_source_preparation::call(self, &args, None, deadline)
                .await
                .map_err(|e| e.to_string())?;
            if !output.stdout().is_empty() {
                return Err("unreconciled host resources; admissions blocked".into());
            }
        }
        for entry in std::fs::read_dir("/sys/fs/cgroup/quantdesk/m05").map_err(|e| e.to_string())? {
            if entry
                .map_err(|e| e.to_string())?
                .file_type()
                .map_err(|e| e.to_string())?
                .is_dir()
            {
                return Err("unreconciled attempt cgroup; admissions blocked".into());
            }
        }
        Ok(())
    }

    fn validate_configuration(&self) -> TransportResult<()> {
        if !cfg!(any(target_os = "linux", target_os = "windows")) {
            return Err(TransportError::InvalidConfiguration);
        }

        if !self.executable.is_absolute()
            || !self.executable.is_file()
            || !self.config_directory.is_absolute()
        {
            return Err(TransportError::InvalidConfiguration);
        }

        // Windows batch files can introduce implicit
        // shell execution. Require an actual executable
        // path rather than a .bat or .cmd wrapper.
        #[cfg(target_os = "windows")]
        {
            let is_executable = self
                .executable
                .extension()
                .and_then(|extension| extension.to_str())
                .is_some_and(|extension| extension.eq_ignore_ascii_case("exe"));

            if !is_executable {
                return Err(TransportError::InvalidConfiguration);
            }
        }

        let metadata = std::fs::symlink_metadata(&self.config_directory)
            .map_err(|_| TransportError::InvalidConfiguration)?;

        if !metadata.is_dir() || metadata.file_type().is_symlink() {
            return Err(TransportError::InvalidConfiguration);
        }

        // Do not inherit ~/.docker/config.json,
        // saved credentials, selected contexts or
        // arbitrary configuration files.
        let mut contents = std::fs::read_dir(&self.config_directory)
            .map_err(|_| TransportError::InvalidConfiguration)?;

        if contents.next().is_some() {
            return Err(TransportError::InvalidConfiguration);
        }

        Ok(())
    }

    /// Inspects only an immutable image selected by
    /// trusted environment configuration.
    pub async fn inspect_image(
        &self,
        approved: &ApprovedEnvironment,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        self.run_command(
            self.build_image_inspect_command(approved.image_id()),
            deadline,
            MAX_DOCKER_STDOUT_BYTES,
            MAX_DOCKER_STDERR_BYTES,
        )
        .await
    }

    fn build_command(&self, query: DockerQuery) -> Command {
        let mut command = self.base_command();

        command.args(query.arguments());

        command
    }

    fn build_image_inspect_command(&self, image_id: &str) -> Command {
        let mut command = self.base_command();

        command.args(["image", "inspect", "--format", JSON_FORMAT, image_id]);

        command
    }

    fn base_command(&self) -> Command {
        let mut command = Command::new(&self.executable);

        command
            .env_clear()
            .current_dir(&self.config_directory)
            .arg("--host")
            .arg(LOCAL_DOCKER_HOST)
            .arg("--config")
            .arg(&self.config_directory);

        configure_platform_environment(&mut command);

        command
    }

    /// Inspects only a volume derived from a trusted
    /// sandbox specification.
    pub async fn inspect_source_volume(
        &self,
        plan: &SourceVolumePlan,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        self.run_command(
            self.build_source_volume_inspect_command(plan.name()),
            deadline,
            MAX_DOCKER_STDOUT_BYTES,
            MAX_DOCKER_STDERR_BYTES,
        )
        .await
    }

    pub(super) async fn inspect_dependency_volume(
        &self,
        binding: &super::dependency_environment::DependencyBinding,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }
        self.validate_configuration()?;
        self.run_command(
            self.build_source_volume_inspect_command(binding.volume()),
            deadline,
            MAX_DOCKER_STDOUT_BYTES,
            MAX_DOCKER_STDERR_BYTES,
        )
        .await
    }

    fn build_source_volume_inspect_command(&self, volume_name: &str) -> Command {
        let mut command = self.base_command();

        command.args(["volume", "inspect", "--format", JSON_FORMAT, volume_name]);

        command
    }

    /// Creates an unstarted container using only
    /// the immutable trusted container plan.
    ///
    /// This method is restricted to sibling runtime
    /// modules. Creation authorization and lifecycle
    /// intent belong to the caller.
    ///
    /// A transport failure does not establish
    /// rollback of the daemon-side operation.
    pub(super) async fn create_container(
        &self,
        plan: &DockerContainerPlan,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        if !plan.permits_creation() {
            return Err(TransportError::InvalidConfiguration);
        }
        self.validate_configuration()?;

        let mut command = self.base_command();

        command.args(plan.arguments());

        self.run_execution_command(command, deadline, 4096, MAX_DOCKER_STDERR_BYTES)
            .await
    }
    /// Independently inspects the exact container
    /// identified by a successful creation receipt.
    pub(super) async fn inspect_created_container(
        &self,
        receipt: &ContainerCreationReceipt,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        let mut command = self.base_command();

        command.args([
            "container",
            "inspect",
            "--format",
            JSON_FORMAT,
            receipt.identity().runtime_id(),
        ]);

        self.run_command(
            command,
            deadline,
            MAX_DOCKER_STDOUT_BYTES,
            MAX_DOCKER_STDERR_BYTES,
        )
        .await
    }
    // -------------------------------------------------------------
    // Independent container removal observation
    // -------------------------------------------------------------

    /// Lists the exact retained container ID.
    ///
    /// --all includes stopped containers.
    /// --no-trunc requires the complete immutable ID.
    /// --quiet produces one ID per matching container.
    ///
    /// An empty successful response means the exact
    /// container ID is absent from this Docker engine.
    ///
    /// No Docker mutation is performed.
    #[cfg(target_os = "linux")]
    pub(super) async fn list_created_container_by_id(
        &self,
        receipt: &ContainerCreationReceipt,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        let runtime_id = receipt.identity().runtime_id();

        if receipt.plan().launch_mode()
            != super::docker_container::ContainerLaunchMode::GatedReference
            || !valid_container_runtime_id(runtime_id)
        {
            return Err(TransportError::InvalidConfiguration);
        }

        self.run_command(
            self.build_created_container_presence_command(runtime_id),
            deadline,
            4096,
            MAX_DOCKER_STDERR_BYTES,
        )
        .await
    }

    /// Searches for containers carrying every immutable
    /// label belonging to the original attempt.
    ///
    /// A different container ID matching those labels
    /// is a replacement or identity conflict.
    #[cfg(target_os = "linux")]
    pub(super) async fn list_attempt_containers(
        &self,
        receipt: &ContainerCreationReceipt,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        if receipt.plan().launch_mode()
            != super::docker_container::ContainerLaunchMode::GatedReference
            || !valid_container_runtime_id(receipt.identity().runtime_id())
            || receipt.plan().labels().is_empty()
        {
            return Err(TransportError::InvalidConfiguration);
        }

        self.run_command(
            self.build_attempt_container_list_command(receipt.plan().labels()),
            deadline,
            4096,
            MAX_DOCKER_STDERR_BYTES,
        )
        .await
    }

    /// Searches for containers matching the deterministic
    /// name assigned to this attempt.
    ///
    /// Docker's name filter can match partial names.
    /// The returned IDs are therefore independently
    /// checked against the original immutable ID.
    #[cfg(target_os = "linux")]
    pub(super) async fn list_named_containers(
        &self,
        receipt: &ContainerCreationReceipt,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        if receipt.plan().launch_mode()
            != super::docker_container::ContainerLaunchMode::GatedReference
            || !valid_container_runtime_id(receipt.identity().runtime_id())
            || receipt.plan().name().is_empty()
        {
            return Err(TransportError::InvalidConfiguration);
        }

        self.run_command(
            self.build_named_container_list_command(receipt.plan().name()),
            deadline,
            4096,
            MAX_DOCKER_STDERR_BYTES,
        )
        .await
    }

    #[cfg(target_os = "linux")]
    fn build_created_container_presence_command(&self, runtime_id: &str) -> Command {
        let mut command = self.base_command();

        command.args([
            "container",
            "ls",
            "--all",
            "--no-trunc",
            "--quiet",
            "--filter",
        ]);

        command.arg(format!("id={runtime_id}"));

        command
    }

    #[cfg(target_os = "linux")]
    fn build_attempt_container_list_command(&self, labels: &BTreeMap<String, String>) -> Command {
        let mut command = self.base_command();

        command.args(["container", "ls", "--all", "--no-trunc", "--quiet"]);

        for (key, value) in labels {
            command.arg("--filter").arg(format!("label={key}={value}"));
        }

        command
    }

    #[cfg(target_os = "linux")]
    fn build_named_container_list_command(&self, name: &str) -> Command {
        let mut command = self.base_command();

        command.args([
            "container",
            "ls",
            "--all",
            "--no-trunc",
            "--quiet",
            "--filter",
        ]);

        command.arg(format!("name={name}"));

        command
    }
    /// Starts one previously verified container.
    ///
    /// This operation is deliberately detached.
    /// It must never be retried automatically.
    pub(super) async fn start_created_container(
        &self,
        receipt: &ContainerCreationReceipt,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        let mut command = self.base_command();

        command.args(["container", "start", receipt.identity().runtime_id()]);

        self.run_execution_command(command, deadline, 4096, MAX_DOCKER_STDERR_BYTES)
            .await
    }
    /// Requests termination of exactly one allocated sandbox.
    ///
    /// Docker sends SIGTERM and escalates to SIGKILL after
    /// the fixed grace period.
    ///
    /// A successful response is not proof of quiescence.
    /// A failed client operation does not prove that the
    /// daemon abandoned the termination request.
    pub(super) async fn stop_created_container(
        &self,
        receipt: &ContainerCreationReceipt,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        let mut command = self.base_command();

        command.args([
            "container",
            "stop",
            "--signal=SIGTERM",
            "--timeout=2",
            receipt.identity().runtime_id(),
        ]);

        self.run_command(command, deadline, 4096, MAX_DOCKER_STDERR_BYTES)
            .await
    }

    /// Removes exactly the container bound to its retained creation receipt.
    ///
    /// Preconditions:
    /// - The caller has independently established whole-sandbox quiescence.
    /// - The creation receipt is the original trusted receipt.
    ///
    /// Docker refuses to remove a running container because this operation
    /// deliberately does not use --force.
    ///
    /// The source volume is preserved because --volumes is never supplied.
    ///
    /// A successful Docker response is not independent proof of absence.
    /// The caller must verify removal separately.
    ///
    /// No automatic retries are performed.
    #[cfg(target_os = "linux")]
    pub(super) async fn remove_created_container(
        &self,
        receipt: &ContainerCreationReceipt,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;

        if receipt.plan().launch_mode()
            != super::docker_container::ContainerLaunchMode::GatedReference
        {
            return Err(TransportError::InvalidConfiguration);
        }

        let mut command = self.base_command();

        command.args(remove_created_container_arguments(
            receipt.identity().runtime_id(),
        ));

        self.run_command(command, deadline, 4096, MAX_DOCKER_STDERR_BYTES)
            .await
    }

    #[cfg(target_os = "linux")]
    pub(super) async fn release_created_container(
        &self,
        receipt: &ContainerCreationReceipt,
        cancellation: &std::sync::atomic::AtomicBool,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        self.signal_gate(receipt, cancellation, deadline, false)
            .await
    }

    #[cfg(target_os = "linux")]
    pub(super) async fn release_script_bootstrap(
        &self,
        receipt: &ContainerCreationReceipt,
        cancellation: &std::sync::atomic::AtomicBool,
        deadline: Instant,
    ) -> TransportResult<CapturedOutput> {
        self.signal_gate(receipt, cancellation, deadline, true)
            .await
    }

    #[cfg(target_os = "linux")]
    async fn signal_gate(
        &self,
        receipt: &ContainerCreationReceipt,
        cancellation: &std::sync::atomic::AtomicBool,
        deadline: Instant,
        bootstrap: bool,
    ) -> TransportResult<CapturedOutput> {
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }

        self.validate_configuration()?;
        if receipt.plan().launch_mode()
            != super::docker_container::ContainerLaunchMode::GatedReference
        {
            return Err(TransportError::InvalidConfiguration);
        }

        let mut command = self.base_command();

        command.args([
            "container",
            "kill",
            if bootstrap {
                "--signal=SIGUSR2"
            } else {
                "--signal=SIGUSR1"
            },
            receipt.identity().runtime_id(),
        ]);

        // Last local cancellation check before dispatch. An already dispatched
        // Docker RPC remains uncertain and must be reconciled.
        if cancellation.load(std::sync::atomic::Ordering::Acquire) {
            return Err(TransportError::InvalidConfiguration);
        }
        self.run_execution_command(command, deadline, 4096, MAX_DOCKER_STDERR_BYTES)
            .await
    }
}

fn configure_platform_environment(_command: &mut Command) {
    // Windows system configuration is trusted
    // infrastructure configuration. Do not inherit
    // Docker variables, proxies, credentials or PATH.
    #[cfg(target_os = "windows")]
    if let Some(system_root) = std::env::var_os("SystemRoot") {
        _command.env("SystemRoot", system_root);
    }
}

/// Executes an existing trusted Docker operation
/// without supplying standard input.
///
/// Preserves the original transport interface.
#[cfg(test)]
async fn run_command(
    command: Command,
    deadline: Instant,
    stdout_limit: usize,
    stderr_limit: usize,
) -> TransportResult<CapturedOutput> {
    run_command_with_input(command, None, deadline, stdout_limit, stderr_limit).await
}

/// Executes a trusted Docker operation with optional
/// bounded binary input.
///
/// The caller must construct an allowlisted command
/// from trusted infrastructure configuration.
///
/// Standard input, standard output, standard error
/// and local process completion are handled
/// concurrently under one absolute deadline.
///
/// This function does not establish daemon-side
/// cancellation, helper termination or rollback.
#[cfg(test)]
async fn run_command_with_input(
    command: Command,
    input: Option<&[u8]>,
    deadline: Instant,
    stdout_limit: usize,
    stderr_limit: usize,
) -> TransportResult<CapturedOutput> {
    run_command_authorized(
        command,
        input,
        deadline,
        stdout_limit,
        stderr_limit,
        DispatchAuthority::Unrestricted,
    )
    .await
}

async fn run_command_authorized(
    command: Command,
    input: Option<&[u8]>,
    deadline: Instant,
    stdout_limit: usize,
    stderr_limit: usize,
    authority: DispatchAuthority<'_>,
) -> TransportResult<CapturedOutput> {
    if Instant::now() >= deadline {
        return Err(TransportError::DeadlineExceeded);
    }

    // Reject invalid input before launching
    // the trusted Docker client.
    if input.is_some_and(|bytes| bytes.is_empty() || bytes.len() > (if bytes.starts_with(b"QDSRC002") { super::source_provisioning_input::MAX_PROVISIONING_INPUT_BYTES } else { MAX_SOURCE_INPUT_BYTES })) {
        return Err(TransportError::InvalidConfiguration);
    }

    let mut command = tokio::process::Command::from(command);

    let stdin_configuration = if input.is_some() {
        Stdio::piped()
    } else {
        Stdio::null()
    };

    command
        .stdin(stdin_configuration)
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .kill_on_drop(true);

    // No await while holding the mutex. The local spawn linearizes against
    // stop/revocation. A dispatched daemon RPC may still be uncertain.
    let (mut child, deadline) = {
        let authorization = authority.authorize(deadline)?;
        let deadline = authorization
            .as_ref()
            .map_or(deadline, |grant| grant.deadline());
        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded);
        }
        let child = command.spawn().map_err(|_| TransportError::SpawnFailed)?;
        drop(authorization);
        (child, deadline)
    };

    // Take ownership of all configured pipes
    // before waiting for the process.
    //
    // In particular, Child::wait must not close
    // stdin while the input transfer is active.
    let stdin = child.stdin.take();

    let (Some(stdout), Some(stderr)) = (child.stdout.take(), child.stderr.take()) else {
        return Err(cleanup_failure(&mut child, TransportError::IoFailure).await);
    };

    if stdin.is_some() != input.is_some() {
        return Err(cleanup_failure(&mut child, TransportError::IoFailure).await);
    }

    let operation = timeout_at(tokio::time::Instant::from_std(deadline), async {
        // All four operations progress
        // concurrently.
        //
        // Writing all input before draining
        // output could deadlock when a pipe
        // reaches its operating-system limit.
        tokio::try_join!(
            async { child.wait().await.map_err(|_| TransportError::IoFailure) },
            capture_stream(stdout, stdout_limit, OutputStream::Stdout,),
            capture_stream(stderr, stderr_limit, OutputStream::Stderr,),
            write_client_input(stdin, input,),
        )
    })
    .await;

    match operation {
        Ok(Ok((status, stdout, stderr, ()))) => {
            // Successful evidence requires
            // completion of the entire operation
            // before the original deadline.
            if Instant::now() >= deadline {
                return Err(TransportError::DeadlineExceeded);
            }

            if !status.success() {
                return Err(TransportError::ClientExit(status.code()));
            }

            Ok(CapturedOutput { stdout, stderr })
        }

        Ok(Err(error)) => Err(cleanup_failure(&mut child, error).await),

        Err(_) => Err(cleanup_failure(&mut child, TransportError::DeadlineExceeded).await),
    }
}

/// Transfers the exact binary input and explicitly
/// closes the child's standard-input stream.
///
/// Closing stdin is required because the source
/// provisioning protocol validates mandatory EOF.
///
/// No source bytes are formatted as text or logged.
async fn write_client_input(
    stdin: Option<ChildStdin>,
    input: Option<&[u8]>,
) -> TransportResult<()> {
    match (stdin, input) {
        (Some(mut stdin), Some(bytes)) => {
            stdin
                .write_all(bytes)
                .await
                .map_err(|_| TransportError::IoFailure)?;

            stdin
                .shutdown()
                .await
                .map_err(|_| TransportError::IoFailure)?;

            // Explicitly release the pipe handle.
            drop(stdin);

            Ok(())
        }

        (None, None) => Ok(()),

        _ => Err(TransportError::IoFailure),
    }
}

async fn capture_stream<R>(
    mut reader: R,
    limit: usize,
    stream: OutputStream,
) -> TransportResult<Vec<u8>>
where
    R: AsyncRead + Unpin,
{
    let mut captured = Vec::new();
    let mut buffer = [0u8; 4096];

    loop {
        let count = reader
            .read(&mut buffer)
            .await
            .map_err(|_| TransportError::IoFailure)?;

        if count == 0 {
            return Ok(captured);
        }

        if count > limit.saturating_sub(captured.len()) {
            return Err(TransportError::OutputLimitExceeded(stream));
        }

        captured.extend_from_slice(&buffer[..count]);
    }
}

async fn cleanup_failure(child: &mut Child, original_error: TransportError) -> TransportError {
    // Only concerns the local Docker CLI process.
    //
    // This does NOT prove that a Docker daemon
    // request was cancelled or rolled back.
    if matches!(child.try_wait(), Ok(Some(_))) {
        return original_error;
    }

    // Attempt immediate local client termination.
    // A separate short cleanup budget allows reaping
    // even if the original operation deadline expired.
    let _ = child.start_kill();

    let reaped = matches!(
        timeout(CLIENT_CLEANUP_TIMEOUT, child.wait(),).await,
        Ok(Ok(_))
    );

    if reaped {
        original_error
    } else {
        // kill_on_drop remains a best-effort
        // fallback, not verified termination.
        TransportError::ClientCleanupUncertain
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    const FIXTURE_MODE: &str = "QD_DOCKER_TRANSPORT_TEST_MODE";

    fn budget() -> Instant {
        Instant::now() + Duration::from_secs(30)
    }

    fn fixture_command(mode: &str) -> Command {
        let executable = std::env::current_exe().unwrap();

        let mut command = Command::new(executable);

        command.env_clear().env(FIXTURE_MODE, mode).args([
            "--exact",
            "runtime::docker_transport::tests::subprocess_fixture",
            "--nocapture",
        ]);

        configure_platform_environment(&mut command);

        command
    }

    // This function becomes a real subprocess fixture
    // when invoked through fixture_command.
    //
    // During ordinary cargo test, it returns without
    // producing any external side effects.
    #[test]
    fn subprocess_fixture() {
        let Ok(mode) = std::env::var(FIXTURE_MODE) else {
            return;
        };

        match mode.as_str() {
            "success" => {
                println!("QD_STDOUT_MARKER");
                eprintln!("QD_STDERR_MARKER");
            }

            "nonzero" => {
                std::process::exit(7);
            }

            "stdout-overflow" => {
                let mut stream = std::io::stdout().lock();

                stream.write_all(&vec![b'x'; 64 * 1024]).unwrap();

                stream.flush().unwrap();
            }

            "stderr-overflow" => {
                let mut stream = std::io::stderr().lock();

                stream.write_all(&vec![b'x'; 64 * 1024]).unwrap();

                stream.flush().unwrap();
            }

            "sleep" => {
                std::thread::sleep(Duration::from_secs(30));
            }

            "binary-input" | "full-duplex-input" => {
                use std::io::Read;

                if mode == "full-duplex-input" {
                    // Produce more output than a typical
                    // operating-system pipe can retain before
                    // reading any input.
                    //
                    // A sequential parent implementation
                    // could deadlock here.
                    let output = vec![b'o'; 128 * 1024];

                    let errors = vec![b'e'; 128 * 1024];

                    {
                        let mut stream = std::io::stdout().lock();

                        stream.write_all(&output).unwrap();

                        stream.flush().unwrap();
                    }

                    {
                        let mut stream = std::io::stderr().lock();

                        stream.write_all(&errors).unwrap();

                        stream.flush().unwrap();
                    }
                }

                let mut input = Vec::new();

                std::io::stdin().lock().read_to_end(&mut input).unwrap();

                assert_eq!(input.len(), 1024 * 1024,);

                assert!(
                    input
                        .iter()
                        .enumerate()
                        .all(|(index, byte)| { *byte == (index % 256) as u8 }),
                );

                println!("QD_BINARY_INPUT_AND_EOF_VERIFIED");
            }

            "input-nonzero" => {
                use std::io::Read;

                let mut input = Vec::new();

                std::io::stdin().lock().read_to_end(&mut input).unwrap();

                assert_eq!(input, b"test-input",);

                std::process::exit(7);
            }

            _ => {
                panic!("Unknown subprocess fixture.");
            }
        }
    }

    fn test_transport() -> DockerTransport {
        DockerTransport {
            executable: std::env::current_exe().unwrap(),

            config_directory: std::env::temp_dir(),
            ownership: None,
            #[cfg(target_os = "linux")]
            computation: None,
            #[cfg(all(test, target_os = "linux"))]
            termination_fault: Default::default(),
            #[cfg(all(test, target_os = "linux"))]
            output_fault: Default::default(),
        }
    }

    #[test]
    fn version_query_uses_fixed_arguments() {
        let transport = test_transport();

        let command = transport.build_command(DockerQuery::Version);

        let arguments: Vec<_> = command
            .get_args()
            .map(|argument| argument.to_str().unwrap())
            .collect();

        assert_eq!(
            arguments,
            [
                "--host",
                LOCAL_DOCKER_HOST,
                "--config",
                transport.config_directory.to_str().unwrap(),
                "version",
                "--format",
                "{{json .}}",
            ]
        );

        assert_eq!(command.get_program(), transport.executable.as_os_str());
    }

    #[test]
    fn info_query_uses_fixed_arguments() {
        assert_eq!(
            DockerQuery::Info.arguments(),
            ["info", "--format", "{{json .}}",]
        );
    }

    #[test]
    fn rejects_relative_executable_path() {
        let error =
            DockerTransport::new(PathBuf::from("docker"), std::env::temp_dir()).unwrap_err();

        assert_eq!(error, TransportError::InvalidConfiguration);
    }

    #[test]
    fn rejects_relative_configuration_path() {
        let error = DockerTransport::new(
            std::env::current_exe().unwrap(),
            PathBuf::from("relative-config"),
        )
        .unwrap_err();

        assert_eq!(error, TransportError::InvalidConfiguration);
    }

    #[test]
    fn rejects_nonempty_configuration_directory() {
        let executable = std::env::current_exe().unwrap();

        // The directory contains the current
        // test executable and is therefore nonempty.
        let directory = executable.parent().unwrap().to_path_buf();

        let error = DockerTransport::new(executable, directory).unwrap_err();

        assert_eq!(error, TransportError::InvalidConfiguration);
    }

    #[tokio::test]
    async fn accepts_exact_output_limit() {
        let bytes = capture_stream(&b"abcd"[..], 4, OutputStream::Stdout)
            .await
            .unwrap();

        assert_eq!(bytes, b"abcd");
    }

    #[tokio::test]
    async fn rejects_output_above_exact_limit() {
        let error = capture_stream(&b"abcde"[..], 4, OutputStream::Stdout)
            .await
            .unwrap_err();

        assert_eq!(
            error,
            TransportError::OutputLimitExceeded(OutputStream::Stdout)
        );
    }

    #[tokio::test]
    async fn captures_both_subprocess_streams() {
        let output = run_command(fixture_command("success"), budget(), 16 * 1024, 16 * 1024)
            .await
            .unwrap();

        let stdout = std::str::from_utf8(output.stdout()).unwrap();

        let stderr = std::str::from_utf8(output.stderr()).unwrap();

        assert!(stdout.contains("QD_STDOUT_MARKER"));

        assert!(stderr.contains("QD_STDERR_MARKER"));
    }

    #[cfg(target_os = "linux")]
    #[tokio::test]
    async fn split_dispatch_blocks_computation_but_keeps_cleanup_until_revoked() {
        let now = Instant::now();
        let guard = LeaseGuard::new_split(
            Some(now + Duration::from_secs(20)),
            now + Duration::from_secs(30),
        )
        .unwrap();
        let mut transport = test_transport();
        transport.ownership = Some(guard.ownership_permit());
        transport.computation = Some(guard.permit());
        transport
            .run_execution_command(fixture_command("success"), budget(), 16384, 16384)
            .await
            .unwrap();
        guard.stop();
        let error = transport
            .run_execution_command(fixture_command("success"), budget(), 16384, 16384)
            .await
            .unwrap_err();
        assert_eq!(error, TransportError::DeadlineExceeded);
        let output = transport
            .run_command(fixture_command("success"), budget(), 16384, 16384)
            .await
            .unwrap();
        assert!(String::from_utf8_lossy(output.stdout()).contains("QD_STDOUT_MARKER"));
        guard.lose_ownership();
        let error = transport
            .run_command(fixture_command("success"), budget(), 16384, 16384)
            .await
            .unwrap_err();
        assert_eq!(error, TransportError::DeadlineExceeded);
    }

    #[cfg(target_os = "linux")]
    #[tokio::test]
    async fn split_dispatch_keeps_attempt_authorities_independent() {
        let now = Instant::now();
        let left = LeaseGuard::new_split(
            Some(now + Duration::from_secs(20)),
            now + Duration::from_secs(30),
        )
        .unwrap();
        let right = LeaseGuard::new_split(
            Some(now + Duration::from_secs(20)),
            now + Duration::from_secs(30),
        )
        .unwrap();
        let mut a = test_transport();
        a.ownership = Some(left.ownership_permit());
        a.computation = Some(left.permit());
        let mut b = test_transport();
        b.ownership = Some(right.ownership_permit());
        b.computation = Some(right.permit());
        left.lose_ownership();
        assert_eq!(
            a.run_command(fixture_command("success"), budget(), 16384, 16384)
                .await
                .unwrap_err(),
            TransportError::DeadlineExceeded
        );
        b.run_execution_command(fixture_command("success"), budget(), 16384, 16384)
            .await
            .unwrap();
        b.run_command(fixture_command("success"), budget(), 16384, 16384)
            .await
            .unwrap();
    }

    #[tokio::test]
    async fn rejects_nonzero_client_exit() {
        let error = run_command(fixture_command("nonzero"), budget(), 16 * 1024, 16 * 1024)
            .await
            .unwrap_err();

        assert_eq!(error, TransportError::ClientExit(Some(7)));
    }

    #[tokio::test]
    async fn terminates_client_on_stdout_overflow() {
        let error = run_command(
            fixture_command("stdout-overflow"),
            budget(),
            4096,
            16 * 1024,
        )
        .await
        .unwrap_err();

        assert_eq!(
            error,
            TransportError::OutputLimitExceeded(OutputStream::Stdout)
        );
    }

    #[tokio::test]
    async fn terminates_client_on_stderr_overflow() {
        let error = run_command(
            fixture_command("stderr-overflow"),
            budget(),
            16 * 1024,
            4096,
        )
        .await
        .unwrap_err();

        assert_eq!(
            error,
            TransportError::OutputLimitExceeded(OutputStream::Stderr)
        );
    }

    #[tokio::test]
    async fn terminates_client_after_deadline() {
        let started = Instant::now();

        let error = run_command(
            fixture_command("sleep"),
            started + Duration::from_millis(500),
            16 * 1024,
            16 * 1024,
        )
        .await
        .unwrap_err();

        assert_eq!(error, TransportError::DeadlineExceeded);

        // Allow scheduling variation on development
        // machines, but do not wait for the fixture's
        // natural 30-second process exit.
        assert!(started.elapsed() < Duration::from_secs(10));
    }

    #[tokio::test]
    async fn expired_deadline_prevents_spawn() {
        let error = run_command(
            fixture_command("success"),
            Instant::now(),
            16 * 1024,
            16 * 1024,
        )
        .await
        .unwrap_err();

        assert_eq!(error, TransportError::DeadlineExceeded);
    }
    #[test]
    fn image_inspection_uses_fixed_arguments() {
        let transport = test_transport();

        let image_id = format!("sha256:{}", "a".repeat(64),);

        let command = transport.build_image_inspect_command(&image_id);

        let arguments: Vec<_> = command
            .get_args()
            .map(|argument| argument.to_str().unwrap())
            .collect();

        assert_eq!(
            arguments,
            [
                "--host",
                LOCAL_DOCKER_HOST,
                "--config",
                transport.config_directory.to_str().unwrap(),
                "image",
                "inspect",
                "--format",
                "{{json .}}",
                image_id.as_str(),
            ]
        );
    }

    #[test]
    fn source_volume_inspection_uses_fixed_arguments() {
        let transport = test_transport();

        let name = format!("quantdesk-m05-source-{}", "a".repeat(64),);

        let command = transport.build_source_volume_inspect_command(&name);

        let arguments: Vec<_> = command
            .get_args()
            .map(|argument| argument.to_str().unwrap())
            .collect();

        assert_eq!(
            arguments,
            [
                "--host",
                LOCAL_DOCKER_HOST,
                "--config",
                transport.config_directory.to_str().unwrap(),
                "volume",
                "inspect",
                "--format",
                "{{json .}}",
                name.as_str(),
            ]
        );
    }
    #[cfg(target_os = "linux")]
    #[test]
    fn removal_arguments_target_exact_container_without_force_or_volume_deletion() {
        let runtime_id = "0123456789abcdef".repeat(4);

        let arguments = remove_created_container_arguments(&runtime_id);

        assert_eq!(
            arguments,
            ["container".to_owned(), "rm".to_owned(), runtime_id,]
        );

        assert!(!arguments.iter().any(|argument| {
            matches!(argument.as_str(), "--force" | "-f" | "--volumes" | "-v")
        }));
    }
    #[cfg(target_os = "linux")]
    #[test]
    fn exact_presence_query_uses_full_runtime_id() {
        let transport = test_transport();

        let runtime_id = "0123456789abcdef".repeat(4);

        let command = transport.build_created_container_presence_command(&runtime_id);

        let arguments: Vec<_> = command
            .get_args()
            .map(|argument| argument.to_str().unwrap())
            .collect();

        let filter = format!("id={runtime_id}");

        assert_eq!(
            arguments,
            [
                "--host",
                LOCAL_DOCKER_HOST,
                "--config",
                transport.config_directory.to_str().unwrap(),
                "container",
                "ls",
                "--all",
                "--no-trunc",
                "--quiet",
                "--filter",
                filter.as_str(),
            ]
        );
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn attempt_listing_uses_all_immutable_labels() {
        let transport = test_transport();

        let labels = BTreeMap::from([
            ("io.quantdesk.attempt".to_owned(), "attempt-1".to_owned()),
            (
                "io.quantdesk.execution".to_owned(),
                "execution-1".to_owned(),
            ),
        ]);

        let command = transport.build_attempt_container_list_command(&labels);

        let arguments: Vec<_> = command
            .get_args()
            .map(|argument| argument.to_str().unwrap())
            .collect();

        assert_eq!(
            arguments,
            [
                "--host",
                LOCAL_DOCKER_HOST,
                "--config",
                transport.config_directory.to_str().unwrap(),
                "container",
                "ls",
                "--all",
                "--no-trunc",
                "--quiet",
                "--filter",
                "label=io.quantdesk.attempt=attempt-1",
                "--filter",
                "label=io.quantdesk.execution=execution-1",
            ]
        );
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn named_container_listing_uses_deterministic_name() {
        let transport = test_transport();

        let name = "quantdesk-m05-attempt-123456";

        let command = transport.build_named_container_list_command(name);

        let arguments: Vec<_> = command
            .get_args()
            .map(|argument| argument.to_str().unwrap())
            .collect();

        assert_eq!(
            arguments,
            [
                "--host",
                LOCAL_DOCKER_HOST,
                "--config",
                transport.config_directory.to_str().unwrap(),
                "container",
                "ls",
                "--all",
                "--no-trunc",
                "--quiet",
                "--filter",
                "name=quantdesk-m05-attempt-123456",
            ]
        );
    }

    fn binary_input_fixture() -> Vec<u8> {
        (0..1024 * 1024).map(|index| (index % 256) as u8).collect()
    }

    #[tokio::test]
    async fn transfers_exact_binary_input_and_eof() {
        let input = binary_input_fixture();

        let output = run_command_with_input(
            fixture_command("binary-input"),
            Some(&input),
            budget(),
            16 * 1024,
            16 * 1024,
        )
        .await
        .unwrap();

        let stdout = std::str::from_utf8(output.stdout()).unwrap();

        assert!(stdout.contains("QD_BINARY_INPUT_AND_EOF_VERIFIED"),);
    }

    #[tokio::test]
    async fn transfers_input_while_draining_both_outputs() {
        let input = binary_input_fixture();

        let output = run_command_with_input(
            fixture_command("full-duplex-input"),
            Some(&input),
            budget(),
            256 * 1024,
            256 * 1024,
        )
        .await
        .unwrap();

        assert!(output.stdout().len() >= 128 * 1024,);

        assert!(output.stderr().len() >= 128 * 1024,);

        let stdout = std::str::from_utf8(output.stdout()).unwrap();

        assert!(stdout.contains("QD_BINARY_INPUT_AND_EOF_VERIFIED"),);
    }

    #[tokio::test]
    async fn rejects_empty_and_oversized_input_before_spawn() {
        let oversized = vec![0_u8; MAX_SOURCE_INPUT_BYTES + 1];

        for input in [&[][..], oversized.as_slice()] {
            // Deliberately choose an executable that
            // must not be launched. Input validation
            // has to occur before process creation.
            let command = Command::new("quantdesk-invalid-test-executable");

            let error = run_command_with_input(command, Some(input), budget(), 4096, 4096)
                .await
                .unwrap_err();

            assert_eq!(error, TransportError::InvalidConfiguration,);
        }
    }

    #[tokio::test]
    async fn terminates_client_when_binary_input_is_blocked() {
        let input = binary_input_fixture();

        let started = Instant::now();

        // This fixture never reads stdin.
        // The input pipe eventually becomes full.
        let error = run_command_with_input(
            fixture_command("sleep"),
            Some(&input),
            started + Duration::from_millis(500),
            16 * 1024,
            16 * 1024,
        )
        .await
        .unwrap_err();

        assert_eq!(error, TransportError::DeadlineExceeded,);

        assert!(started.elapsed() < Duration::from_secs(10),);
    }

    #[tokio::test]
    async fn preserves_output_limit_during_binary_transfer() {
        let input = binary_input_fixture();

        let error = run_command_with_input(
            fixture_command("full-duplex-input"),
            Some(&input),
            budget(),
            4096,
            256 * 1024,
        )
        .await
        .unwrap_err();

        assert_eq!(
            error,
            TransportError::OutputLimitExceeded(OutputStream::Stdout,),
        );
    }

    #[tokio::test]
    async fn rejects_nonzero_exit_after_complete_input_transfer() {
        let error = run_command_with_input(
            fixture_command("input-nonzero"),
            Some(b"test-input"),
            budget(),
            4096,
            4096,
        )
        .await
        .unwrap_err();

        assert_eq!(error, TransportError::ClientExit(Some(7),),);
    }
}
#[cfg(target_os = "linux")]
mod owned_source_preparation;
#[cfg(all(test, target_os = "linux"))]
mod source_input_acceptance;
#[cfg(all(test, target_os = "linux"))]
mod termination_acceptance;

#[cfg(target_os = "linux")]
pub use owned_source_preparation::{
    OwnedSourcePreparation, SourcePreparationError, SourcePreparationPhase,
};

#[cfg(target_os = "linux")]
pub mod recovery;
