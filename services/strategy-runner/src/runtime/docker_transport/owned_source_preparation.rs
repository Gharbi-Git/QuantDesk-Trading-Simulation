//! M05 owned source volume preparation.
//!
//! Implements one-use trusted source provisioning.
//!
//! The caller must retain exclusive authority over
//! the fenced attempt and its Docker resources.
//!
//! No researcher-controlled Docker command is accepted.
//! No automatic mutation retry or Drop cleanup occurs.
//!
//! An uncertain operation retains its deterministic
//! resource names and any observed container IDs.
//!
//! Durable ownership, crash recovery and independent
//! watchdog enforcement are separate responsibilities.

use std::collections::BTreeMap;
use std::error::Error;
use std::fmt;
use std::time::Instant;

use serde_json::{Value, json};

use super::{
    CapturedOutput, DockerTransport, MAX_DOCKER_STDERR_BYTES, MAX_DOCKER_STDOUT_BYTES,
    TransportError,
};

use crate::runtime::docker_engine::{EngineError, verify_engine};

use crate::runtime::docker_inspection::{
    InspectionError, environment_map, exact, optional_default, optional_empty, parse_document,
    require_paths,
};

use crate::runtime::docker_source::{
    SourceBindingError, SourceVolumePlan, TrustedStagingReceipt, verify_source_volume_metadata,
};

use crate::runtime::source_archive::{ArchiveMetadata, validate_source_archive};

use crate::runtime::source_provisioning_input::{write_source_input,write_market_source_input};

use crate::runtime::validated_workspace::validate_workspace_paths;

use crate::runtime::workspace_manifest::validate_workspace_hierarchy;

const HELPER_EXECUTABLE: &str = "/usr/local/bin/source-provisioner";

const HELPER_HOSTNAME: &str = "quantdesk-source-helper";

const HELPER_MEMORY_BYTES: u64 = 256 * 1024 * 1024;

const HELPER_OUTPUT_BYTES: usize = 16 * 1024;

const ZERO_TIMESTAMP: &str = "0001-01-01T00:00:00Z";

type PreparationResult<T> = Result<T, SourcePreparationError>;

// ---------------------------------------------------------
// Preparation state and errors
// ---------------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SourcePreparationPhase {
    Reserved,

    RejectedBeforeMutation,

    ReconciliationRequired,

    Prepared,
}

#[derive(Debug)]
pub enum SourcePreparationError {
    AlreadyInvoked,

    InvalidInput,

    InvalidEvidence(&'static str),

    Engine(EngineError),

    Transport(TransportError),

    Source(SourceBindingError),

    Inspection(InspectionError),
}

impl fmt::Display for SourcePreparationError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Source preparation failed: {self:?}")
    }
}

impl Error for SourcePreparationError {}

impl From<EngineError> for SourcePreparationError {
    fn from(error: EngineError) -> Self {
        Self::Engine(error)
    }
}

impl From<TransportError> for SourcePreparationError {
    fn from(error: TransportError) -> Self {
        Self::Transport(error)
    }
}

impl From<SourceBindingError> for SourcePreparationError {
    fn from(error: SourceBindingError) -> Self {
        Self::Source(error)
    }
}

impl From<InspectionError> for SourcePreparationError {
    fn from(error: InspectionError) -> Self {
        Self::Inspection(error)
    }
}

fn require(condition: bool, reason: &'static str) -> PreparationResult<()> {
    if condition {
        Ok(())
    } else {
        Err(SourcePreparationError::InvalidEvidence(reason))
    }
}

fn valid_hex_id(value: &str) -> bool {
    value.len() == 64
        && value
            .bytes()
            .all(|byte| byte.is_ascii_digit() || matches!(byte, b'a'..=b'f'))
}

fn valid_image_id(value: &str) -> bool {
    value.strip_prefix("sha256:").is_some_and(valid_hex_id)
}

// ---------------------------------------------------------
// Immutable helper configuration
// ---------------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum HelperMode {
    Stage,

    Verify,
    Keeper,
}

impl HelperMode {
    fn argument(self) -> &'static str {
        match self {
            Self::Stage => "stage",

            Self::Verify => "verify",
            Self::Keeper => "keeper",
        }
    }

    fn marker(self) -> &'static str {
        match self {
            Self::Stage => "M05_SOURCE_VOLUME_POPULATED_OK",

            Self::Verify => "M05_SOURCE_VOLUME_VERIFIED_OK",
            Self::Keeper => "M05_NATIVE_WORKSPACE_KEEPER",
        }
    }

    fn executable(self) -> &'static str { if self == Self::Keeper { "/bin/sleep" } else { HELPER_EXECUTABLE } }

    fn read_only(self) -> bool {
        self == Self::Verify
    }
}

pub(super) fn helper_name(plan: &SourceVolumePlan, mode: HelperMode) -> String {
    format!("{}-{}", plan.name(), mode.argument(),)
}

fn source_labels(plan: &SourceVolumePlan) -> PreparationResult<BTreeMap<String, String>> {
    serde_json::to_value(plan.labels())
        .and_then(serde_json::from_value)
        .map_err(|_| SourcePreparationError::InvalidInput)
}

pub(super) fn helper_labels(
    plan: &SourceVolumePlan,
    mode: HelperMode,
) -> PreparationResult<BTreeMap<String, String>> {
    let mut labels = source_labels(plan)?;

    labels.insert(
        "io.quantdesk.purpose".to_owned(),
        "m05-source-helper".to_owned(),
    );

    labels.insert(
        "io.quantdesk.source.volume".to_owned(),
        plan.name().to_owned(),
    );

    labels.insert(
        "io.quantdesk.provisioner.mode".to_owned(),
        mode.argument().to_owned(),
    );

    Ok(labels)
}

