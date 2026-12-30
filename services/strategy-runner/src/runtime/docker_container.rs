//! M05 controlled Docker container creation.
//!
//! Supports direct script plans and trusted gated
//! reference execution plans.
//!
//! Container creation does not authorize startup,
//! gate release, quiescence or resource removal.

use super::dependency_environment::DependencyBinding;
use std::collections::BTreeMap;
use std::error::Error;
use std::fmt;
use std::time::Instant;

use sha2::{Digest, Sha256};

use super::attempt_cgroup::{AttemptCgroupPlan, CgroupDriver};
use super::docker_engine::verify_engine;
use super::docker_image::{ImageError, verify_image};
use super::docker_source::{
    PreparedSourceBinding, SourceBindingError, SourceVolumePlan, TrustedStagingReceipt,
    verify_prepared_source,
};
use super::docker_transport::{DockerTransport, TransportError};
use super::sandbox_lifecycle::{LifecycleError, SandboxIdentity, SandboxLifecycle, SandboxPhase};
use super::sandbox_specification::{ApprovedEnvironment, SandboxSpecification};
use super::script_gate::ScriptGateCommand;

const NAME_DOMAIN: &[u8] = b"QuantDesk/M05/container/v1\0";

pub const CONTAINER_PURPOSE: &str = "m05-execution-sandbox";

pub const OUTPUT_TMPFS: &str =
    "/outputs:rw,nosuid,nodev,noexec,size=64m,nr_inodes=256,uid=65532,gid=65532,mode=0700";

pub const SCRATCH_TMPFS: &str =
    "/scratch:rw,nosuid,nodev,noexec,size=128m,nr_inodes=512,uid=65532,gid=65532,mode=0700";

// Keep the shared-memory byte ceiling but also bound its inode count.
// Mask POSIX message-queue filesystem creation with a read-only mount.
// The private IPC namespace remains mandatory. These are filesystem limits,
// not a claim that every kernel IPC object is a regular file.
pub const SHM_TMPFS: &str =
    "/dev/shm:rw,nosuid,nodev,noexec,size=1m,nr_inodes=128,uid=65532,gid=65532,mode=0700";
pub const MQUEUE_TMPFS: &str =
    "/dev/mqueue:ro,nosuid,nodev,noexec,size=4k,nr_inodes=1,uid=0,gid=0,mode=0555";
const NATIVE_OUTPUT_TMPFS: &str = "/outputs:rw,nosuid,nodev,noexec,size=16m,nr_inodes=64,uid=65532,gid=65532,mode=0700";
const NATIVE_SCRATCH_TMPFS: &str = "/scratch:rw,nosuid,nodev,noexec,size=128m,nr_inodes=256,uid=65532,gid=65532,mode=0700";
const NATIVE_TMPFS: &[&str] = &[NATIVE_OUTPUT_TMPFS, NATIVE_SCRATCH_TMPFS, SHM_TMPFS, MQUEUE_TMPFS];
const BOUNDED_TMPFS: &[&str] = &[OUTPUT_TMPFS, SCRATCH_TMPFS, SHM_TMPFS, MQUEUE_TMPFS];
#[cfg(target_os = "linux")]
const LEGACY_TMPFS: &[&str] = &[OUTPUT_TMPFS, SCRATCH_TMPFS];

pub const SHM_SIZE_BYTES: u64 = 1_048_576;

// ---------------------------------------------------------------------
// Execution configuration
// ---------------------------------------------------------------------

/// Trusted infrastructure launch selection.
///
/// This is not a researcher-selectable execution mode.
/// SCRIPT remains the external execution contract.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ContainerLaunchMode {
    DirectScript,
    GatedReference,
}

impl ContainerLaunchMode {
    fn validate(self, specification: &SandboxSpecification) -> CreationResult<()> {
        match self {
            Self::DirectScript if specification.dependencies().is_none() => Ok(()),
            Self::DirectScript => Err(CreationError::InvalidBinding),

            Self::GatedReference => {
                // The historical GatedReference mode now
                // supports any validated SCRIPT entry point.
                //
                // The immutable sandbox specification and
                // prepared source binding remain authoritative.
                //
                // Command construction alone does not
                // authorize researcher execution.
                ScriptGateCommand::from_specification(specification)
                    .map_err(|_| CreationError::InvalidBinding)?;

                Ok(())
            }
        }
    }
}

