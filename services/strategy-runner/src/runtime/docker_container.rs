//! M05 controlled Docker container creation.
//!
//! Creates an unstarted sandbox from a validated
//! execution specification and verified source binding.
//!
//! Phase 6.4F.2C.1 binds the container configuration
//! to a deterministic attempt-specific cgroup parent.
//!
//! Container creation is not authorization to launch.
//! Independent inspection and lifecycle verification
//! remain mandatory before execution.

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

const NAME_DOMAIN: &[u8] = b"QuantDesk/M05/container/v1\0";

pub const CONTAINER_PURPOSE: &str = "m05-execution-sandbox";

pub const OUTPUT_TMPFS: &str =
    "/outputs:rw,nosuid,nodev,noexec,size=64m,nr_inodes=256,uid=65532,gid=65532,mode=0700";

pub const SCRATCH_TMPFS: &str =
    "/scratch:rw,nosuid,nodev,noexec,size=128m,nr_inodes=512,uid=65532,gid=65532,mode=0700";

pub const SHM_SIZE_BYTES: u64 = 1_048_576;

// ---------------------------------------------------------------------
// Container creation errors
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
            Self::Image(error) => {
                write!(formatter, "Runtime image verification failed: {error}")
            }

            Self::Source(error) => {
                write!(formatter, "Prepared source verification failed: {error}")
            }

            Self::Transport(error) => {
                write!(formatter, "Container creation transport failed: {error}")
            }

            Self::Lifecycle(error) => {
                write!(formatter, "Sandbox lifecycle failed: {error}")
            }

            Self::InvalidBinding => {
                formatter.write_str("Container source, environment or cgroup binding is invalid.")
            }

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

/// Derives a deterministic container name from
/// the already fenced source volume identity.
///
/// Source or environment changes must not create
/// another container name for the same identity.
pub fn expected_container_name(source: &SourceVolumePlan) -> String {
    let mut hasher = Sha256::new();

    hasher.update(NAME_DOMAIN);

    hasher.update(source.name().as_bytes());

    format!("quantdesk-m05-sandbox-{:x}", hasher.finalize())
}

// ---------------------------------------------------------------------
// Immutable Docker creation plan
// ---------------------------------------------------------------------

/// Immutable Docker-specific creation configuration.
///
/// This plan includes the deterministic attempt
/// cgroup binding. It does not establish exclusive
/// kernel parent ownership or runtime membership.
#[derive(Debug)]
pub struct DockerContainerPlan {
    name: String,
    image_id: String,
    labels: BTreeMap<String, String>,
    arguments: Vec<String>,
    cgroup_plan: AttemptCgroupPlan,
}

