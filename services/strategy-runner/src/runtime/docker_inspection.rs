//! M05 independent Docker container policy inspection.
//!
//! Verifies an allocated sandbox against its immutable
//! creation plan, approved image and attempt cgroup.
//!
//! Docker metadata is not proof of effective Linux
//! isolation. Runtime probes, durable ownership and
//! independent watchdog enforcement remain required.

use super::dependency_environment::DEPENDENCY_PATH;
use std::collections::{BTreeMap, BTreeSet};
use std::error::Error;
use std::fmt;
use std::time::Instant;

use serde::de::{self, Deserialize, Deserializer, MapAccess, SeqAccess, Visitor};

use serde_json::{Map, Number, Value, json};

use super::docker_container::{ContainerCreationReceipt, DockerContainerPlan, SHM_SIZE_BYTES};

use super::docker_engine::verify_engine;

use super::docker_image::{VerifiedImage, verify_image};

use super::docker_source::{SourceVolumePlan, TrustedStagingReceipt, verify_prepared_source};

use super::docker_transport::{DockerTransport, MAX_DOCKER_STDOUT_BYTES};

use super::sandbox_lifecycle::{SandboxIdentity, SandboxLifecycle, SandboxPhase};

use super::docker_container::ContainerLaunchMode;
use super::sandbox_specification::{
    ApprovedEnvironment, PYTHON_EXECUTABLE, STANDARD_SCRIPT_LIMITS, SandboxSpecification,
    WORKSPACE_PATH,
};

use super::script_gate::ScriptGateCommand;

const ZERO_TIMESTAMP: &str = "0001-01-01T00:00:00Z";

// ---------------------------------------------------------------------
// Inspection errors
// ---------------------------------------------------------------------

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum InspectionError {
    InvalidLifecycle,
    InvalidBinding,
    InvalidResponse,
    PolicyMismatch(&'static str),
    ImageVerificationFailed,
    SourceVerificationFailed,
    TransportFailed,
    LifecycleTransitionFailed,
    DeadlineExceeded,
    IdentityMismatch,
}

impl fmt::Display for InspectionError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::PolicyMismatch(field) => {
                write!(formatter, "Container policy mismatch: {field}")
            }

            other => {
                write!(formatter, "Container inspection failed: {other:?}")
            }
        }
    }
}

impl Error for InspectionError {}

pub type InspectionResult<T> = Result<T, InspectionError>;

// ---------------------------------------------------------------------
// Trusted inspection inputs
// ---------------------------------------------------------------------

/// Trusted expectations for deterministic inspection.
///
/// The live verifier constructs these values from
/// the original receipt and independently verified
/// image metadata.
pub struct InspectionExpectation<'a> {
    pub plan: &'a DockerContainerPlan,
    pub identity: &'a SandboxIdentity,
    pub image_environment: &'a [String],
    pub image_labels: &'a BTreeMap<String, String>,
}

/// Inputs retained by trusted infrastructure after
/// a successful creation operation.
pub struct VerificationRequest<'a> {
    pub creation: &'a ContainerCreationReceipt,
    pub specification: &'a SandboxSpecification,
    pub approved_environment: &'a ApprovedEnvironment,
    pub expected_base_reference: &'a str,
    pub staging_receipt: &'a TrustedStagingReceipt,
}

// ---------------------------------------------------------------------
// Independent created-container verification
// ---------------------------------------------------------------------

/// Independently verifies the created container.
///
/// Any failure after creation intent requires
/// reconciliation. No startup or removal occurs.
pub async fn verify_created(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: VerificationRequest<'_>,
    deadline: Instant,
) -> InspectionResult<()> {
    if lifecycle.phase() != SandboxPhase::Creating {
        return Err(InspectionError::InvalidLifecycle);
    }

    let result = verify_created_inner(transport, lifecycle, request, deadline).await;

    if result.is_err() {
        let _ = lifecycle.mark_uncertain();
    }

    result
}

async fn verify_created_inner(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: VerificationRequest<'_>,
    deadline: Instant,
) -> InspectionResult<()> {
    let launch_mode = request.creation.plan().launch_mode();

    verify_unstarted_configuration_for_mode(transport, lifecycle, &request, launch_mode, deadline)
        .await?;

    lifecycle
        .observe_created(request.creation.identity().clone())
        .map_err(|_| InspectionError::LifecycleTransitionFailed)?;

    Ok(())
}

// ---------------------------------------------------------------------
// Independent verification before startup
// ---------------------------------------------------------------------