// ---------------------------------------------------------------------
// Creation errors
// ---------------------------------------------------------------------

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CreationError {
    Image(ImageError),
    Source(SourceBindingError),
    Transport(TransportError),
    Lifecycle(LifecycleError),

    InvalidBinding,
    InvalidLifecycle,
    InvalidResponse,
    DeadlineExceeded,
}

impl fmt::Display for CreationError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Image(error) => write!(formatter, "Runtime image verification failed: {error}"),

            Self::Source(error) => {
                write!(formatter, "Prepared source verification failed: {error}")
            }

            Self::Transport(error) => {
                write!(formatter, "Container creation transport failed: {error}")
            }

            Self::Lifecycle(error) => write!(formatter, "Sandbox lifecycle failed: {error}"),

            Self::InvalidBinding => formatter
                .write_str("Container source, environment, launch or cgroup binding is invalid."),

            Self::InvalidLifecycle => {
                formatter.write_str("Container creation requires an unused reservation.")
            }

            Self::InvalidResponse => {
                formatter.write_str("Container creation response is invalid or ambiguous.")
            }

            Self::DeadlineExceeded => formatter.write_str("Container creation deadline exceeded."),
        }
    }
}

impl Error for CreationError {}

impl From<ImageError> for CreationError {
    fn from(error: ImageError) -> Self {
        Self::Image(error)
    }
}

impl From<SourceBindingError> for CreationError {
    fn from(error: SourceBindingError) -> Self {
        Self::Source(error)
    }
}

impl From<TransportError> for CreationError {
    fn from(error: TransportError) -> Self {
        Self::Transport(error)
    }
}

impl From<LifecycleError> for CreationError {
    fn from(error: LifecycleError) -> Self {
        Self::Lifecycle(error)
    }
}

pub type CreationResult<T> = Result<T, CreationError>;

// ---------------------------------------------------------------------
// Deterministic container naming
// ---------------------------------------------------------------------

/// The launch mode must not create another resource
/// identity for the same fenced execution attempt.
pub fn expected_container_name(source: &SourceVolumePlan) -> String {
    let mut hasher = Sha256::new();

    hasher.update(NAME_DOMAIN);
    hasher.update(source.name().as_bytes());

    format!("quantdesk-m05-sandbox-{:x}", hasher.finalize())
}

// ---------------------------------------------------------------------
// Immutable container plan
// ---------------------------------------------------------------------

#[derive(Debug)]
pub struct DockerContainerPlan {
    name: String,
    image_id: String,
    labels: BTreeMap<String, String>,
    arguments: Vec<String>,
    cgroup_plan: AttemptCgroupPlan,
    launch_mode: ContainerLaunchMode,
    tmpfs: &'static [&'static str],
    dependencies: Option<DependencyBinding>,
    native_workspace: bool,
    has_datasets: bool,
    working_directory: String,
}

impl DockerContainerPlan {
    /// Preserves the existing direct script plan.
    pub fn new(
        specification: &SandboxSpecification,
        source: &PreparedSourceBinding,
    ) -> CreationResult<Self> {
        Self::new_with_mode(specification, source, ContainerLaunchMode::DirectScript)
    }
    /// Constructs a gated container plan from a validated
    /// immutable SCRIPT specification and prepared source.
    ///
    /// The historical method name is retained for internal
    /// compatibility.
    ///
    /// Container planning does not authorize startup.
    pub fn new_gated_reference(
        specification: &SandboxSpecification,
        source: &PreparedSourceBinding,
    ) -> CreationResult<Self> {
        Self::new_with_mode(specification, source, ContainerLaunchMode::GatedReference)
    }