fn helper_arguments(plan: &SourceVolumePlan, mode: HelperMode) -> Vec<String> {
    if mode == HelperMode::Keeper { return vec!["infinity".to_owned()]; }
    vec![
        mode.argument().to_owned(),
        plan.engine_id().to_owned(),
        plan.attempt().execution_id().to_owned(),
        plan.attempt().attempt_id().to_owned(),
        plan.attempt().worker_id().to_owned(),
        plan.attempt().fence_generation().to_string(),
        plan.archive_digest().to_owned(),
        plan.entry_point_file_id().to_owned(),
        plan.entry_point_path().to_owned(),
        "--stdin".to_owned(),
    ]
}

fn strings(arguments: &[&str]) -> Vec<String> {
    arguments.iter().map(|value| (*value).to_owned()).collect()
}

pub(super) fn create_helper_arguments(
    plan: &SourceVolumePlan,
    image_id: &str,
    mode: HelperMode,
) -> PreparationResult<Vec<String>> {
    let mut arguments = strings(&[
        "container",
        "create",
        "--pull=never",
        "--interactive",
        "--attach=stdin",
        "--attach=stdout",
        "--attach=stderr",
        "--restart=no",
        "--runtime=runc",
        "--network=none",
        "--ipc=private",
        "--cgroupns=private",
        "--read-only",
        "--privileged=false",
        "--init=false",
        "--cap-drop=ALL",
        "--security-opt=no-new-privileges=true",
        "--no-healthcheck",
        "--log-driver=none",
        "--user=65532:65532",
        "--workdir=/input",
        "--hostname=quantdesk-source-helper",
        "--cpus=1",
        "--memory=256m",
        "--memory-swap=256m",
        "--pids-limit=16",
        "--shm-size=64m",
        "--stop-signal=SIGTERM",
        "--stop-timeout=2",
    ]);

    arguments.push("--name".to_owned());

    arguments.push(helper_name(plan, mode));

    let mut mount = format!("type=volume,source={},target=/staging", plan.name(),);

    // Only the first staging helper permits
    // Docker's fresh-volume initialization.
    if mode.read_only() {
        mount.push_str(",readonly,volume-nocopy");
    } else if mode == HelperMode::Keeper {
        mount.push_str(",volume-nocopy");
    }

    arguments.push("--mount".to_owned());

    arguments.push(mount);

    for (key, value) in helper_labels(plan, mode)? {
        arguments.push("--label".to_owned());

        arguments.push(format!("{key}={value}"));
    }

    arguments.push("--entrypoint".to_owned());

    arguments.push(mode.executable().to_owned());

    arguments.push(image_id.to_owned());

    arguments.extend(helper_arguments(plan, mode));

    Ok(arguments)
}

// ---------------------------------------------------------
// Restricted internal Docker transport
// ---------------------------------------------------------

pub(super) async fn call(
    transport: &DockerTransport,
    arguments: &[String],
    input: Option<&[u8]>,
    deadline: Instant,
) -> PreparationResult<CapturedOutput> {
    transport.validate_configuration()?;

    let mut command = transport.base_command();

    command.args(arguments);

    let stdout_limit = if input.is_some() {
        HELPER_OUTPUT_BYTES
    } else {
        MAX_DOCKER_STDOUT_BYTES
    };

    // Allocating or launching helpers requires computation admission; inspection
    // and removal retain independent ownership authority after a stop.
    let computation = matches!(
        arguments.get(1).map(String::as_str),
        Some("create" | "start")
    ) || arguments
        .first()
        .is_some_and(|a| a == "create" || a == "run");
    let output = transport
        .run_scoped(
            command,
            input,
            deadline,
            stdout_limit,
            MAX_DOCKER_STDERR_BYTES,
            computation,
        )
        .await?;

    require(
        output.stderr().is_empty(),
        "Unexpected Docker or helper diagnostics.",
    )?;

    Ok(output)
}

async fn keeper_exec(transport: &DockerTransport, id: &str, args: &[&str], limit: usize, computation: bool, deadline: Instant) -> PreparationResult<CapturedOutput> {
    require(valid_hex_id(id), "Invalid native keeper identity.")?;
    transport.validate_configuration()?;
    let mut command = transport.base_command();
    command.args(["container", "exec", id]).args(args);
    let output = transport.run_scoped(command, None, deadline, limit, MAX_DOCKER_STDERR_BYTES, computation).await?;
    require(output.stderr().is_empty(), "Native workspace capture/helper failed.")?;
    Ok(output)
}

fn text(output: &CapturedOutput) -> PreparationResult<&str> {
    std::str::from_utf8(output.stdout())
        .map_err(|_| SourcePreparationError::InvalidEvidence("Invalid UTF-8 Docker response."))
}

async fn verify_volume(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    deadline: Instant,
) -> PreparationResult<()> {
    let output = transport.inspect_source_volume(plan, deadline).await?;

    require(
        output.stderr().is_empty(),
        "Unexpected volume inspection diagnostics.",
    )?;

    verify_source_volume_metadata(output.stdout(), plan)?;

    Ok(())
}

async fn require_volume_absent(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    deadline: Instant,
) -> PreparationResult<()> {
    let filter = format!("name={}", plan.name(),);

    let output = call(
        transport,
        &strings(&["volume", "ls", "--filter", &filter, "--format", "{{.Name}}"]),
        None,
        deadline,
    )
    .await?;

    require(
        output.stdout().is_empty(),
        "Existing source volume must not be adopted.",
    )
}