pub(super) async fn verify_unstarted_configuration_for_mode(
    transport: &DockerTransport,
    lifecycle: &SandboxLifecycle,
    request: &VerificationRequest<'_>,
    expected_launch_mode: ContainerLaunchMode,
    deadline: Instant,
) -> InspectionResult<VerifiedImage> {
    let specification = request.specification;
    let creation = request.creation;

    check_deadline(deadline)?;

    require_binding(creation.plan().launch_mode() == expected_launch_mode)?;

    require_binding(
        lifecycle.attempt() == specification.attempt()
            && creation.identity().attempt() == specification.attempt()
            && !lifecycle.launch_requested()
            && !lifecycle.launch_observed()
            && lifecycle.stop_reason().is_none()
            && request.approved_environment == specification.approved_environment(),
    )?;

    let engine_id = creation
        .plan()
        .labels()
        .get("io.quantdesk.engine")
        .ok_or(InspectionError::InvalidBinding)?;

    // Independently verify that the current Docker
    // engine still uses the expected cgroup driver.
    let engine = verify_engine(transport, engine_id, deadline)
        .await
        .map_err(|_| InspectionError::PolicyMismatch("CgroupDriver"))?;

    require(
        engine.cgroup_driver() == creation.plan().cgroup_plan().driver().as_str(),
        "CgroupDriver",
    )?;

    check_deadline(deadline)?;

    // Reverify image and engine rather than trusting
    // the previous creation-time snapshot.
    let image = verify_image(
        transport,
        engine_id,
        request.approved_environment,
        request.expected_base_reference,
        deadline,
    )
    .await
    .map_err(|_| InspectionError::ImageVerificationFailed)?;

    if let Some(dependencies) = specification.dependencies() {
        require_binding(
            dependencies.engine_id() == engine.engine_id()
                && dependencies.architecture() == engine.architecture().as_str(),
        )?;
        let output = transport
            .inspect_dependency_volume(dependencies, deadline)
            .await
            .map_err(|_| InspectionError::TransportFailed)?;
        if !output.stderr().is_empty()
            || dependencies
                .verify_volume_document(output.stdout())
                .is_err()
        {
            return Err(InspectionError::PolicyMismatch("dependency volume"));
        }
    }

    // Independently reconstruct the source binding.
    let source_plan = SourceVolumePlan::new(specification, engine_id)
        .map_err(|_| InspectionError::InvalidBinding)?;

    let source = verify_prepared_source(transport, source_plan, request.staging_receipt, deadline)
        .await
        .map_err(|_| InspectionError::SourceVerificationFailed)?;

    // Reconstruct the complete creation plan,
    // including its deterministic cgroup parent.
    let expected_plan =
        DockerContainerPlan::new_with_mode(specification, &source, expected_launch_mode)
            .map_err(|_| InspectionError::InvalidBinding)?;

    require_binding(
        expected_plan.name() == creation.plan().name()
            && expected_plan.image_id() == creation.plan().image_id()
            && expected_plan.labels() == creation.plan().labels()
            && expected_plan.arguments() == creation.plan().arguments()
            && expected_plan.cgroup_plan() == creation.plan().cgroup_plan()
            && image.image_id() == expected_plan.image_id(),
    )?;

    let output = transport
        .inspect_created_container(creation, deadline)
        .await
        .map_err(|_| InspectionError::TransportFailed)?;

    if !output.stderr().is_empty() {
        return Err(InspectionError::InvalidResponse);
    }

    verify_container_document(
        output.stdout(),
        InspectionExpectation {
            plan: &expected_plan,
            identity: creation.identity(),
            image_environment: image.environment_variables(),
            image_labels: image.image_labels(),
        },
    )?;

    check_deadline(deadline)?;

    Ok(image)
}

// ---------------------------------------------------------------------
// Pure container policy verification
// ---------------------------------------------------------------------

/// Pure validation of a single Docker inspection
/// document. Does not communicate with Docker.
pub fn verify_container_document(
    bytes: &[u8],
    expected: InspectionExpectation<'_>,
) -> InspectionResult<()> {
    let document = parse_document(bytes)?;

    verify_identity(&document, &expected)?;

    verify_state(&document)?;

    verify_process(&document, &expected)?;

    verify_host_configuration(&document, expected.plan.cgroup_plan().docker_parent())?;

    verify_mounts(&document, &expected)?;

    verify_network(&document)?;

    Ok(())
}

// ---------------------------------------------------------------------
// Container identity verification
// ---------------------------------------------------------------------

fn verify_identity(document: &Value, expected: &InspectionExpectation<'_>) -> InspectionResult<()> {
    let plan = expected.plan;
    let identity = expected.identity;
    let runtime_id = identity.runtime_id();

    require_binding(
        runtime_id.len() == 64
            && runtime_id
                .bytes()
                .all(|byte| byte.is_ascii_digit() || matches!(byte, b'a'..=b'f')),
    )?;

    let attempt = identity.attempt();

    for (key, value) in [
        ("io.quantdesk.execution", attempt.execution_id()),
        ("io.quantdesk.attempt", attempt.attempt_id()),
        ("io.quantdesk.worker", attempt.worker_id()),
    ] {
        require_binding(plan.labels().get(key).map(String::as_str) == Some(value))?;
    }

    require_binding(
        plan.labels()
            .get("io.quantdesk.fence")
            .is_some_and(|value| value == &attempt.fence_generation().to_string()),
    )?;

    // The cgroup plan must remain associated with
    // the same fenced source volume identity.
    require_binding(
        plan.labels()
            .get("io.quantdesk.source.volume")
            .map(String::as_str)
            == Some(plan.cgroup_plan().source_volume()),
    )?;

    exact(document, "/Id", json!(runtime_id))?;

    exact(document, "/Name", json!(format!("/{}", plan.name())))?;

    exact(document, "/Image", json!(plan.image_id()))?;

    exact(document, "/Config/Image", json!(plan.image_id()))?;

    // Docker inherits image labels and merges the
    // explicitly supplied container labels.
    let mut labels = expected.image_labels.clone();

    labels.extend(plan.labels().clone());

    exact(document, "/Config/Labels", json!(labels))
}

// ---------------------------------------------------------------------
// Never-started state verification
// ---------------------------------------------------------------------

fn verify_state(document: &Value) -> InspectionResult<()> {
    exact(document, "/State/Status", json!("created"))?;

    exact(document, "/State/Pid", json!(0))?;

    exact(document, "/State/ExitCode", json!(0))?;

    exact(document, "/RestartCount", json!(0))?;

    for path in [
        "/State/Running",
        "/State/Paused",
        "/State/Restarting",
        "/State/OOMKilled",
        "/State/Dead",
    ] {
        exact(document, path, json!(false))?;
    }

    exact(document, "/State/Error", json!(""))?;

    exact(document, "/State/StartedAt", json!(ZERO_TIMESTAMP))?;

    exact(document, "/State/FinishedAt", json!(ZERO_TIMESTAMP))?;

    optional_empty(document, "/State/Health")
}

// ---------------------------------------------------------------------
// Python process configuration verification
// ---------------------------------------------------------------------