    pub(super) fn new_with_mode(
        specification: &SandboxSpecification,
        source: &PreparedSourceBinding,
        launch_mode: ContainerLaunchMode,
    ) -> CreationResult<Self> {
        Self::from_expected_source(specification, source.plan(), launch_mode)
    }

    /// Reconstructs immutable configuration for read-only recovery inspection.
    /// This does not issue a staging receipt or authorize container creation.
    pub(super) fn from_expected_source(
        specification: &SandboxSpecification,
        source_plan: &SourceVolumePlan,
        launch_mode: ContainerLaunchMode,
    ) -> CreationResult<Self> {
        Self::from_source_with_mounts(specification, source_plan, launch_mode, if specification.native_workspace() { NATIVE_TMPFS } else { BOUNDED_TMPFS })
    }

    /// Legacy configuration is recognized only for abandoned-attempt cleanup.
    /// It must never be used to create or start a new researcher container.
    #[cfg(target_os = "linux")]
    pub(super) fn legacy_recovery_plan(
        specification: &SandboxSpecification,
        source_plan: &SourceVolumePlan,
    ) -> CreationResult<Self> {
        if specification.dependencies().is_some() || specification.dataset_digest().is_some() {
            return Err(CreationError::InvalidBinding);
        }
        Self::from_source_with_mounts(
            specification,
            source_plan,
            ContainerLaunchMode::GatedReference,
            LEGACY_TMPFS,
        )
    }

    fn from_source_with_mounts(
        specification: &SandboxSpecification,
        source_plan: &SourceVolumePlan,
        launch_mode: ContainerLaunchMode,
        tmpfs: &'static [&'static str],
    ) -> CreationResult<Self> {
        if !source_plan.matches_specification(specification) {
            return Err(CreationError::InvalidBinding);
        }
        launch_mode.validate(specification)?;

        let cgroup_plan = AttemptCgroupPlan::new(source_plan, CgroupDriver::CgroupFs)
            .map_err(|_| CreationError::InvalidBinding)?;

        let name = expected_container_name(source_plan);
        let attempt = specification.attempt();
        let fence = attempt.fence_generation().to_string();

        let mut labels: BTreeMap<String, String> = [
            ("io.quantdesk.purpose", CONTAINER_PURPOSE),
            ("io.quantdesk.engine", source_plan.engine_id()),
            ("io.quantdesk.execution", attempt.execution_id()),
            ("io.quantdesk.attempt", attempt.attempt_id()),
            ("io.quantdesk.worker", attempt.worker_id()),
            ("io.quantdesk.fence", fence.as_str()),
            ("io.quantdesk.source.volume", source_plan.name()),
            ("io.quantdesk.source.digest", specification.source_digest()),
            (
                "io.quantdesk.source.entry-id",
                specification.entry_point_file_id(),
            ),
            (
                "io.quantdesk.source.entry-path",
                specification.entry_point_path(),
            ),
            ("io.quantdesk.runtime.image", specification.image_id()),
            (
                "io.quantdesk.environment.digest",
                specification.environment().digest.as_str(),
            ),
            ("io.quantdesk.policy", specification.policy_version()),
        ]
        .into_iter()
        .map(|(key, value)| (key.to_owned(), value.to_owned()))
        .collect();

        if let Some(dependencies) = specification.dependencies() {
            if dependencies.engine_id() != source_plan.engine_id() {
                return Err(CreationError::InvalidBinding);
            }
            labels.insert(
                "io.quantdesk.environment.volume".to_owned(),
                dependencies.volume().to_owned(),
            );
            labels.insert(
                "io.quantdesk.environment.manifest".to_owned(),
                dependencies.manifest_digest().to_owned(),
            );
        }

        if let Some(digest)=specification.dataset_digest(){labels.insert("io.quantdesk.dataset.manifest".into(),digest.into());}
        let arguments = build_arguments(
            &name,
            specification,
            source_plan,
            &labels,
            cgroup_plan.docker_parent(),
            launch_mode,
            tmpfs,
        )?;

        Ok(Self {
            name,
            image_id: specification.image_id().to_owned(),
            labels,
            arguments,
            cgroup_plan,
            launch_mode,
            tmpfs,
            dependencies: specification.dependencies().cloned(),
            native_workspace: specification.native_workspace(),
            has_datasets: specification.dataset_digest().is_some(),
            working_directory: specification.working_directory().to_owned(),
        })
    }

    pub(super) fn permits_creation(&self) -> bool {
        self.tmpfs == if self.native_workspace { NATIVE_TMPFS } else { BOUNDED_TMPFS }
    }

    pub(super) fn native_workspace(&self) -> bool { self.native_workspace }
    pub(super) fn has_datasets(&self)->bool{self.has_datasets}

    pub(super) fn working_directory(&self) -> &str { &self.working_directory }

    pub(super) fn tmpfs_definitions(&self) -> &[&str] {
        self.tmpfs
    }

    pub fn dependencies(&self) -> Option<&DependencyBinding> {
        self.dependencies.as_ref()
    }

    pub fn name(&self) -> &str {
        &self.name
    }

    pub fn image_id(&self) -> &str {
        &self.image_id
    }

    pub fn labels(&self) -> &BTreeMap<String, String> {
        &self.labels
    }

    pub fn arguments(&self) -> &[String] {
        &self.arguments
    }

    pub fn cgroup_plan(&self) -> &AttemptCgroupPlan {
        &self.cgroup_plan
    }

    pub fn launch_mode(&self) -> ContainerLaunchMode {
        self.launch_mode
    }
}