pub(super) async fn create_volume(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    deadline: Instant,
) -> PreparationResult<()> {
    let mut arguments = strings(&["volume", "create", "--driver", "local"]);

    for (key, value) in plan.volume_options() {
        arguments.push("--opt".to_owned());
        arguments.push(format!("{key}={}", value.as_str().ok_or(SourcePreparationError::InvalidInput)?));
    }

    for (key, value) in source_labels(plan)? {
        arguments.push("--label".to_owned());

        arguments.push(format!("{key}={value}"));
    }

    arguments.push(plan.name().to_owned());

    let output = call(transport, &arguments, None, deadline).await?;

    require(
        text(&output)? == format!("{}\n", plan.name()),
        "Unexpected volume creation acknowledgement.",
    )
}

async fn require_container_listing(
    transport: &DockerTransport,
    filters: &[String],
    expected_id: Option<&str>,
    deadline: Instant,
) -> PreparationResult<()> {
    let mut arguments = strings(&["container", "ls", "--all", "--no-trunc", "--quiet"]);

    for filter in filters {
        arguments.push("--filter".to_owned());

        arguments.push(filter.clone());
    }

    let output = call(transport, &arguments, None, deadline).await?;

    let expected = expected_id.map(|id| format!("{id}\n")).unwrap_or_default();

    require(
        text(&output)? == expected,
        "Unexpected container presence or identity.",
    )
}

async fn require_volume_consumers(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    expected_id: Option<&str>,
    deadline: Instant,
) -> PreparationResult<()> {
    require_container_listing(
        transport,
        &[format!("volume={}", plan.name(),)],
        expected_id,
        deadline,
    )
    .await
}

async fn require_helper_listings(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    mode: HelperMode,
    expected_id: Option<&str>,
    deadline: Instant,
) -> PreparationResult<()> {
    require_container_listing(
        transport,
        &[format!("name={}", helper_name(plan, mode),)],
        expected_id,
        deadline,
    )
    .await?;

    let filters = helper_labels(plan, mode)?
        .into_iter()
        .map(|(key, value)| format!("label={key}={value}"))
        .collect::<Vec<_>>();

    require_container_listing(transport, &filters, expected_id, deadline).await
}

pub(super) async fn inspect_helper(
    transport: &DockerTransport,
    id: &str,
    deadline: Instant,
) -> PreparationResult<Value> {
    require(valid_hex_id(id), "Invalid retained helper ID.")?;

    let output = call(
        transport,
        &strings(&["container", "inspect", "--format", "{{json .}}", id]),
        None,
        deadline,
    )
    .await?;

    Ok(parse_document(output.stdout())?)
}

// ---------------------------------------------------------
// Approved provisioner image
// ---------------------------------------------------------

pub(super) struct ApprovedHelperImage {
    id: String,

    environment: Vec<String>,

    labels: BTreeMap<String, String>,
}

pub(super) async fn verify_helper_image(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    image_id: &str,
    deadline: Instant,
) -> PreparationResult<ApprovedHelperImage> {
    require(
        valid_image_id(image_id),
        "Expected an approved immutable image ID.",
    )?;

    let engine = verify_engine(transport, plan.engine_id(), deadline).await?;

    let output = call(
        transport,
        &strings(&["image", "inspect", "--format", "{{json .}}", image_id]),
        None,
        deadline,
    )
    .await?;

    let document = parse_document(output.stdout())?;

    exact(&document, "/Id", json!(image_id))?;

    exact(&document, "/Os", json!("linux"))?;

    exact(
        &document,
        "/Architecture",
        json!(engine.architecture().as_str()),
    )?;

    exact(&document, "/Config/User", json!("65532:65532"))?;

    exact(&document, "/Config/WorkingDir", json!("/input"))?;

    exact(&document, "/Config/Entrypoint", json!([HELPER_EXECUTABLE]))?;

    for path in [
        "/Config/Cmd",
        "/Config/Volumes",
        "/Config/ExposedPorts",
        "/Config/OnBuild",
        "/Config/Shell",
    ] {
        optional_empty(&document, path)?;
    }

    let environment: Vec<String> = serde_json::from_value(document["Config"]["Env"].clone())
        .map_err(|_| {
            SourcePreparationError::InvalidEvidence("Invalid provisioner image environment.")
        })?;

    // Reject duplicate or malformed environment
    // variable declarations.
    environment_map(&environment)?;

    let labels = if document["Config"]["Labels"].is_null() {
        BTreeMap::new()
    } else {
        serde_json::from_value(document["Config"]["Labels"].clone()).map_err(|_| {
            SourcePreparationError::InvalidEvidence("Invalid provisioner image labels.")
        })?
    };

    Ok(ApprovedHelperImage {
        id: image_id.to_owned(),

        environment,

        labels,
    })
}

// ---------------------------------------------------------
// Independent helper policy inspection
// ---------------------------------------------------------

fn verify_helper_configuration(
    document: &Value,
    plan: &SourceVolumePlan,
    image: &ApprovedHelperImage,
    mode: HelperMode,
    id: &str,
    exited: bool,
) -> PreparationResult<()> {
    verify_helper_static_configuration(document, plan, image, mode, id)?;
    verify_helper_state(document, exited)
}