fn verify_process(document: &Value, expected: &InspectionExpectation<'_>) -> InspectionResult<()> {
    let entry_path = expected
        .plan
        .labels()
        .get("io.quantdesk.source.entry-path")
        .ok_or(InspectionError::InvalidBinding)?;

    let (executable, arguments) = match expected.plan.launch_mode() {
        ContainerLaunchMode::DirectScript => (
            PYTHON_EXECUTABLE,
            vec![
                "-B".to_owned(),
                "-u".to_owned(),
                format!("{WORKSPACE_PATH}/{entry_path}"),
            ],
        ),

        ContainerLaunchMode::GatedReference => {
            // Reconstruct the complete expected launcher
            // from the trusted immutable container plan.
            //
            // The observed Docker process arguments are
            // never used to select the expected entry point.
            let gate = ScriptGateCommand::from_relative_entry_point_with_dependencies(
                entry_path,
                expected.plan.dependencies(),
            )
            .map_err(|_| InspectionError::InvalidBinding)?;

            (gate.executable(), gate.arguments().to_vec())
        }
    };

    exact(document, "/Path", json!(executable))?;
    exact(document, "/Args", json!(arguments))?;

    exact(document, "/Config/Entrypoint", json!([executable]))?;

    exact(document, "/Config/Cmd", json!(arguments))?;

    exact(document, "/Config/User", json!("65532:65532"))?;

    exact(document, "/Config/WorkingDir", json!(expected.plan.working_directory()))?;

    exact(document, "/Config/Hostname", json!("quantdesk-sandbox"))?;

    exact(document, "/Config/StopSignal", json!("SIGTERM"))?;

    exact(document, "/Config/StopTimeout", json!(2))?;

    for path in [
        "/Config/Tty",
        "/Config/OpenStdin",
        "/Config/StdinOnce",
        "/Config/AttachStdin",
    ] {
        exact(document, path, json!(false))?;
    }

    exact(document, "/Config/Healthcheck/Test", json!(["NONE"]))?;

    for path in [
        "/Config/Volumes",
        "/Config/ExposedPorts",
        "/Config/OnBuild",
        "/Config/Shell",
    ] {
        optional_empty(document, path)?;
    }

    let actual: Vec<String> = serde_json::from_value(
        document
            .pointer("/Config/Env")
            .cloned()
            .ok_or(InspectionError::InvalidResponse)?,
    )
    .map_err(|_| InspectionError::InvalidResponse)?;

    let mut actual_environment = environment_map(&actual)?;

    let expected_environment = environment_map(expected.image_environment)?;

    // A Docker version may expose its generated
    // hostname in Config.Env. Accept only the
    // exact explicitly configured hostname.
    if !expected_environment.contains_key("HOSTNAME")
        && actual_environment.get("HOSTNAME") == Some(&"quantdesk-sandbox")
    {
        actual_environment.remove("HOSTNAME");
    }

    require(actual_environment == expected_environment, "/Config/Env")
}

// ---------------------------------------------------------------------
// Docker host configuration verification
// ---------------------------------------------------------------------

fn verify_host_configuration(
    document: &Value,
    expected_cgroup_parent: &str,
) -> InspectionResult<()> {
    let limits = STANDARD_SCRIPT_LIMITS;

    let expected = [
        ("/HostConfig/Runtime", json!("runc")),
        ("/HostConfig/Privileged", json!(false)),
        ("/HostConfig/ReadonlyRootfs", json!(true)),
        ("/HostConfig/NetworkMode", json!("none")),
        ("/HostConfig/IpcMode", json!("private")),
        ("/HostConfig/CgroupnsMode", json!("private")),
        (
            "/HostConfig/NanoCpus",
            json!(u64::from(limits.cpu_millicores) * 1_000_000),
        ),
        ("/HostConfig/Memory", json!(limits.memory_bytes)),
        ("/HostConfig/MemorySwap", json!(limits.memory_bytes)),
        ("/HostConfig/PidsLimit", json!(limits.max_processes)),
        ("/HostConfig/ShmSize", json!(SHM_SIZE_BYTES)),
        ("/HostConfig/CapDrop", json!(["ALL"])),
        ("/HostConfig/RestartPolicy/Name", json!("no")),
        ("/HostConfig/RestartPolicy/MaximumRetryCount", json!(0)),
        ("/HostConfig/LogConfig/Type", json!("none")),
        ("/HostConfig/AutoRemove", json!(false)),
        ("/HostConfig/PublishAllPorts", json!(false)),
    ];

    for (path, value) in expected {
        exact(document, path, value)?;
    }

    // Phase 6.4F.2C.1:
    //
    // Require the exact immutable attempt parent.
    // Missing, null, empty or substituted parents
    // are rejected.
    verify_expected_cgroup_parent(document, expected_cgroup_parent)?;

    let security = document
        .pointer("/HostConfig/SecurityOpt")
        .and_then(Value::as_array)
        .ok_or(InspectionError::PolicyMismatch("/HostConfig/SecurityOpt"))?;

    require(
        security.len() == 1
            && matches!(
                security[0].as_str(),
                Some("no-new-privileges" | "no-new-privileges=true" | "no-new-privileges:true")
            ),
        "/HostConfig/SecurityOpt",
    )?;

    // Empty namespace modes retain private defaults.
    // Host or container-sharing modes are rejected.
    //
    // CgroupParent is intentionally excluded from
    // this list because it is now mandatory and
    // independently verified above.
    for path in [
        "/HostConfig/PidMode",
        "/HostConfig/UTSMode",
        "/HostConfig/UsernsMode",
        "/HostConfig/Cgroup",
        "/HostConfig/VolumeDriver",
    ] {
        optional_default(document, path, &json!(""))?;
    }

    for path in ["/HostConfig/Init", "/HostConfig/OomKillDisable"] {
        optional_default(document, path, &json!(false))?;
    }

    for path in [
        "/HostConfig/CpuShares",
        "/HostConfig/CpuPeriod",
        "/HostConfig/CpuQuota",
        "/HostConfig/MemoryReservation",
    ] {
        optional_default(document, path, &json!(0))?;
    }

    for path in [
        "/HostConfig/Binds",
        "/HostConfig/VolumesFrom",
        "/HostConfig/Devices",
        "/HostConfig/DeviceRequests",
        "/HostConfig/DeviceCgroupRules",
        "/HostConfig/CapAdd",
        "/HostConfig/GroupAdd",
        "/HostConfig/PortBindings",
        "/HostConfig/Links",
        "/HostConfig/ExtraHosts",
        "/HostConfig/Sysctls",
        "/HostConfig/Dns",
        "/HostConfig/DnsOptions",
        "/HostConfig/DnsSearch",
        "/HostConfig/StorageOpt",
        "/HostConfig/LogConfig/Config",
    ] {
        optional_empty(document, path)?;
    }

    // Require essential Docker default procfs/sysfs
    // protections rather than silently accepting
    // explicitly unmasked host-sensitive paths.
    require_paths(
        document,
        "/HostConfig/MaskedPaths",
        &[
            "/proc/kcore",
            "/proc/keys",
            "/proc/timer_list",
            "/sys/firmware",
        ],
    )?;

    require_paths(
        document,
        "/HostConfig/ReadonlyPaths",
        &["/proc/bus", "/proc/irq", "/proc/sys", "/proc/sysrq-trigger"],
    )
}