// ---------------------------------------------------------------------
// Fixed Docker argument construction
// ---------------------------------------------------------------------
fn build_arguments(
    name: &str,
    specification: &SandboxSpecification,
    source: &SourceVolumePlan,
    labels: &BTreeMap<String, String>,
    cgroup_parent: &str,
    launch_mode: ContainerLaunchMode,
    tmpfs: &[&str],
) -> CreationResult<Vec<String>> {
    let limits = specification.limits();
    let isolation = specification.isolation();

    let mut arguments: Vec<String> = [
        "container",
        "create",
        "--pull=never",
        "--restart=no",
        "--runtime=runc",
        "--network=none",
        "--ipc=private",
        "--cgroupns=private",
        "--read-only",
        "--cap-drop=ALL",
        "--security-opt=no-new-privileges=true",
        "--privileged=false",
        "--init=false",
        "--no-healthcheck",
        "--log-driver=none",
        "--stop-signal=SIGTERM",
        "--stop-timeout=2",
        "--hostname=quantdesk-sandbox",
    ]
    .into_iter()
    .map(str::to_owned)
    .collect();

    push_option(&mut arguments, "--name", name);

    push_option(&mut arguments, "--cgroup-parent", cgroup_parent);

    push_option(
        &mut arguments,
        "--user",
        format!("{}:{}", isolation.uid, isolation.gid),
    );

    push_option(
        &mut arguments,
        "--workdir",
        specification.working_directory(),
    );

    let cpus = format!(
        "{}.{:03}",
        limits.cpu_millicores / 1000,
        limits.cpu_millicores % 1000,
    );

    push_option(&mut arguments, "--cpus", cpus);

    push_option(&mut arguments, "--memory", limits.memory_bytes.to_string());

    push_option(
        &mut arguments,
        "--memory-swap",
        limits.memory_bytes.to_string(),
    );

    push_option(
        &mut arguments,
        "--pids-limit",
        limits.max_processes.to_string(),
    );

    push_option(&mut arguments, "--shm-size", SHM_SIZE_BYTES.to_string());

    push_option(&mut arguments, "--mount", source.expected_mount_argument());
    if let Some(mount)=source.dataset_mount_argument(){push_option(&mut arguments,"--mount",mount);}
    if let Some(dependencies) = specification.dependencies() {
        push_option(&mut arguments, "--mount", dependencies.mount_argument());
    }

    for &definition in tmpfs {
        push_option(&mut arguments, "--tmpfs", definition);
    }

    for &(key, value) in specification.environment_variables() {
        push_option(&mut arguments, "--env", format!("{key}={value}"));
    }

    for (key, value) in labels {
        push_option(&mut arguments, "--label", format!("{key}={value}"));
    }

    // Launch configuration is selected exclusively
    // by trusted infrastructure.
    match launch_mode {
        ContainerLaunchMode::DirectScript => {
            let argv = specification.argv();

            push_option(&mut arguments, "--entrypoint", argv[0]);

            arguments.push(specification.image_id().to_owned());

            arguments.extend(argv[1..].iter().map(|value| (*value).to_owned()));
        }

        ContainerLaunchMode::GatedReference => {
            let gate = ScriptGateCommand::from_specification(specification)
                .map_err(|_| CreationError::InvalidBinding)?;

            push_option(&mut arguments, "--entrypoint", gate.executable());

            arguments.push(specification.image_id().to_owned());

            // The immutable trusted launcher and selected
            // Python entry point are separate arguments.
            //
            // No shell or researcher code interpolation.
            arguments.extend_from_slice(gate.arguments());
        }
    }

    Ok(arguments)
}