pub(super) fn verify_helper_static_configuration(
    document: &Value,
    plan: &SourceVolumePlan,
    image: &ApprovedHelperImage,
    mode: HelperMode,
    id: &str,
) -> PreparationResult<()> {
    let arguments = helper_arguments(plan, mode);

    let mut labels = image.labels.clone();

    labels.extend(helper_labels(plan, mode)?);

    let expected = [
        ("/Id", json!(id)),
        ("/Name", json!(format!("/{}", helper_name(plan, mode),))),
        ("/Image", json!(image.id)),
        ("/Config/Image", json!(image.id)),
        ("/Path", json!(mode.executable())),
        ("/Args", json!(arguments)),
        ("/Config/Entrypoint", json!([mode.executable()])),
        ("/Config/Cmd", json!(arguments)),
        ("/Config/User", json!("65532:65532")),
        ("/Config/WorkingDir", json!("/input")),
        ("/Config/Hostname", json!(HELPER_HOSTNAME)),
        ("/Config/Labels", json!(labels)),
        ("/Config/Tty", json!(false)),
        ("/Config/OpenStdin", json!(true)),
        ("/Config/AttachStdin", json!(true)),
        ("/Config/AttachStdout", json!(true)),
        ("/Config/AttachStderr", json!(true)),
        ("/Config/Healthcheck/Test", json!(["NONE"])),
        ("/Config/StopSignal", json!("SIGTERM")),
        ("/Config/StopTimeout", json!(2)),
        ("/HostConfig/Runtime", json!("runc")),
        ("/HostConfig/ReadonlyRootfs", json!(true)),
        ("/HostConfig/Privileged", json!(false)),
        ("/HostConfig/NetworkMode", json!("none")),
        ("/HostConfig/IpcMode", json!("private")),
        ("/HostConfig/CgroupnsMode", json!("private")),
        ("/HostConfig/CapDrop", json!(["ALL"])),
        ("/HostConfig/Memory", json!(HELPER_MEMORY_BYTES)),
        ("/HostConfig/MemorySwap", json!(HELPER_MEMORY_BYTES)),
        ("/HostConfig/NanoCpus", json!(1_000_000_000_u64)),
        ("/HostConfig/PidsLimit", json!(16)),
        ("/HostConfig/ShmSize", json!(64 * 1024 * 1024)),
        ("/HostConfig/RestartPolicy/Name", json!("no")),
        ("/HostConfig/RestartPolicy/MaximumRetryCount", json!(0)),
        ("/HostConfig/LogConfig/Type", json!("none")),
        ("/HostConfig/AutoRemove", json!(false)),
        ("/HostConfig/PublishAllPorts", json!(false)),
        ("/RestartCount", json!(0)),
    ];

    for (path, value) in expected {
        exact(document, path, value)?;
    }

    for path in [
        "/Config/Volumes",
        "/Config/ExposedPorts",
        "/Config/OnBuild",
        "/Config/Shell",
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
        "/HostConfig/Tmpfs",
        "/HostConfig/LogConfig/Config",
    ] {
        optional_empty(document, path)?;
    }

    for path in [
        "/HostConfig/PidMode",
        "/HostConfig/UTSMode",
        "/HostConfig/UsernsMode",
        "/HostConfig/Cgroup",
        "/HostConfig/CgroupParent",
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

    let security = document
        .pointer("/HostConfig/SecurityOpt")
        .and_then(Value::as_array)
        .ok_or(SourcePreparationError::InvalidEvidence(
            "Missing helper security options.",
        ))?;

    require(
        security.len() == 1
            && matches!(
                security[0].as_str(),
                Some("no-new-privileges" | "no-new-privileges=true" | "no-new-privileges:true")
            ),
        "Unexpected helper security options.",
    )?;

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
    )?;

    // Independently verify the inherited image
    // environment and reject additional variables.
    let actual_environment: Vec<String> = serde_json::from_value(document["Config"]["Env"].clone())
        .map_err(|_| SourcePreparationError::InvalidEvidence("Invalid helper environment."))?;

    let mut actual = environment_map(&actual_environment)?;

    let expected = environment_map(&image.environment)?;

    if !expected.contains_key("HOSTNAME") && actual.get("HOSTNAME") == Some(&HELPER_HOSTNAME) {
        actual.remove("HOSTNAME");
    }

    require(actual == expected, "Helper environment differs.")?;

    verify_helper_mount(document, plan, mode)?;

    Ok(())
}

fn verify_helper_mount(
    document: &Value,
    plan: &SourceVolumePlan,
    mode: HelperMode,
) -> PreparationResult<()> {
    let mounts = document
        .pointer("/HostConfig/Mounts")
        .and_then(Value::as_array)
        .ok_or(SourcePreparationError::InvalidEvidence(
            "Missing requested helper mounts.",
        ))?;

    require(
        mounts.len() == 1,
        "Expected exactly one requested helper mount.",
    )?;

    let mount = &mounts[0];

    exact(mount, "/Type", json!("volume"))?;

    exact(mount, "/Source", json!(plan.name()))?;

    exact(mount, "/Target", json!("/staging"))?;

    if mode.read_only() {
        exact(mount, "/ReadOnly", json!(true))?;

        exact(mount, "/VolumeOptions/NoCopy", json!(true))?;
    } else {
        optional_default(mount, "/ReadOnly", &json!(false))?;

        if mode == HelperMode::Keeper { exact(mount, "/VolumeOptions/NoCopy", json!(true))?; } else { optional_default(mount, "/VolumeOptions/NoCopy", &json!(false))?; }
    }

    optional_default(mount, "/VolumeOptions/Subpath", &json!(""))?;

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

    let observed = document
        .pointer("/Mounts")
        .and_then(Value::as_array)
        .ok_or(SourcePreparationError::InvalidEvidence(
            "Missing observed helper mounts.",
        ))?;

    require(observed.len() == 1, "Unexpected allocated helper mounts.")?;

    let mount = &observed[0];

    exact(mount, "/Type", json!("volume"))?;

    exact(mount, "/Name", json!(plan.name()))?;

    exact(mount, "/Driver", json!("local"))?;

    exact(mount, "/Destination", json!("/staging"))?;

    exact(mount, "/RW", json!(!mode.read_only()))?;

    Ok(())
}