// ---------------------------------------------------------------------
// Deterministic cgroup parent verification
// ---------------------------------------------------------------------

/// Independently validates the configured cgroup parent.
///
/// Operates on a document already validated by the
/// bounded strict JSON parser.
///
/// A matching configured parent does not prove
/// effective kernel membership, exclusive ownership
/// or sandbox quiescence.
fn verify_expected_cgroup_parent(document: &Value, expected_parent: &str) -> InspectionResult<()> {
    require_binding(!expected_parent.is_empty())?;

    let observed_parent = document
        .pointer("/HostConfig/CgroupParent")
        .and_then(Value::as_str)
        .ok_or(InspectionError::PolicyMismatch("HostConfig.CgroupParent"))?;

    require(
        observed_parent == expected_parent,
        "HostConfig.CgroupParent",
    )
}

// ---------------------------------------------------------------------
// Filesystem and mount verification
// ---------------------------------------------------------------------

fn verify_mounts(document: &Value, expected: &InspectionExpectation<'_>) -> InspectionResult<()> {
    let volume_name = expected
        .plan
        .labels()
        .get("io.quantdesk.source.volume")
        .ok_or(InspectionError::InvalidBinding)?;

    let subpath = format!(
        "attempt-{}/workspace",
        expected.identity.attempt().attempt_id(),
    );

    // The requested mount configuration contains
    // exactly one named source volume.
    let mounts = document
        .pointer("/HostConfig/Mounts")
        .and_then(Value::as_array)
        .ok_or(InspectionError::PolicyMismatch("/HostConfig/Mounts"))?;

    let dependencies = expected.plan.dependencies();
    require(
        mounts.len() == 1 + (dependencies.is_some() as usize) + (expected.plan.has_datasets() as usize),
        "/HostConfig/Mounts",
    )?;

    let mount = mounts
        .iter()
        .find(|m| m.get("Target").and_then(Value::as_str) == Some(WORKSPACE_PATH))
        .ok_or(InspectionError::PolicyMismatch(
            "/HostConfig/Mounts workspace",
        ))?;

    exact(mount, "/Type", json!("volume"))?;

    exact(mount, "/Source", json!(volume_name))?;

    exact(mount, "/Target", json!(WORKSPACE_PATH))?;

    if expected.plan.native_workspace() { optional_default(mount, "/ReadOnly", &json!(false))?; } else { exact(mount, "/ReadOnly", json!(true))?; }

    exact(mount, "/VolumeOptions/NoCopy", json!(true))?;

    exact(mount, "/VolumeOptions/Subpath", json!(subpath))?;

    for path in [
        "/BindOptions",
        "/TmpfsOptions",
        "/ImageOptions",
        "/ClusterOptions",
        "/VolumeOptions/DriverConfig",
        "/VolumeOptions/Labels",
    ] {
        optional_empty(mount, path)?;
    }

    if let Some(dependencies) = dependencies {
        let mount = mounts
            .iter()
            .find(|m| m.get("Target").and_then(Value::as_str) == Some(DEPENDENCY_PATH))
            .ok_or(InspectionError::PolicyMismatch(
                "/HostConfig/Mounts environment",
            ))?;
        exact(mount, "/Type", json!("volume"))?;
        exact(mount, "/Source", json!(dependencies.volume()))?;
        exact(mount, "/ReadOnly", json!(true))?;
        exact(mount, "/VolumeOptions/NoCopy", json!(true))?;
        for path in [
            "/BindOptions",
            "/TmpfsOptions",
            "/ImageOptions",
            "/ClusterOptions",
            "/VolumeOptions/DriverConfig",
            "/VolumeOptions/Labels",
        ] {
            optional_empty(mount, path)?;
        }
        optional_default(mount, "/VolumeOptions/Subpath", &json!(""))?;
    }

    if expected.plan.has_datasets(){
        let mount=mounts.iter().find(|m|m.get("Target").and_then(Value::as_str)==Some("/datasets"))
            .ok_or(InspectionError::PolicyMismatch("/HostConfig/Mounts datasets"))?;
        exact(mount,"/Type",json!("volume"))?;
        exact(mount,"/Source",json!(volume_name))?;
        exact(mount,"/ReadOnly",json!(true))?;
        exact(mount,"/VolumeOptions/NoCopy",json!(true))?;
        exact(mount,"/VolumeOptions/Subpath",json!(format!("attempt-{}/datasets",expected.identity.attempt().attempt_id())))?;
        for path in ["/BindOptions","/TmpfsOptions","/ImageOptions","/ClusterOptions","/VolumeOptions/DriverConfig","/VolumeOptions/Labels"]{optional_empty(mount,path)?;}
    }

    // Compare exact sets of tmpfs options. Ordering
    // is irrelevant; duplicate options are invalid.
    let tmpfs = document
        .pointer("/HostConfig/Tmpfs")
        .and_then(Value::as_object)
        .ok_or(InspectionError::PolicyMismatch("/HostConfig/Tmpfs"))?;

    let definitions = expected.plan.tmpfs_definitions();
    require(tmpfs.len() == definitions.len(), "/HostConfig/Tmpfs")?;

    for &definition in definitions {
        let (target, options) = definition
            .split_once(':')
            .ok_or(InspectionError::InvalidBinding)?;

        let actual = tmpfs
            .get(target)
            .and_then(Value::as_str)
            .ok_or(InspectionError::PolicyMismatch("/HostConfig/Tmpfs"))?;

        require(
            option_set(actual)? == option_set(options)?,
            "/HostConfig/Tmpfs",
        )?;
    }

    // The daemon also reports its allocated mount
    // points. Require the source volume to appear
    // exactly once and reject unexpected mounts.
    let observed = document
        .pointer("/Mounts")
        .and_then(Value::as_array)
        .ok_or(InspectionError::PolicyMismatch("/Mounts"))?;

    let mut destinations = BTreeSet::new();

    for mount in observed {
        let destination = mount
            .get("Destination")
            .and_then(Value::as_str)
            .ok_or(InspectionError::InvalidResponse)?;

        require(
            destinations.insert(destination),
            "/Mounts duplicate destination",
        )?;

        match destination {
            WORKSPACE_PATH => {
                exact(mount, "/Type", json!("volume"))?;

                exact(mount, "/Name", json!(volume_name))?;

                exact(mount, "/Driver", json!("local"))?;

                exact(mount, "/RW", json!(expected.plan.native_workspace()))?;
            }

            "/datasets" if expected.plan.has_datasets()=>{
                exact(mount,"/Type",json!("volume"))?;
                exact(mount,"/Name",json!(volume_name))?;
                exact(mount,"/Driver",json!("local"))?;
                exact(mount,"/RW",json!(false))?;
            }
            DEPENDENCY_PATH if dependencies.is_some() => {
                let binding = dependencies.ok_or(InspectionError::InvalidBinding)?;
                exact(mount, "/Type", json!("volume"))?;
                exact(mount, "/Name", json!(binding.volume()))?;
                exact(mount, "/Driver", json!("local"))?;
                exact(mount, "/RW", json!(false))?;
            }

            // Some Docker versions expose tmpfs
            // mount entries here; others expose
            // them only through HostConfig.Tmpfs.
            other
                if definitions.iter().any(|definition| {
                    definition
                        .split_once(':')
                        .is_some_and(|(target, _)| target == other)
                }) =>
            {
                exact(mount, "/Type", json!("tmpfs"))?;
                exact(mount, "/RW", json!(other != "/dev/mqueue"))?;
            }

            _ => {
                return Err(InspectionError::PolicyMismatch(
                    "/Mounts unexpected destination",
                ));
            }
        }
    }

    require(
        destinations.contains(WORKSPACE_PATH)
            && (dependencies.is_none() || destinations.contains(DEPENDENCY_PATH))
            && (!expected.plan.has_datasets() || destinations.contains("/datasets")),
        "/Mounts missing workspace",
    )
}