fn push_option(arguments: &mut Vec<String>, option: &str, value: impl Into<String>) {
    arguments.push(option.to_owned());
    arguments.push(value.into());
}

// ---------------------------------------------------------------------
// Creation request and receipt
// ---------------------------------------------------------------------

pub struct CreationRequest<'a> {
    pub specification: &'a SandboxSpecification,
    pub approved_environment: &'a ApprovedEnvironment,
    pub expected_base_reference: &'a str,
    pub source_plan: SourceVolumePlan,
    pub staging_receipt: &'a TrustedStagingReceipt,
}

#[derive(Debug)]
pub struct ContainerCreationReceipt {
    identity: SandboxIdentity,
    plan: DockerContainerPlan,
}

impl ContainerCreationReceipt {
    pub fn identity(&self) -> &SandboxIdentity {
        &self.identity
    }

    pub fn plan(&self) -> &DockerContainerPlan {
        &self.plan
    }
}

// ---------------------------------------------------------------------
// Controlled container creation
// ---------------------------------------------------------------------

/// Existing direct creation path.
///
/// Preserved for the validated reference smoke tests.
pub async fn create_unstarted(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: CreationRequest<'_>,
    deadline: Instant,
) -> CreationResult<ContainerCreationReceipt> {
    create_unstarted_with_mode(
        transport,
        lifecycle,
        request,
        ContainerLaunchMode::DirectScript,
        deadline,
    )
    .await
}
/// Allocates an unstarted, signal-gated Python container
/// for a validated immutable SCRIPT specification.
///
/// The historical method name is retained for internal
/// compatibility.
///
/// Does not authorize startup or release.
pub async fn create_gated_reference_unstarted(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: CreationRequest<'_>,
    deadline: Instant,
) -> CreationResult<ContainerCreationReceipt> {
    create_unstarted_with_mode(
        transport,
        lifecycle,
        request,
        ContainerLaunchMode::GatedReference,
        deadline,
    )
    .await
}