fn verify_helper_state(document: &Value, exited: bool) -> PreparationResult<()> {
    exact(
        document,
        "/State/Status",
        json!(if exited { "exited" } else { "created" }),
    )?;

    exact(document, "/State/Pid", json!(0))?;

    exact(document, "/State/ExitCode", json!(0))?;

    exact(document, "/State/Error", json!(""))?;

    for path in [
        "/State/Running",
        "/State/Paused",
        "/State/Restarting",
        "/State/OOMKilled",
        "/State/Dead",
    ] {
        exact(document, path, json!(false))?;
    }

    for path in ["/State/StartedAt", "/State/FinishedAt"] {
        if exited {
            require(
                document
                    .pointer(path)
                    .and_then(Value::as_str)
                    .is_some_and(|value| !value.is_empty() && value != ZERO_TIMESTAMP),
                "Missing helper execution timestamps.",
            )?;
        } else {
            exact(document, path, json!(ZERO_TIMESTAMP))?;
        }
    }

    optional_empty(document, "/State/Health")?;

    Ok(())
}

// ---------------------------------------------------------
// Completion document verification
// ---------------------------------------------------------

fn verify_completion(
    output: &CapturedOutput,
    plan: &SourceVolumePlan,
    mode: HelperMode,
) -> PreparationResult<()> {
    let mut lines = text(output)?.lines();

    let document = lines.next().ok_or(SourcePreparationError::InvalidEvidence(
        "Missing source helper document.",
    ))?;

    let observed = parse_document(document.as_bytes())?;

    let expected = json!({
        "volumeName": plan.name(),
        "workspaceSubpath": plan.subpath(),
        "archiveDigest": plan.archive_digest(),
        "labels": plan.labels(),
    });

    require(observed == expected, "Helper source document differs.")?;

    require(
        lines.next() == Some(mode.marker()) && lines.next().is_none(),
        "Unexpected helper completion marker.",
    )
}

// ---------------------------------------------------------
// One-use source preparation owner
// ---------------------------------------------------------

#[derive(Debug)]
pub struct OwnedSourcePreparation {
    plan: SourceVolumePlan,

    approved_image_id: String,

    phase: SourcePreparationPhase,

    last_operation: &'static str,

    staging_helper_id: Option<String>,
    keeper_id: Option<String>,

    verification_helper_id: Option<String>,

    staging_helper_removed: bool,

    verification_helper_removed: bool,

    receipt: Option<TrustedStagingReceipt>,
}

impl OwnedSourcePreparation {
    pub fn new(plan: SourceVolumePlan, approved_image_id: &str) -> PreparationResult<Self> {
        if !valid_image_id(approved_image_id) {
            return Err(SourcePreparationError::InvalidInput);
        }

        Ok(Self {
            plan,

            approved_image_id: approved_image_id.to_owned(),

            phase: SourcePreparationPhase::Reserved,

            last_operation: "reserved",

            staging_helper_id: None,
            keeper_id: None,

            verification_helper_id: None,

            staging_helper_removed: false,

            verification_helper_removed: false,

            receipt: None,
        })
    }

    pub fn plan(&self) -> &SourceVolumePlan {
        &self.plan
    }

    pub fn phase(&self) -> SourcePreparationPhase {
        self.phase
    }