// ---------------------------------------------------------------------
// Network isolation verification
// ---------------------------------------------------------------------

fn verify_network(document: &Value) -> InspectionResult<()> {
    let networks = document
        .pointer("/NetworkSettings/Networks")
        .and_then(Value::as_object)
        .ok_or(InspectionError::PolicyMismatch("/NetworkSettings/Networks"))?;

    // Before startup Docker may report an empty
    // network map or the configured none endpoint.
    require(
        networks.keys().all(|key| key == "none"),
        "/NetworkSettings/Networks",
    )?;

    optional_empty(document, "/NetworkSettings/Ports")
}

// ---------------------------------------------------------------------
// Environment and option validation
// ---------------------------------------------------------------------

pub(super) fn environment_map(variables: &[String]) -> InspectionResult<BTreeMap<&str, &str>> {
    let mut result = BTreeMap::new();

    for variable in variables {
        let (key, value) = variable
            .split_once('=')
            .ok_or(InspectionError::InvalidResponse)?;

        if key.is_empty()
            || key.contains('\0')
            || value.contains('\0')
            || result.insert(key, value).is_some()
        {
            return Err(InspectionError::InvalidResponse);
        }
    }

    Ok(result)
}

fn option_set(options: &str) -> InspectionResult<BTreeSet<&str>> {
    let mut result = BTreeSet::new();

    for option in options.split(',') {
        if option.is_empty() || !result.insert(option) {
            return Err(InspectionError::InvalidResponse);
        }
    }

    Ok(result)
}

// ---------------------------------------------------------------------
// Generic policy validation helpers
// ---------------------------------------------------------------------

pub(super) fn require_paths(
    document: &Value,
    path: &'static str,
    required: &[&str],
) -> InspectionResult<()> {
    let values = document
        .pointer(path)
        .and_then(Value::as_array)
        .ok_or(InspectionError::PolicyMismatch(path))?;

    require(
        values.iter().all(Value::is_string)
            && required
                .iter()
                .all(|required| values.iter().any(|value| value.as_str() == Some(*required))),
        path,
    )
}

pub(super) fn exact(document: &Value, path: &'static str, expected: Value) -> InspectionResult<()> {
    require(document.pointer(path) == Some(&expected), path)
}

pub(super) fn optional_default(
    document: &Value,
    path: &'static str,
    expected: &Value,
) -> InspectionResult<()> {
    require(
        document
            .pointer(path)
            .is_none_or(|value| value.is_null() || value == expected),
        path,
    )
}

pub(super) fn optional_empty(document: &Value, path: &'static str) -> InspectionResult<()> {
    require(
        document.pointer(path).is_none_or(|value| {
            value.is_null()
                || value.as_array().is_some_and(Vec::is_empty)
                || value.as_object().is_some_and(Map::is_empty)
        }),
        path,
    )
}

fn require(condition: bool, field: &'static str) -> InspectionResult<()> {
    if condition {
        Ok(())
    } else {
        Err(InspectionError::PolicyMismatch(field))
    }
}

fn require_binding(condition: bool) -> InspectionResult<()> {
    if condition {
        Ok(())
    } else {
        Err(InspectionError::InvalidBinding)
    }
}

fn check_deadline(deadline: Instant) -> InspectionResult<()> {
    if Instant::now() < deadline {
        Ok(())
    } else {
        Err(InspectionError::DeadlineExceeded)
    }
}

// ---------------------------------------------------------------------
// Strict bounded JSON parsing
// ---------------------------------------------------------------------

/// Strict JSON wrapper rejecting duplicate keys
/// at every nesting level, including keys inside
/// arbitrary label and configuration objects.
struct StrictValue(Value);