async fn create_unstarted_with_mode(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: CreationRequest<'_>,
    launch_mode: ContainerLaunchMode,
    deadline: Instant,
) -> CreationResult<ContainerCreationReceipt> {
    let specification = request.specification;

    if lifecycle.phase() != SandboxPhase::Reserved || lifecycle.stop_reason().is_some() {
        return Err(CreationError::InvalidLifecycle);
    }

    if lifecycle.attempt() != specification.attempt()
        || !request.source_plan.matches_specification(specification)
        || request.approved_environment != specification.approved_environment()
    {
        return Err(CreationError::InvalidBinding);
    }
    // Reject an invalid launch configuration before
    // contacting Docker or allocating resources.
    launch_mode.validate(specification)?;

    check_deadline(deadline)?;

    let engine = verify_engine(transport, request.source_plan.engine_id(), deadline)
        .await
        .map_err(|_| CreationError::InvalidBinding)?;

    if engine.cgroup_driver() != "cgroupfs" {
        return Err(CreationError::InvalidBinding);
    }

    check_deadline(deadline)?;

    let image = verify_image(
        transport,
        request.source_plan.engine_id(),
        request.approved_environment,
        request.expected_base_reference,
        deadline,
    )
    .await?;

    if image.image_id() != specification.image_id() {
        return Err(CreationError::InvalidBinding);
    }

    if let Some(dependencies) = specification.dependencies() {
        if dependencies.engine_id() != engine.engine_id()
            || dependencies.architecture() != engine.architecture().as_str()
        {
            return Err(CreationError::InvalidBinding);
        }
        let output = transport
            .inspect_dependency_volume(dependencies, deadline)
            .await?;
        if !output.stderr().is_empty()
            || dependencies
                .verify_volume_document(output.stdout())
                .is_err()
        {
            return Err(CreationError::InvalidBinding);
        }
    }

    let source = verify_prepared_source(
        transport,
        request.source_plan,
        request.staging_receipt,
        deadline,
    )
    .await?;

    let plan = DockerContainerPlan::new_with_mode(specification, &source, launch_mode)?;

    if plan.cgroup_plan().driver().as_str() != engine.cgroup_driver() {
        return Err(CreationError::InvalidBinding);
    }

    check_deadline(deadline)?;

    lifecycle.begin_create()?;

    let result = async {
        let output = transport.create_container(&plan, deadline).await?;

        if !output.stderr().is_empty() {
            return Err(CreationError::InvalidResponse);
        }

        let runtime_id = parse_container_id(output.stdout())?;

        let identity = SandboxIdentity::new(specification.attempt().clone(), runtime_id)?;

        check_deadline(deadline)?;

        // Remains Creating until independently
        // inspected by the trusted verifier.
        Ok(ContainerCreationReceipt { identity, plan })
    }
    .await;

    if result.is_err() {
        let _ = lifecycle.mark_uncertain();
    }

    result
}

// ---------------------------------------------------------------------
// Strict Docker response parsing
// ---------------------------------------------------------------------

fn parse_container_id(bytes: &[u8]) -> CreationResult<&str> {
    let output = std::str::from_utf8(bytes).map_err(|_| CreationError::InvalidResponse)?;

    let identity = output
        .strip_suffix("\r\n")
        .or_else(|| output.strip_suffix('\n'))
        .unwrap_or(output);

    if identity.len() != 64
        || !identity
            .bytes()
            .all(|byte| byte.is_ascii_digit() || matches!(byte, b'a'..=b'f'))
    {
        return Err(CreationError::InvalidResponse);
    }

    Ok(identity)
}

fn check_deadline(deadline: Instant) -> CreationResult<()> {
    if Instant::now() < deadline {
        Ok(())
    } else {
        Err(CreationError::DeadlineExceeded)
    }
}

// ---------------------------------------------------------------------
// Regression tests
// ---------------------------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn accepts_exact_container_identity() {
        let identity = "0123456789abcdef".repeat(4);

        for output in [
            identity.clone(),
            format!("{identity}\n"),
            format!("{identity}\r\n"),
        ] {
            assert_eq!(
                parse_container_id(output.as_bytes()).unwrap(),
                identity.as_str(),
            );
        }
    }

    #[test]
    fn rejects_ambiguous_creation_responses() {
        let identity = "a".repeat(64);

        for output in [
            String::new(),
            "a".repeat(12),
            "a".repeat(63),
            "a".repeat(65),
            "A".repeat(64),
            "g".repeat(64),
            format!(" {identity}"),
            format!("{identity} "),
            format!("{identity}\r"),
            format!("{identity}\n\n"),
            format!("warning\n{identity}"),
            format!("{identity}\n{identity}"),
        ] {
            assert_eq!(
                parse_container_id(output.as_bytes()).unwrap_err(),
                CreationError::InvalidResponse,
            );
        }

        assert_eq!(
            parse_container_id(&[0xff]).unwrap_err(),
            CreationError::InvalidResponse,
        );
    }
}