impl DockerContainerPlan {
    pub fn new(
        specification: &SandboxSpecification,
        source: &PreparedSourceBinding,
    ) -> CreationResult<Self> {
        if !source.matches_specification(specification) {
            return Err(CreationError::InvalidBinding);
        }

        let source_plan = source.plan();

        // Initial execution backend supports cgroupfs.
        //
        // The actual engine driver is independently
        // checked before creation and startup.
        let cgroup_plan = AttemptCgroupPlan::new(source_plan, CgroupDriver::CgroupFs)
            .map_err(|_| CreationError::InvalidBinding)?;

        let name = expected_container_name(source_plan);

        let attempt = specification.attempt();

        let fence = attempt.fence_generation().to_string();

        let labels: BTreeMap<String, String> = [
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

        let arguments = build_arguments(
            &name,
            specification,
            source,
            &labels,
            cgroup_plan.docker_parent(),
        );

        Ok(Self {
            name,
            image_id: specification.image_id().to_owned(),
            labels,
            arguments,
            cgroup_plan,
        })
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

    /// Returns the immutable attempt cgroup plan.
    pub fn cgroup_plan(&self) -> &AttemptCgroupPlan {
        &self.cgroup_plan
    }
}

// ---------------------------------------------------------------------
// Fixed Docker command construction
// ---------------------------------------------------------------------

fn build_arguments(
    name: &str,
    specification: &SandboxSpecification,
    source: &PreparedSourceBinding,
    labels: &BTreeMap<String, String>,
    cgroup_parent: &str,
) -> Vec<String> {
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

    // Mandatory deterministic attempt parent.
    //
    // This option is derived exclusively from the
    // validated fenced source identity.
    push_option(&mut arguments, "--cgroup-parent", cgroup_parent);

    push_option(
        &mut arguments,
        "--user",
        format!("{}:{}", isolation.uid, isolation.gid,),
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

    // Equal memory and memory-swap limits prohibit
    // additional swap allocation.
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

    // Exactly one authorized read-only source volume.
    push_option(&mut arguments, "--mount", source.mount_argument());

    // Bounded writable execution filesystems.
    push_option(&mut arguments, "--tmpfs", OUTPUT_TMPFS);

    push_option(&mut arguments, "--tmpfs", SCRATCH_TMPFS);

    // The image defaults were separately verified.
    // Explicitly repeat the fixed QuantDesk values.
    //
    // No user-provided or host environment is merged.
    for &(key, value) in specification.environment_variables() {
        push_option(&mut arguments, "--env", format!("{key}={value}"));
    }

    for (key, value) in labels {
        push_option(&mut arguments, "--label", format!("{key}={value}"));
    }

    let argv = specification.argv();

    // Override only the interpreter executable.
    // The remaining three elements become the
    // container command arguments.
    push_option(&mut arguments, "--entrypoint", argv[0]);

    // All Docker options precede the immutable
    // image ID. No shell or arbitrary host command.
    arguments.push(specification.image_id().to_owned());

    arguments.extend(argv[1..].iter().map(|value| (*value).to_owned()));

    arguments
}

fn push_option(arguments: &mut Vec<String>, option: &str, value: impl Into<String>) {
    arguments.push(option.to_owned());

    arguments.push(value.into());
}

// ---------------------------------------------------------------------
// Trusted creation request and receipt
// ---------------------------------------------------------------------

/// Trusted inputs for one container allocation.
pub struct CreationRequest<'a> {
    pub specification: &'a SandboxSpecification,

    pub approved_environment: &'a ApprovedEnvironment,

    pub expected_base_reference: &'a str,

    pub source_plan: SourceVolumePlan,

    pub staging_receipt: &'a TrustedStagingReceipt,
}

/// Evidence returned after Docker reports a
/// successful container creation operation.
///
/// This receipt does not authorize container startup.
/// Independent inspection remains mandatory.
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
// Controlled unstarted container allocation
// ---------------------------------------------------------------------

/// Allocates an unstarted Docker container.
///
/// All image, source and engine checks occur before
/// creation intent is recorded.
///
/// Any failure after creation intent is recorded
/// requires reconciliation.
///
/// No automatic retry, startup or removal occurs.
pub async fn create_unstarted(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: CreationRequest<'_>,
    deadline: Instant,
) -> CreationResult<ContainerCreationReceipt> {
    let specification = request.specification;

    if lifecycle.phase() != SandboxPhase::Reserved || lifecycle.stop_reason().is_some() {
        return Err(CreationError::InvalidLifecycle);
    }

    if lifecycle.attempt() != specification.attempt()
        || !request.source_plan.matches_specification(specification)
        || request.approved_environment.identity() != specification.environment()
        || request.approved_environment.image_id() != specification.image_id()
    {
        return Err(CreationError::InvalidBinding);
    }

    check_deadline(deadline)?;

    // Independently verify the current engine and
    // its cgroup driver before allocating resources.
    let engine = verify_engine(transport, request.source_plan.engine_id(), deadline)
        .await
        .map_err(|_| CreationError::InvalidBinding)?;

    // Systemd planning exists, but its native
    // provisioning backend is not yet supported.
    if engine.cgroup_driver() != "cgroupfs" {
        return Err(CreationError::InvalidBinding);
    }

    check_deadline(deadline)?;

    // Independently verify the approved immutable
    // Python runtime image.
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

    // Independently verify the prepared source
    // volume and trusted staging receipt.
    let source = verify_prepared_source(
        transport,
        request.source_plan,
        request.staging_receipt,
        deadline,
    )
    .await?;

    let plan = DockerContainerPlan::new(specification, &source)?;

    // Ensure the immutable plan agrees with the
    // independently observed engine configuration.
    if plan.cgroup_plan().driver().as_str() != engine.cgroup_driver() {
        return Err(CreationError::InvalidBinding);
    }

    check_deadline(deadline)?;

    // Record creation intent before communicating
    // the mutating operation to Docker.
    lifecycle.begin_create()?;

    let result = async {
        let output = transport.create_container(&plan, deadline).await?;

        // Treat warnings and unexpected diagnostics
        // conservatively during this checkpoint.
        if !output.stderr().is_empty() {
            return Err(CreationError::InvalidResponse);
        }

        let runtime_id = parse_container_id(output.stdout())?;

        let identity = SandboxIdentity::new(specification.attempt().clone(), runtime_id)?;

        check_deadline(deadline)?;

        // The lifecycle remains Creating until
        // independent container inspection succeeds.
        Ok(ContainerCreationReceipt { identity, plan })
    }
    .await;

    if result.is_err() {
        let _ = lifecycle.mark_uncertain();
    }

    result
}

// ---------------------------------------------------------------------
// Strict Docker creation response parsing
// ---------------------------------------------------------------------

fn parse_container_id(bytes: &[u8]) -> CreationResult<&str> {
    let output = std::str::from_utf8(bytes).map_err(|_| CreationError::InvalidResponse)?;

    // Accept a bare ID or exactly one line ending.
    //
    // Never trim arbitrary whitespace or accept
    // several lines of daemon output.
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
// Container creation response regression tests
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