impl<'de> Deserialize<'de> for StrictValue {
    fn deserialize<D>(deserializer: D) -> Result<Self, D::Error>
    where
        D: Deserializer<'de>,
    {
        deserializer.deserialize_any(StrictVisitor)
    }
}

struct StrictVisitor;

impl<'de> Visitor<'de> for StrictVisitor {
    type Value = StrictValue;

    fn expecting(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        formatter.write_str("JSON without duplicate object properties")
    }

    fn visit_bool<E>(self, value: bool) -> Result<Self::Value, E>
    where
        E: de::Error,
    {
        Ok(StrictValue(Value::Bool(value)))
    }

    fn visit_i64<E>(self, value: i64) -> Result<Self::Value, E>
    where
        E: de::Error,
    {
        Ok(StrictValue(json!(value)))
    }

    fn visit_u64<E>(self, value: u64) -> Result<Self::Value, E>
    where
        E: de::Error,
    {
        Ok(StrictValue(json!(value)))
    }

    fn visit_f64<E>(self, value: f64) -> Result<Self::Value, E>
    where
        E: de::Error,
    {
        let number = Number::from_f64(value).ok_or_else(|| E::custom("Invalid JSON number"))?;

        Ok(StrictValue(Value::Number(number)))
    }

    fn visit_str<E>(self, value: &str) -> Result<Self::Value, E>
    where
        E: de::Error,
    {
        Ok(StrictValue(Value::String(value.to_owned())))
    }

    fn visit_string<E>(self, value: String) -> Result<Self::Value, E>
    where
        E: de::Error,
    {
        Ok(StrictValue(Value::String(value)))
    }

    fn visit_unit<E>(self) -> Result<Self::Value, E>
    where
        E: de::Error,
    {
        Ok(StrictValue(Value::Null))
    }

    fn visit_none<E>(self) -> Result<Self::Value, E>
    where
        E: de::Error,
    {
        Ok(StrictValue(Value::Null))
    }

    fn visit_seq<A>(self, mut sequence: A) -> Result<Self::Value, A::Error>
    where
        A: SeqAccess<'de>,
    {
        let mut values = Vec::new();

        while let Some(value) = sequence.next_element::<StrictValue>()? {
            values.push(value.0);
        }

        Ok(StrictValue(Value::Array(values)))
    }

    fn visit_map<A>(self, mut map: A) -> Result<Self::Value, A::Error>
    where
        A: MapAccess<'de>,
    {
        let mut values = Map::new();

        while let Some((key, value)) = map.next_entry::<String, StrictValue>()? {
            if values.insert(key, value.0).is_some() {
                return Err(de::Error::custom("Duplicate JSON property"));
            }
        }

        Ok(StrictValue(Value::Object(values)))
    }
}

pub(super) fn parse_document(bytes: &[u8]) -> InspectionResult<Value> {
    if bytes.is_empty() || bytes.len() > MAX_DOCKER_STDOUT_BYTES {
        return Err(InspectionError::InvalidResponse);
    }

    let document: StrictValue =
        serde_json::from_slice(bytes).map_err(|_| InspectionError::InvalidResponse)?;

    if !document.0.is_object() {
        return Err(InspectionError::InvalidResponse);
    }

    Ok(document.0)
}
// ---------------------------------------------------------------------
// Independent container removal verification
// ---------------------------------------------------------------------

/// Result of a strict Docker container listing.
///
/// This represents Docker daemon observation only.
/// It does not independently prove native cgroup cleanup.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ContainerPresence {
    Present,
    Absent,
}

fn valid_runtime_container_id(value: &str) -> bool {
    value.len() == 64
        && value
            .bytes()
            .all(|byte| byte.is_ascii_digit() || matches!(byte, b'a'..=b'f'))
}

/// Parses Docker's --quiet --no-trunc container listing.
///
/// Empty stdout means no matching containers.
///
/// Nonempty output must contain exactly one complete
/// lowercase Docker container ID per line.
fn parse_container_id_listing(bytes: &[u8]) -> InspectionResult<Vec<&str>> {
    if bytes.is_empty() {
        return Ok(Vec::new());
    }

    let document = std::str::from_utf8(bytes).map_err(|_| InspectionError::InvalidResponse)?;

    let identifiers: Vec<&str> = document.lines().collect();

    if identifiers.is_empty() {
        return Err(InspectionError::InvalidResponse);
    }

    for identifier in &identifiers {
        if !valid_runtime_container_id(identifier) {
            return Err(InspectionError::InvalidResponse);
        }
    }

    Ok(identifiers)
}

/// Verifies whether the original immutable container
/// appears in an independently obtained Docker listing.
///
/// A different ID is an identity conflict, never absence.
pub fn verify_container_absence_output(
    bytes: &[u8],
    expected_runtime_id: &str,
) -> InspectionResult<ContainerPresence> {
    if !valid_runtime_container_id(expected_runtime_id) {
        return Err(InspectionError::InvalidBinding);
    }

    let identifiers = parse_container_id_listing(bytes)?;

    match identifiers.as_slice() {
        [] => Ok(ContainerPresence::Absent),

        [observed] if *observed == expected_runtime_id => Ok(ContainerPresence::Present),

        [_] => Err(InspectionError::IdentityMismatch),

        _ => Err(InspectionError::IdentityMismatch),
    }
}

/// Verifies the acknowledgement returned by docker rm.
///
/// The acknowledgement must contain exactly the original
/// complete container ID. It is not absence evidence.
pub fn verify_container_removal_response(
    bytes: &[u8],
    expected_runtime_id: &str,
) -> InspectionResult<()> {
    if !valid_runtime_container_id(expected_runtime_id) {
        return Err(InspectionError::InvalidBinding);
    }

    let identifiers = parse_container_id_listing(bytes)?;

    match identifiers.as_slice() {
        [observed] if *observed == expected_runtime_id => Ok(()),

        [] => Err(InspectionError::InvalidResponse),

        [_] => Err(InspectionError::IdentityMismatch),

        _ => Err(InspectionError::IdentityMismatch),
    }
}

// ---------------------------------------------------------------------
// Phase 6.4E.1 — Independent process observation
// ---------------------------------------------------------------------