    pub fn last_operation(&self) -> &'static str {
        self.last_operation
    }

    pub fn staging_helper_id(&self) -> Option<&str> {
        self.staging_helper_id.as_deref()
    }

    pub fn verification_helper_id(&self) -> Option<&str> {
        self.verification_helper_id.as_deref()
    }

    pub fn staging_helper_name(&self) -> String {
        helper_name(&self.plan, HelperMode::Stage)
    }

    pub fn verification_helper_name(&self) -> String {
        helper_name(&self.plan, HelperMode::Verify)
    }

    pub fn staging_helper_removed(&self) -> bool {
        self.staging_helper_removed
    }

    pub fn verification_helper_removed(&self) -> bool {
        self.verification_helper_removed
    }

    pub fn receipt(&self) -> Option<&TrustedStagingReceipt> {
        self.receipt.as_ref()
    }

    pub fn requires_reconciliation(&self) -> bool {
        self.phase == SourcePreparationPhase::ReconciliationRequired
    }

    /// Performs source preparation once.
    ///
    /// The owner must be retained after any failure.
    ///
    /// If the future is abandoned after mutation
    /// intent, its state remains reconciliation-required.
    ///
    /// This is not a durable cancellation or crash
    /// recovery mechanism.
    pub async fn prepare(
        &mut self,
        transport: &DockerTransport,
        metadata_bytes: &[u8],
        archive_bytes: &[u8],
        deadline: Instant,
    ) -> PreparationResult<()> {
        self.prepare_market(transport,metadata_bytes,archive_bytes,&[],deadline).await
    }

    pub async fn prepare_market(&mut self,transport:&DockerTransport,metadata_bytes:&[u8],archive_bytes:&[u8],
        datasets:&[crate::runtime::market_datasets::Input],deadline:Instant)->PreparationResult<()>{
        if self.phase != SourcePreparationPhase::Reserved {
            return Err(SourcePreparationError::AlreadyInvoked);
        }

        // Consume the one-use preparation authority
        // even if preflight validation fails.
        self.phase = SourcePreparationPhase::RejectedBeforeMutation;

        self.last_operation = "validate-source-input";

        let mut frame = Vec::new();

        if let Some(digest)=self.plan.dataset_digest(){
            if crate::runtime::market_datasets::identity(&crate::runtime::market_datasets::bindings(datasets))
                .map_err(|_|SourcePreparationError::InvalidInput)?!=digest{return Err(SourcePreparationError::InvalidInput);}
            write_market_source_input(&mut frame,metadata_bytes,archive_bytes,datasets).map_err(|_|SourcePreparationError::InvalidInput)?;
        }else{
            if !datasets.is_empty(){return Err(SourcePreparationError::InvalidInput);}
            write_source_input(&mut frame, metadata_bytes, archive_bytes).map_err(|_|SourcePreparationError::InvalidInput)?;
        }

        {
            let metadata = ArchiveMetadata::from_json(metadata_bytes)
                .map_err(|_| SourcePreparationError::InvalidInput)?;

            let archive = validate_source_archive(archive_bytes, &metadata)
                .map_err(|_| SourcePreparationError::InvalidInput)?;

            let hierarchy = validate_workspace_hierarchy(&archive)
                .map_err(|_| SourcePreparationError::InvalidInput)?;

            let workspace = validate_workspace_paths(&hierarchy)
                .map_err(|_| SourcePreparationError::InvalidInput)?;

            if workspace.digest() != self.plan.archive_digest() {
                return Err(SourcePreparationError::InvalidInput);
            }

            workspace
                .verify_python_entry_point(
                    self.plan.entry_point_file_id(),
                    self.plan.entry_point_path(),
                )
                .map_err(|_| SourcePreparationError::InvalidInput)?;
        }

        self.last_operation = "verify-infrastructure";

        let image =
            verify_helper_image(transport, &self.plan, &self.approved_image_id, deadline).await?;

        self.last_operation = "verify-resource-absence";

        require_volume_absent(transport, &self.plan, deadline).await?;

        for mode in [HelperMode::Stage, HelperMode::Verify] {
            require_helper_listings(transport, &self.plan, mode, None, deadline).await?;
        }

        require_volume_consumers(transport, &self.plan, None, deadline).await?;
        if self.plan.native_workspace() { require_helper_listings(transport, &self.plan, HelperMode::Keeper, None, deadline).await?; }

        verify_engine(transport, self.plan.engine_id(), deadline).await?;

        // Record uncertainty BEFORE the first
        // possible daemon-side mutation.
        //
        // Any failure from this point retains the
        // owner and does not issue a receipt.
        self.phase = SourcePreparationPhase::ReconciliationRequired;

        self.last_operation = "allocate-source-volume";

        create_volume(transport, &self.plan, deadline).await?;

        verify_volume(transport, &self.plan, deadline).await?;
        if self.plan.native_workspace() { self.start_keeper(transport, &image, deadline).await?; }

        for mode in [HelperMode::Stage, HelperMode::Verify] {
            self.run_owned_helper(transport, &image, &frame, mode, deadline)
                .await?;
        }

        if let Some(id) = &self.keeper_id {
            self.verify_keeper(transport, &image, deadline).await?;
            let path = format!("/staging/{}", self.plan.subpath());
            let output = keeper_exec(transport, id, &["/bin/chmod", "-R", "u+rwX", &path], 16384, true, deadline).await?;
            require(output.stdout().is_empty(), "Unexpected permission output.")?;
        }
        self.last_operation = "verify-final-source-binding";

        verify_engine(transport, self.plan.engine_id(), deadline).await?;

        verify_volume(transport, &self.plan, deadline).await?;

        self.require_consumers(transport, None, deadline).await?;

        for mode in [HelperMode::Stage, HelperMode::Verify] {
            require_helper_listings(transport, &self.plan, mode, None, deadline).await?;
        }

        require(
            self.staging_helper_removed && self.verification_helper_removed,
            "Incomplete helper removal evidence.",
        )?;

        if Instant::now() >= deadline {
            return Err(TransportError::DeadlineExceeded.into());
        }

        // Only here may trusted staging evidence
        // be issued to the execution supervisor.
        self.receipt = Some(TrustedStagingReceipt {
            attempt: self.plan.attempt().clone(),

            engine_id: self.plan.engine_id().to_owned(),

            volume_name: self.plan.name().to_owned(),

            workspace_subpath: self.plan.subpath().to_owned(),

            archive_digest: self.plan.archive_digest().to_owned(),

            entry_point_file_id: self.plan.entry_point_file_id().to_owned(),

            entry_point_path: self.plan.entry_point_path().to_owned(),
        });

        self.phase = SourcePreparationPhase::Prepared;

        self.last_operation = "prepared";

        Ok(())
    }


    async fn require_consumers(&self, transport: &DockerTransport, helper: Option<&str>, deadline: Instant) -> PreparationResult<()> {
        let Some(keeper) = &self.keeper_id else {
            return require_volume_consumers(transport, &self.plan, helper, deadline).await;
        };
        let filter = format!("volume={}", self.plan.name());
        let output = call(transport, &strings(&["container","ls","--all","--no-trunc","--quiet","--filter",&filter]), None, deadline).await?;
        let mut expected = vec![keeper.as_str()];
        if let Some(id) = helper { expected.push(id); }
        expected.sort_unstable();
        let mut actual: Vec<_> = text(&output)?.lines().collect();
        actual.sort_unstable();
        require(actual == expected, "Unexpected native workspace consumer.")
    }

    async fn start_keeper(&mut self, transport: &DockerTransport, image: &ApprovedHelperImage, deadline: Instant) -> PreparationResult<()> {
        self.last_operation = "create-native-workspace-keeper";
        let mode = HelperMode::Keeper;
        let args = create_helper_arguments(&self.plan, &image.id, mode)?;
        let created = call(transport, &args, None, deadline).await?;
        let id = text(&created)?.strip_suffix('\n').ok_or(SourcePreparationError::InvalidInput)?.to_owned();
        require(valid_hex_id(&id), "Invalid keeper ID.")?;
        self.keeper_id = Some(id.clone());
        let document = inspect_helper(transport, &id, deadline).await?;
        verify_helper_configuration(&document, &self.plan, image, mode, &id, false)?;
        require_helper_listings(transport, &self.plan, mode, Some(&id), deadline).await?;
        self.require_consumers(transport, None, deadline).await?;
        let output = call(transport, &strings(&["container","start",&id]), None, deadline).await?;
        require(text(&output)? == format!("{id}\n"), "Keeper start acknowledgement differs.")?;
        self.verify_keeper(transport, image, deadline).await?;
        // Local-driver tmpfs may be freshly mounted when the first consumer starts.
        // Initialize only its expected seed, before the normal independent stage/verify.
        let seed = r#"set -eu; test "$(/usr/bin/stat -f -c %T /staging)" = tmpfs; umask 077; if [ ! -e /staging/.quantdesk-source-volume-v1 ]; then printf 'quantdesk-source-volume-v1\n' > /staging/.quantdesk-source-volume-v1; /bin/chmod 0444 /staging/.quantdesk-source-volume-v1; fi"#;
        let output = keeper_exec(transport, &id, &["/bin/sh","-c",seed], 16384, true, deadline).await?;
        require(output.stdout().is_empty(), "Unexpected native seed output.")
    }

    async fn verify_keeper(&self, transport: &DockerTransport, image: &ApprovedHelperImage, deadline: Instant) -> PreparationResult<()> {
        let id = self.keeper_id.as_deref().ok_or(SourcePreparationError::InvalidInput)?;
        verify_engine(transport, self.plan.engine_id(), deadline).await?;
        verify_volume(transport, &self.plan, deadline).await?;
        require_helper_listings(transport, &self.plan, HelperMode::Keeper, Some(id), deadline).await?;
        let document = inspect_helper(transport, id, deadline).await?;
        verify_helper_static_configuration(&document, &self.plan, image, HelperMode::Keeper, id)?;
        exact(&document, "/State/Status", json!("running"))?;
        exact(&document, "/State/Running", json!(true))?;
        for path in ["/State/Paused", "/State/Restarting", "/State/OOMKilled", "/State/Dead"] {
            exact(&document, path, json!(false))?;
        }
        require(document.pointer("/State/Pid").and_then(Value::as_u64).is_some_and(|v| v > 0), "Keeper process absent.")
    }

    /// Call only after the execution supervisor has verified removal and cgroup closure.
    pub(in crate::runtime) async fn collect_workspace(&self, transport: &DockerTransport, deadline: Instant) -> PreparationResult<Vec<u8>> {
        let image = verify_helper_image(transport, &self.plan, &self.approved_image_id, deadline).await?;
        self.verify_keeper(transport, &image, deadline).await?;
        self.require_consumers(transport, None, deadline).await?;
        let id = self.keeper_id.as_deref().ok_or(SourcePreparationError::InvalidInput)?;
        let path = format!("/staging/{}", self.plan.subpath());
        // Trusted GNU tar, no dereference, one filesystem, no shell/user command.
        // API rejects links/special entries, invalid paths and excessive expansion.
        let capture = keeper_exec(transport, id, &["/bin/tar","--format=gnu","--sort=name","--one-file-system","--numeric-owner","-czf","-","-C",&path,"."], 8 * 1024 * 1024, false, deadline).await?;
        self.verify_keeper(transport, &image, deadline).await?;
        self.require_consumers(transport, None, deadline).await?;
        require(!capture.stdout().is_empty(), "Empty workspace capture.")?;
        Ok(capture.stdout().to_vec())
    }

    pub(in crate::runtime) async fn stop_keeper(&self, transport: &DockerTransport, deadline: Instant) -> PreparationResult<()> {
        let Some(id) = &self.keeper_id else { return Ok(()); };
        let image = verify_helper_image(transport, &self.plan, &self.approved_image_id, deadline).await?;
        self.require_consumers(transport, None, deadline).await?;
        let document = inspect_helper(transport, id, deadline).await?;
        verify_helper_static_configuration(&document, &self.plan, &image, HelperMode::Keeper, id)?;
        require_helper_listings(transport, &self.plan, HelperMode::Keeper, Some(id), deadline).await?;
        if document.pointer("/State/Running").and_then(Value::as_bool) == Some(true) {
            let stopped = call(transport, &strings(&["container","stop","--signal=SIGTERM","--timeout=2",id]), None, deadline).await?;
            require(text(&stopped)? == format!("{id}\n"), "Keeper stop acknowledgement differs.")?;
        }
        let document = inspect_helper(transport, id, deadline).await?;
        verify_helper_static_configuration(&document, &self.plan, &image, HelperMode::Keeper, id)?;
        exact(&document, "/State/Running", json!(false))?;
        exact(&document, "/State/Pid", json!(0))?;
        exact(&document, "/State/Status", json!("exited"))?;
        let deleted = call(transport, &strings(&["container","rm",id]), None, deadline).await?;
        require(text(&deleted)? == format!("{id}\n"), "Keeper removal acknowledgement differs.")?;
        require_helper_listings(transport, &self.plan, HelperMode::Keeper, None, deadline).await?;
        require_volume_consumers(transport, &self.plan, None, deadline).await?;
        Ok(())
    }

    async fn run_owned_helper(
        &mut self,
        transport: &DockerTransport,
        image: &ApprovedHelperImage,
        frame: &[u8],
        mode: HelperMode,
        deadline: Instant,
    ) -> PreparationResult<()> {
        self.last_operation = match mode {
            HelperMode::Stage => "create-staging-helper",

            HelperMode::Verify => "create-verification-helper",
            HelperMode::Keeper => return Err(SourcePreparationError::InvalidInput),
        };

        verify_engine(transport, self.plan.engine_id(), deadline).await?;

        verify_volume(transport, &self.plan, deadline).await?;

        self.require_consumers(transport, None, deadline).await?;

        require_helper_listings(transport, &self.plan, mode, None, deadline).await?;

        let arguments = create_helper_arguments(&self.plan, &image.id, mode)?;

        let created = call(transport, &arguments, None, deadline).await?;

        let id = text(&created)?
            .strip_suffix('\n')
            .ok_or(SourcePreparationError::InvalidEvidence(
                "Malformed helper creation acknowledgement.",
            ))?
            .to_owned();

        require(valid_hex_id(&id), "Invalid created helper ID.")?;

        // Retain the acknowledged immutable ID
        // before any subsequent inspection or launch.
        match mode {
            HelperMode::Stage => {
                self.staging_helper_id = Some(id.clone());
            }

            HelperMode::Verify => {
                self.verification_helper_id = Some(id.clone());
            }
            HelperMode::Keeper => return Err(SourcePreparationError::InvalidInput),
        }

        self.last_operation = match mode {
            HelperMode::Stage => "inspect-staging-helper",

            HelperMode::Verify => "inspect-verification-helper",
            HelperMode::Keeper => return Err(SourcePreparationError::InvalidInput),
        };

        let document = inspect_helper(transport, &id, deadline).await?;

        verify_helper_configuration(&document, &self.plan, image, mode, &id, false)?;

        require_helper_listings(transport, &self.plan, mode, Some(&id), deadline).await?;

        self.require_consumers(transport, Some(&id), deadline).await?;

        verify_engine(transport, self.plan.engine_id(), deadline).await?;

        self.last_operation = match mode {
            HelperMode::Stage => "start-staging-helper",

            HelperMode::Verify => "start-verification-helper",
            HelperMode::Keeper => return Err(SourcePreparationError::InvalidInput),
        };

        // Start only the previously inspected exact
        // immutable helper container ID.
        let output = call(
            transport,
            &strings(&["container", "start", "--attach", "--interactive", &id]),
            Some(frame),
            deadline,
        )
        .await?;

        self.last_operation = match mode {
            HelperMode::Stage => "verify-staging-completion",

            HelperMode::Verify => "verify-verification-completion",
            HelperMode::Keeper => return Err(SourcePreparationError::InvalidInput),
        };

        verify_completion(&output, &self.plan, mode)?;

        let document = inspect_helper(transport, &id, deadline).await?;

        // CLI exit alone is insufficient.
        // Require the same helper to be stopped,
        // successful and still correctly configured.
        verify_helper_configuration(&document, &self.plan, image, mode, &id, true)?;

        require_helper_listings(transport, &self.plan, mode, Some(&id), deadline).await?;

        self.require_consumers(transport, Some(&id), deadline).await?;

        verify_engine(transport, self.plan.engine_id(), deadline).await?;

        self.last_operation = match mode {
            HelperMode::Stage => "remove-staging-helper",

            HelperMode::Verify => "remove-verification-helper",
            HelperMode::Keeper => return Err(SourcePreparationError::InvalidInput),
        };

        // No --force.
        // No --volumes.
        // No removal by mutable container name.
        let removed = call(
            transport,
            &strings(&["container", "rm", &id]),
            None,
            deadline,
        )
        .await?;

        require(
            text(&removed)? == format!("{id}\n"),
            "Unexpected helper removal acknowledgement.",
        )?;

        self.last_operation = match mode {
            HelperMode::Stage => "verify-staging-removal",

            HelperMode::Verify => "verify-verification-removal",
            HelperMode::Keeper => return Err(SourcePreparationError::InvalidInput),
        };

        require_container_listing(transport, &[format!("id={id}")], None, deadline).await?;

        require_helper_listings(transport, &self.plan, mode, None, deadline).await?;

        self.require_consumers(transport, None, deadline).await?;

        verify_engine(transport, self.plan.engine_id(), deadline).await?;

        verify_volume(transport, &self.plan, deadline).await?;

        match mode {
            HelperMode::Stage => {
                self.staging_helper_removed = true;
            }

            HelperMode::Verify => {
                self.verification_helper_removed = true;
            }
            HelperMode::Keeper => return Err(SourcePreparationError::InvalidInput),
        }

        Ok(())
    }
}