/// Observed process state, not proof of sandbox quiescence.
///
/// Timestamps are daemon-provided launch evidence.
/// They are never used to enforce execution deadlines.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ProcessObservation {
    NeverStarted,

    Running {
        pid: u32,
        started_at: String,
        /// Docker may report an OOM event before the main process exits.
        /// This is resource evidence, not proof of termination.
        oom_killed: bool,
    },

    Exited {
        exit_code: i32,
        oom_killed: bool,
        started_at: String,
    },
}

/// Independently validates container identity,
/// policy and process state.
///
/// The same immutable configuration checks apply
/// before, during and after the Python process
/// executes.
///
/// The attempt cgroup parent is verified on every
/// observation.
pub fn verify_container_observation(
    bytes: &[u8],
    expected: InspectionExpectation<'_>,
) -> InspectionResult<ProcessObservation> {
    let document = parse_document(bytes)?;

    verify_identity(&document, &expected)?;

    verify_process(&document, &expected)?;

    verify_host_configuration(&document, expected.plan.cgroup_plan().docker_parent())?;

    verify_mounts(&document, &expected)?;

    verify_network(&document)?;

    let status = document
        .pointer("/State/Status")
        .and_then(Value::as_str)
        .ok_or(InspectionError::InvalidResponse)?;

    if status == "created" {
        verify_state(&document)?;

        return Ok(ProcessObservation::NeverStarted);
    }

    exact(&document, "/RestartCount", json!(0))?;

    exact(&document, "/State/Error", json!(""))?;

    for path in ["/State/Paused", "/State/Restarting", "/State/Dead"] {
        exact(&document, path, json!(false))?;
    }

    optional_empty(&document, "/State/Health")?;

    let started_at = observed_timestamp(&document, "/State/StartedAt")?;

    let oom_killed = document
        .pointer("/State/OOMKilled")
        .and_then(Value::as_bool)
        .ok_or(InspectionError::InvalidResponse)?;

    match status {
        "running" => {
            exact(&document, "/State/Running", json!(true))?;

            exact(&document, "/State/ExitCode", json!(0))?;

            exact(&document, "/State/FinishedAt", json!(ZERO_TIMESTAMP))?;

            let pid = document
                .pointer("/State/Pid")
                .and_then(Value::as_u64)
                .filter(|pid| *pid > 0 && *pid <= i32::MAX as u64)
                .ok_or(InspectionError::PolicyMismatch("/State/Pid"))?;

            Ok(ProcessObservation::Running {
                pid: pid as u32,
                started_at,
                oom_killed,
            })
        }

        "exited" => {
            exact(&document, "/State/Running", json!(false))?;

            exact(&document, "/State/Pid", json!(0))?;

            observed_timestamp(&document, "/State/FinishedAt")?;

            let exit_code = document
                .pointer("/State/ExitCode")
                .and_then(Value::as_i64)
                .filter(|code| (0..=255).contains(code))
                .ok_or(InspectionError::PolicyMismatch("/State/ExitCode"))?;

            Ok(ProcessObservation::Exited {
                exit_code: exit_code as i32,
                oom_killed,
                started_at,
            })
        }

        _ => Err(InspectionError::PolicyMismatch("/State/Status")),
    }
}

// ---------------------------------------------------------------------
// Timestamp validation
// ---------------------------------------------------------------------

fn observed_timestamp(document: &Value, path: &'static str) -> InspectionResult<String> {
    let value = document
        .pointer(path)
        .and_then(Value::as_str)
        .ok_or(InspectionError::InvalidResponse)?;

    require(value != ZERO_TIMESTAMP && valid_utc_timestamp(value), path)?;

    Ok(value.to_owned())
}

/// Accepts Docker's UTC RFC3339-style representation,
/// including optional nanosecond precision.
pub(super) fn valid_utc_timestamp(value: &str) -> bool {
    let bytes = value.as_bytes();

    if !(20..=30).contains(&bytes.len()) || bytes.last() != Some(&b'Z') {
        return false;
    }

    for (index, byte) in bytes[..19].iter().enumerate() {
        let valid = match index {
            4 | 7 => *byte == b'-',
            10 => *byte == b'T',
            13 | 16 => *byte == b':',
            _ => byte.is_ascii_digit(),
        };

        if !valid {
            return false;
        }
    }

    if bytes.len() != 20
        && (bytes.len() < 22
            || bytes[19] != b'.'
            || !bytes[20..bytes.len() - 1].iter().all(u8::is_ascii_digit))
    {
        return false;
    }

    let two_digits = |index: usize| (bytes[index] - b'0') * 10 + bytes[index + 1] - b'0';

    let year = bytes[..4]
        .iter()
        .fold(0_u32, |year, byte| year * 10 + u32::from(*byte - b'0'));

    let month = two_digits(5);
    let day = two_digits(8);
    let hour = two_digits(11);
    let minute = two_digits(14);
    let second = two_digits(17);

    let leap_year =
        year.is_multiple_of(4) && (!year.is_multiple_of(100) || year.is_multiple_of(400));

    let max_day = match month {
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        4 | 6 | 9 | 11 => 30,
        2 if leap_year => 29,
        2 => 28,
        _ => return false,
    };

    year > 0 && (1..=max_day).contains(&day) && hour <= 23 && minute <= 59 && second <= 59
}

/// Existing direct-reference verification path.
///
/// A gated receipt must not be passed to the
/// legacy direct execution startup implementation.
pub(super) async fn verify_unstarted_configuration(
    transport: &DockerTransport,
    lifecycle: &SandboxLifecycle,
    request: &VerificationRequest<'_>,
    deadline: Instant,
) -> InspectionResult<VerifiedImage> {
    verify_unstarted_configuration_for_mode(
        transport,
        lifecycle,
        request,
        ContainerLaunchMode::DirectScript,
        deadline,
    )
    .await
}

// ---------------------------------------------------------------------
// Phase 6.4F.2C.1 — Cgroup parent regression tests
// ---------------------------------------------------------------------

#[cfg(test)]
mod cgroup_parent_tests {
    use super::*;

    const PARENT: &str =
        "/quantdesk/m05/0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    fn verify_parent_document(bytes: &[u8], expected_parent: &str) -> InspectionResult<()> {
        let document = parse_document(bytes)?;

        verify_expected_cgroup_parent(&document, expected_parent)
    }

    #[test]
    fn accepts_exact_parent_configuration() {
        let document = json!({
            "HostConfig": {
                "CgroupParent": PARENT
            }
        });

        let bytes = serde_json::to_vec(&document).unwrap();

        assert_eq!(verify_parent_document(&bytes, PARENT,), Ok(()),);
    }

    #[test]
    fn rejects_parent_substitution() {
        let wrong_child = format!("{PARENT}/child");

        let trailing_slash = format!("{PARENT}/");

        for incorrect in [
            "",
            "/",
            "/docker",
            "/quantdesk/m05/other",
            wrong_child.as_str(),
            trailing_slash.as_str(),
        ] {
            let document = json!({
                "HostConfig": {
                    "CgroupParent": incorrect
                }
            });

            let bytes = serde_json::to_vec(&document).unwrap();

            assert_eq!(
                verify_parent_document(&bytes, PARENT,),
                Err(InspectionError::PolicyMismatch("HostConfig.CgroupParent")),
            );
        }
    }

    #[test]
    fn rejects_missing_and_invalid_parent_properties() {
        for document in [
            json!({}),
            json!({
                "HostConfig": {}
            }),
            json!({
                "HostConfig": {
                    "CgroupParent": null
                }
            }),
            json!({
                "HostConfig": {
                    "CgroupParent": 123
                }
            }),
            json!({
                "HostConfig": {
                    "CgroupParent": [PARENT]
                }
            }),
            json!({
                "HostConfig": {
                    "CgroupParent": true
                }
            }),
            json!({
                "HostConfig": {
                    "CgroupParent": {}
                }
            }),
        ] {
            let bytes = serde_json::to_vec(&document).unwrap();

            assert_eq!(
                verify_parent_document(&bytes, PARENT,),
                Err(InspectionError::PolicyMismatch("HostConfig.CgroupParent")),
            );
        }
    }

    #[test]
    fn rejects_malformed_parent_document() {
        assert_eq!(
            verify_parent_document(b"{invalid", PARENT,),
            Err(InspectionError::InvalidResponse),
        );
    }

    #[test]
    fn rejects_duplicate_parent_properties() {
        let document = format!(
            r#"{{
                "HostConfig": {{
                    "CgroupParent": "/unrelated",
                    "CgroupParent": "{PARENT}"
                }}
            }}"#
        );

        assert_eq!(
            verify_parent_document(document.as_bytes(), PARENT,),
            Err(InspectionError::InvalidResponse),
        );
    }

    #[test]
    fn rejects_duplicate_host_configuration() {
        let document = format!(
            r#"{{
                "HostConfig": {{
                    "CgroupParent": "/unrelated"
                }},
                "HostConfig": {{
                    "CgroupParent": "{PARENT}"
                }}
            }}"#
        );

        assert_eq!(
            verify_parent_document(document.as_bytes(), PARENT,),
            Err(InspectionError::InvalidResponse),
        );
    }

    #[test]
    fn rejects_empty_expected_parent() {
        let document = json!({
            "HostConfig": {
                "CgroupParent": ""
            }
        });

        let bytes = serde_json::to_vec(&document).unwrap();

        assert_eq!(
            verify_parent_document(&bytes, "",),
            Err(InspectionError::InvalidBinding),
        );
    }
    #[cfg(test)]
    mod removal_verification_tests {
        use super::*;

        const EXPECTED_ID: &str =
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        const OTHER_ID: &str = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        #[test]
        fn accepts_empty_listing_as_absence() {
            assert_eq!(
                verify_container_absence_output(b"", EXPECTED_ID),
                Ok(ContainerPresence::Absent),
            );
        }

        #[test]
        fn recognizes_exact_original_container() {
            let output = format!("{EXPECTED_ID}\n");

            assert_eq!(
                verify_container_absence_output(output.as_bytes(), EXPECTED_ID,),
                Ok(ContainerPresence::Present),
            );
        }

        #[test]
        fn accepts_crlf_listing() {
            let output = format!("{EXPECTED_ID}\r\n");

            assert_eq!(
                verify_container_absence_output(output.as_bytes(), EXPECTED_ID,),
                Ok(ContainerPresence::Present),
            );
        }

        #[test]
        fn rejects_container_id_substitution() {
            let output = format!("{OTHER_ID}\n");

            assert_eq!(
                verify_container_absence_output(output.as_bytes(), EXPECTED_ID,),
                Err(InspectionError::IdentityMismatch),
            );
        }

        #[test]
        fn rejects_truncated_container_id() {
            assert_eq!(
                verify_container_absence_output(b"0123456789abcdef\n", EXPECTED_ID,),
                Err(InspectionError::InvalidResponse),
            );
        }

        #[test]
        fn rejects_multiple_container_ids() {
            let output = format!("{EXPECTED_ID}\n{EXPECTED_ID}\n");

            assert_eq!(
                verify_container_absence_output(output.as_bytes(), EXPECTED_ID,),
                Err(InspectionError::IdentityMismatch),
            );
        }

        #[test]
        fn rejects_blank_listing_lines() {
            assert_eq!(
                verify_container_absence_output(b"\n", EXPECTED_ID,),
                Err(InspectionError::InvalidResponse),
            );
        }

        #[test]
        fn requires_exact_removal_acknowledgement() {
            let output = format!("{EXPECTED_ID}\n");

            assert_eq!(
                verify_container_removal_response(output.as_bytes(), EXPECTED_ID,),
                Ok(()),
            );
        }

        #[test]
        fn rejects_removal_acknowledgement_substitution() {
            let output = format!("{OTHER_ID}\n");

            assert_eq!(
                verify_container_removal_response(output.as_bytes(), EXPECTED_ID,),
                Err(InspectionError::IdentityMismatch),
            );
        }

        #[test]
        fn rejects_empty_removal_acknowledgement() {
            assert_eq!(
                verify_container_removal_response(b"", EXPECTED_ID,),
                Err(InspectionError::InvalidResponse),
            );
        }
    }
}