/// Removes a prepared source volume after the
/// execution owner has established sandbox closure.
///
/// The caller must possess exclusive trusted ownership
/// of the attempt and independently establish that
/// its execution lifecycle permits source disposal.
///
/// No forced removal, mutation retry or container
/// removal is performed.
///
/// Any unsuccessful result must be treated as an
/// unresolved source disposal obligation.
pub(in crate::runtime) async fn dispose_verified_prepared_volume(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    deadline: Instant,
) -> PreparationResult<()> {
    verify_engine(transport, plan.engine_id(), deadline).await?;

    // Verify original immutable volume metadata.
    verify_volume(transport, plan, deadline).await?;

    // No running or stopped container may
    // reference the source volume.
    require_volume_consumers(transport, plan, None, deadline).await?;

    // Both original provisioning helpers
    // must be absent.
    for mode in [HelperMode::Stage, HelperMode::Verify] {
        require_helper_listings(transport, plan, mode, None, deadline).await?;
    }

    if plan.native_workspace() { require_helper_listings(transport, plan, HelperMode::Keeper, None, deadline).await?; }
    verify_engine(transport, plan.engine_id(), deadline).await?;

    // Remove only the exact dedicated volume.
    // Never use --force or resource pruning.
    let removed = call(
        transport,
        &strings(&["volume", "rm", plan.name()]),
        None,
        deadline,
    )
    .await?;

    require(
        text(&removed)? == format!("{}\n", plan.name()),
        "Unexpected source volume removal acknowledgement.",
    )?;

    // Independently establish volume absence.
    require_volume_absent(transport, plan, deadline).await?;

    require_volume_consumers(transport, plan, None, deadline).await?;

    verify_engine(transport, plan.engine_id(), deadline).await?;

    // Repeat the absence observation.
    require_volume_absent(transport, plan, deadline).await?;

    if Instant::now() >= deadline {
        return Err(TransportError::DeadlineExceeded.into());
    }

    Ok(())
}
