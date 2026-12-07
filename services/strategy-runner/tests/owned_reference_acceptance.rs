//! M05 E4.1 — Native integrated reference acceptance.
//!
//! This test exercises the actual asynchronous supervisor
//! against Docker and native Linux cgroup v2 resources.
//!
//! It must never run automatically in the ordinary
//! unprivileged regression suite.
//!
//! Only the checked-in trusted M03 reference fixture
//! is executed.
//!
//! The acceptance harness has trusted infrastructure
//! authority. It is not a researcher execution sandbox.
//!
//! Failed or uncertain resources are preserved for
//! diagnosis. No forced cleanup or mutation retry occurs.

#![cfg(target_os = "linux")]

use std::collections::BTreeMap;
use std::env;
use std::fs;
use std::io::ErrorKind;
use std::os::unix::fs::{DirBuilderExt, MetadataExt};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};

use tokio::process::Command;
use tokio::time::timeout;

use serde_json::{Value, json};

use quantdesk_strategy_runner::runtime::{
    attempt_cgroup::{AttemptCgroupPlan, CgroupDriver},
    cgroup_observer::{CgroupObserver, CgroupPath},
    docker_container::{CreationRequest, expected_container_name},
    docker_engine::verify_engine,
    docker_image::verify_image,
    docker_source::{SourceVolumePlan, TrustedStagingReceipt, verify_prepared_source},
    docker_transport::DockerTransport,
    owned_reference_supervisor::OwnedReferenceSupervisor,
    sandbox_lifecycle::{AttemptIdentity, QuiescenceEvidence, SandboxPhase},
    sandbox_specification::{
        ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
        EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES,
        RESOURCE_PROFILE_ID, STANDARD_SCRIPT_LIMITS, SandboxSpecification, SourceSelection,
    },
    source_archive::{ArchiveMetadata, compute_archive_digest, validate_source_archive},
    validated_workspace::{ValidatedWorkspace, validate_workspace_paths},
    workspace_manifest::validate_workspace_hierarchy,
};
use quantdesk_strategy_runner::runtime::{
    owned_reference_attempt::OwnedAttemptError,
    owned_reference_supervisor::{ReferenceSupervisionError, ReferenceSupervisionStage},
    reference_binding::RuntimeBindingError,
    sandbox_lifecycle::StopReason,
};

// ---------------------------------------------------------------------
// Trusted acceptance configuration
// ---------------------------------------------------------------------

const DOCKER_EXECUTABLE: &str = "/usr/local/bin/docker";

const DOCKER_CONFIG: &str = "/tmp/quantdesk-e4-docker-config";

const DOCKER_ENDPOINT: &str = "unix:///var/run/docker.sock";

const CGROUP_ROOT: &str = "/sys/fs/cgroup/quantdesk/m05";

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

const EXPECTED_REFERENCE_DIGEST: &str =
    "sha256:cf16c7aaa90d0722350d38da60ecb9f9f539b580ab7d59449ea946d2ce931c45";

const EXPECTED_ENTRY_ID: &str = "main";

const EXPECTED_ENTRY_PATH: &str = "main.py";

const ACCEPTANCE_COMMAND_TIMEOUT: Duration = Duration::from_secs(30);

const EXECUTION_BUDGET: Duration = Duration::from_secs(60);

const CLEANUP_BUDGET: Duration = Duration::from_secs(120);

// ---------------------------------------------------------------------
// Trusted fixture staging program
// ---------------------------------------------------------------------

// This program receives only entries from the validated,
// checked-in M03 fixture.
//
// It does not consume researcher requests.
//
// It runs in a separate temporary provisioning container,
// not inside the supervised execution sandbox.
//
// The staging mode creates a fresh workspace.
// The verification mode performs read-only inspection.

const FIXTURE_PROVISIONER: &str = r#"
import json
import sys

from pathlib import Path, PurePosixPath

mode = sys.argv[1]
subpath = sys.argv[2]
entries = json.loads(sys.argv[3])

if mode not in ("stage", "verify"):
    raise RuntimeError("Unsupported fixture operation")

relative_root = PurePosixPath(subpath)

if relative_root.is_absolute():
    raise RuntimeError("Absolute workspace path")

if len(relative_root.parts) != 2:
    raise RuntimeError("Unexpected workspace path")

if not relative_root.parts[0].startswith("attempt-"):
    raise RuntimeError("Unexpected attempt directory")

if relative_root.parts[1] != "workspace":
    raise RuntimeError("Unexpected workspace directory")

if any(part in ("", ".", "..") for part in relative_root.parts):
    raise RuntimeError("Invalid workspace path")

volume = Path("/staging")
root = volume.joinpath(*relative_root.parts)

expected = {}

for entry in entries:
    relative = PurePosixPath(entry["path"])

    if relative.is_absolute():
        raise RuntimeError("Absolute fixture path")

    if any(part in ("", ".", "..") for part in relative.parts):
        raise RuntimeError("Invalid fixture path")

    name = relative.as_posix()

    if name in expected:
        raise RuntimeError("Duplicate fixture path")

    expected[name] = entry

if mode == "stage":
    if any(volume.iterdir()):
        raise RuntimeError("Expected an unused source volume")

    root.mkdir(parents=True, mode=0o755)
    root.parent.chmod(0o755)
    root.chmod(0o755)

    directories = sorted(
        (
            entry for entry in entries
            if entry["directory"]
        ),
        key=lambda item: (
            len(PurePosixPath(item["path"]).parts),
            item["path"],
        ),
    )

    for entry in directories:
        path = root / entry["path"]
        path.mkdir(mode=0o755)
        path.chmod(0o755)

    for entry in entries:
        if entry["directory"]:
            continue

        path = root / entry["path"]

        with path.open("xb") as handle:
            handle.write(bytes(entry["bytes"]))

        path.chmod(0o444)

if not root.is_dir() or root.is_symlink():
    raise RuntimeError("Expected original workspace")

if root.parent.is_symlink():
    raise RuntimeError("Unexpected attempt directory link")

actual = {}

for path in root.rglob("*"):
    if path.is_symlink():
        raise RuntimeError("Unexpected symbolic link")

    relative = path.relative_to(root).as_posix()

    actual[relative] = path

if set(actual) != set(expected):
    raise RuntimeError("Fixture directory structure differs")

for name, entry in expected.items():
    path = actual[name]

    if entry["directory"]:
        if not path.is_dir():
            raise RuntimeError("Expected fixture directory")
    else:
        if not path.is_file():
            raise RuntimeError("Expected fixture file")

        if path.read_bytes() != bytes(entry["bytes"]):
            raise RuntimeError("Fixture file contents differ")

print("M05_FIXTURE_CONTENTS_VERIFIED")
"#;

// ---------------------------------------------------------------------
// Acceptance configuration helpers
// ---------------------------------------------------------------------

fn required_env(name: &str) -> String {
    let value = env::var(name)
        .unwrap_or_else(|_| panic!("Missing acceptance environment variable: {name}"));

    assert!(
        !value.is_empty(),
        "Empty acceptance environment variable: {name}"
    );

    value
}

fn validated_run_id() -> String {
    let value = required_env("QUANTDESK_E4_RUN_ID");

    assert_eq!(value.len(), 32, "Expected a fresh UUID without separators");

    assert!(
        value
            .bytes()
            .all(|byte| { byte.is_ascii_digit() || (b'a'..=b'f').contains(&byte) }),
        "Unexpected acceptance identifier"
    );

    value
}

fn prepare_docker_configuration() {
    fs::DirBuilder::new()
        .mode(0o700)
        .create(DOCKER_CONFIG)
        .expect("Unable to allocate private Docker configuration directory");
}

// ---------------------------------------------------------------------
// Trusted test-only Docker operations
// ---------------------------------------------------------------------

fn docker_command() -> Command {
    let mut command = Command::new(DOCKER_EXECUTABLE);

    command
        .env_clear()
        .arg("--host")
        .arg(DOCKER_ENDPOINT)
        .arg("--config")
        .arg(DOCKER_CONFIG)
        .kill_on_drop(true);

    command
}

/// Executes a trusted acceptance command once.
///
/// Killing the local CLI after a timeout does not
/// establish daemon-side rollback. Resources must
/// be preserved when the result is uncertain.
async fn run_docker(mut command: Command) -> String {
    let output = timeout(ACCEPTANCE_COMMAND_TIMEOUT, command.output())
        .await
        .expect("Acceptance Docker command timed out; resources may remain")
        .expect("Unable to execute trusted Docker command");

    assert!(
        output.status.success(),
        "Acceptance Docker operation failed.\n\
         Status: {}\n\
         stdout: {}\n\
         stderr: {}",
        output.status,
        String::from_utf8_lossy(&output.stdout),
        String::from_utf8_lossy(&output.stderr),
    );

    String::from_utf8(output.stdout)
        .expect("Docker returned invalid UTF-8")
        .trim()
        .to_owned()
}

async fn source_volume_exists(name: &str) -> bool {
    let mut command = docker_command();

    command.args(["volume", "ls", "--format", "{{.Name}}"]);

    run_docker(command)
        .await
        .lines()
        .any(|current| current == name)
}

async fn container_exists(name: &str) -> bool {
    let mut command = docker_command();

    command.args(["container", "ls", "--all", "--format", "{{.Names}}"]);

    run_docker(command)
        .await
        .lines()
        .any(|current| current == name)
}

async fn create_source_volume(plan: &SourceVolumePlan) {
    assert!(
        !source_volume_exists(plan.name(),).await,
        "Unexpected existing source volume: {}",
        plan.name(),
    );

    // Serialize the exact authoritative labels
    // instead of reconstructing them independently.
    let labels: BTreeMap<String, String> =
        serde_json::from_value(serde_json::to_value(plan.labels()).unwrap()).unwrap();

    let mut command = docker_command();

    command.args([
        "volume",
        "create",
        "--driver",
        "local",
        "--name",
        plan.name(),
    ]);

    for (name, value) in labels {
        command.arg("--label").arg(format!("{name}={value}"));
    }

    let response = run_docker(command).await;

    assert_eq!(
        response,
        plan.name(),
        "Unexpected volume creation acknowledgement"
    );
}

// ---------------------------------------------------------------------
// Real trusted fixture staging
// ---------------------------------------------------------------------

fn fixture_document(workspace: &ValidatedWorkspace<'_>) -> String {
    let entries: Vec<Value> = workspace
        .entries()
        .map(|entry| {
            json!({
                "path": entry.relative_path(),

                "directory": entry.is_folder(),

                "bytes": workspace.file_bytes(
                    entry.id(),
                ),
            })
        })
        .collect();

    serde_json::to_string(&entries).unwrap()
}

async fn provision_or_verify_fixture(
    approved: &ApprovedEnvironment,
    plan: &SourceVolumePlan,
    document: &str,
    mode: &str,
) {
    assert!(
        matches!(mode, "stage" | "verify"),
        "Unsupported fixture operation",
    );

    let mount = if mode == "verify" {
        format!(
            "type=volume,source={},target=/staging,\
             readonly,volume-nocopy",
            plan.name(),
        )
    } else {
        format!(
            "type=volume,source={},target=/staging,\
             volume-nocopy",
            plan.name(),
        )
    };

    let mut command = docker_command();

    command.args([
        "run",
        "--rm",
        "--pull=never",
        "--network=none",
        "--read-only",
        "--cap-drop=ALL",
        "--security-opt=no-new-privileges=true",
        "--user=0:0",
        "--pids-limit=16",
        "--memory=128m",
        "--memory-swap=128m",
        "--mount",
        mount.as_str(),
        "--entrypoint",
        "/usr/local/bin/python3",
        approved.image_id(),
        "-I",
        "-S",
        "-B",
        "-c",
        FIXTURE_PROVISIONER,
        mode,
        plan.subpath(),
        document,
    ]);

    let response = run_docker(command).await;

    assert_eq!(
        response, "M05_FIXTURE_CONTENTS_VERIFIED",
        "Fixture provisioning or inspection was not verified"
    );
}

/// The acceptance harness creates this receipt
/// only after successful fixture materialization
/// and independent content verification.
///
/// This is test-only trusted provisioning.
/// It is not the future production source
/// provisioner.
fn staging_receipt(plan: &SourceVolumePlan) -> TrustedStagingReceipt {
    TrustedStagingReceipt {
        attempt: plan.attempt().clone(),

        engine_id: plan.engine_id().to_owned(),

        volume_name: plan.name().to_owned(),

        workspace_subpath: plan.subpath().to_owned(),

        archive_digest: plan.archive_digest().to_owned(),

        entry_point_file_id: plan.entry_point_file_id().to_owned(),

        entry_point_path: plan.entry_point_path().to_owned(),
    }
}

// ---------------------------------------------------------------------
// Native cgroup acceptance helpers
// ---------------------------------------------------------------------

fn prepare_native_root() {
    // This fixed subtree belongs exclusively
    // to trusted QuantDesk infrastructure.
    //
    // Never change permissions on the host's
    // general cgroup hierarchy.
    fs::create_dir_all(CGROUP_ROOT).expect("Unable to prepare trusted cgroup subtree");

    let metadata =
        fs::symlink_metadata(CGROUP_ROOT).expect("Unable to inspect trusted cgroup subtree");

    assert!(metadata.is_dir(), "Expected a native cgroup directory",);

    assert_eq!(
        metadata.uid(),
        0,
        "Acceptance cgroup subtree must be root-owned",
    );

    assert_eq!(
        metadata.mode() & 0o022,
        0,
        "Untrusted identities must not own cgroup mutations",
    );

    let observer = CgroupObserver::open(CgroupPath::new("/quantdesk/m05").unwrap())
        .expect("Expected genuine native cgroup v2 filesystem");

    let events = observer.observe().unwrap();

    assert!(!events.frozen(), "Trusted cgroup subtree is frozen",);

    println!("PASS trusted native cgroup subtree");
}

fn require_attempt_parent_absent(plan: &AttemptCgroupPlan) {
    let path = PathBuf::from(format!("/sys/fs/cgroup{}", plan.kernel_parent().as_str(),));

    match fs::symlink_metadata(&path) {
        Err(error) if error.kind() == ErrorKind::NotFound => {}

        Ok(_) => {
            panic!("Native attempt parent still exists: {}", path.display(),);
        }

        Err(error) => {
            panic!("Native parent absence is uncertain: {error}");
        }
    }
}

// ---------------------------------------------------------------------
// Explicit test-only volume disposal
// ---------------------------------------------------------------------

async fn remove_test_source_volume(name: &str) {
    // No force flag. The volume must not be
    // attached to an existing container.
    let mut command = docker_command();

    command.args(["volume", "rm", name]);

    let response = run_docker(command).await;

    assert_eq!(response, name, "Unexpected source volume removal response",);

    assert!(
        !source_volume_exists(name).await,
        "Acceptance source volume still exists",
    );
}

// ---------------------------------------------------------------------
// Native integrated acceptance
// ---------------------------------------------------------------------

#[tokio::test]
#[ignore = "requires trusted Docker access and writable native Linux cgroup v2"]
async fn completes_native_owned_reference_lifecycle() {
    run_native_reference_acceptance(false).await;
}

#[tokio::test]
#[ignore = "requires trusted Docker access and writable native Linux cgroup v2"]
async fn cancels_native_owned_reference_before_launch() {
    run_native_reference_acceptance(true).await;
}

/// Shared real-infrastructure acceptance harness.
///
/// Each invocation must receive its own fresh
/// acceptance run identifier.
///
/// Normal completion and pre-launch cancellation
/// exercise the same immutable source archive,
/// native supervisor and cleanup infrastructure.
async fn run_native_reference_acceptance(cancel_before_launch: bool) {
    // -------------------------------------------------------------
    // Stage 1: trusted infrastructure configuration
    // -------------------------------------------------------------

    let run_id = validated_run_id();

    let engine_id = required_env("QUANTDESK_E4_ENGINE_ID");

    let image_id = required_env("QUANTDESK_E4_IMAGE_ID");

    let base_reference = required_env("QUANTDESK_E4_BASE_REFERENCE");

    let python_version = required_env("QUANTDESK_E4_PYTHON_VERSION");

    prepare_docker_configuration();

    let transport = DockerTransport::new(
        PathBuf::from(DOCKER_EXECUTABLE),
        PathBuf::from(DOCKER_CONFIG),
    )
    .expect("Invalid trusted Docker transport");

    let engine = verify_engine(
        &transport,
        &engine_id,
        Instant::now() + ACCEPTANCE_COMMAND_TIMEOUT,
    )
    .await
    .expect("Docker Engine compatibility verification failed");

    assert_eq!(
        engine.cgroup_driver(),
        "cgroupfs",
        "OwnedReferenceAttempt currently requires cgroupfs",
    );

    println!("PASS trusted Docker Engine compatibility");

    // The logical environment digest here is
    // acceptance-only. It is not a production
    // resolved dependency-environment digest.
    let approved = ApprovedEnvironment::new(
        EnvironmentIdentity {
            profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

            environment_id: ENVIRONMENT_ID.to_owned(),

            version: ENVIRONMENT_VERSION.to_owned(),

            digest: compute_archive_digest(image_id.as_bytes()),

            python_version,
        },
        &image_id,
    )
    .unwrap();

    verify_image(
        &transport,
        &engine_id,
        &approved,
        &base_reference,
        Instant::now() + ACCEPTANCE_COMMAND_TIMEOUT,
    )
    .await
    .expect("Approved runtime image verification failed");

    println!("PASS approved Python runtime image");

    prepare_native_root();

    // -------------------------------------------------------------
    // Stage 2: validate the real M03 archive
    // -------------------------------------------------------------

    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    assert_eq!(archive.digest(), EXPECTED_REFERENCE_DIGEST,);

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    assert_eq!(
        workspace.path(EXPECTED_ENTRY_ID,),
        Some(EXPECTED_ENTRY_PATH),
    );

    println!("PASS real M03 source archive and workspace");

    // -------------------------------------------------------------
    // Stage 3: immutable attempt specification
    // -------------------------------------------------------------

    let attempt = AttemptIdentity::new(
        &format!("e4-execution-{run_id}"),
        &format!("e4-attempt-{run_id}"),
        "e4-native-worker",
        1,
    )
    .unwrap();

    let parameters = json!({});

    let specification = SandboxSpecification::new(
        LaunchRequest {
            attempt,

            mode: "SCRIPT",

            source: SourceSelection {
                archive_digest: workspace.digest(),

                entry_point_file_id: EXPECTED_ENTRY_ID,

                entry_point_path: EXPECTED_ENTRY_PATH,
            },

            environment: approved.identity(),

            resource_profile_id: RESOURCE_PROFILE_ID,

            policy_version: POLICY_VERSION,

            limits: STANDARD_SCRIPT_LIMITS,

            parameters: &parameters,

            datasets: &[],

            required_capabilities: &REQUIRED_CAPABILITIES,
        },
        &approved,
        &workspace,
    )
    .unwrap();

    let source_plan = SourceVolumePlan::new(&specification, &engine_id).unwrap();

    let cgroup_plan = AttemptCgroupPlan::new(&source_plan, CgroupDriver::CgroupFs).unwrap();

    let volume_name = source_plan.name().to_owned();

    let container_name = expected_container_name(&source_plan);

    // Print exact planned identities before
    // any attempt-specific mutation.
    println!("E4_RUN_ID={run_id}");

    println!("E4_SOURCE_VOLUME={volume_name}");

    println!("E4_CONTAINER_NAME={container_name}");

    println!("E4_CGROUP_PARENT={}", cgroup_plan.kernel_parent().as_str(),);

    assert!(
        !container_exists(&container_name,).await,
        "Unexpected existing attempt container",
    );

    require_attempt_parent_absent(&cgroup_plan);

    // -------------------------------------------------------------
    // Stage 4: real source volume and trusted staging
    // -------------------------------------------------------------

    create_source_volume(&source_plan).await;

    let document = fixture_document(&workspace);

    provision_or_verify_fixture(&approved, &source_plan, &document, "stage").await;

    // Independent read-only verification in
    // another temporary provisioning container.
    provision_or_verify_fixture(&approved, &source_plan, &document, "verify").await;

    let receipt = staging_receipt(&source_plan);

    let binding = verify_prepared_source(
        &transport,
        SourceVolumePlan::new(&specification, &engine_id).unwrap(),
        &receipt,
        Instant::now() + ACCEPTANCE_COMMAND_TIMEOUT,
    )
    .await
    .expect("Real prepared source volume verification failed");

    assert_eq!(binding.plan().name(), volume_name.as_str(),);

    println!("PASS genuine source volume provisioned");

    println!("PASS independent fixture content verification");

    // -------------------------------------------------------------
    // Stage 5: actual asynchronous supervisor
    // -------------------------------------------------------------

    let mut supervisor = OwnedReferenceSupervisor::new(CreationRequest {
        specification: &specification,

        approved_environment: &approved,

        expected_base_reference: &base_reference,

        source_plan,

        staging_receipt: &receipt,
    })
    .unwrap();

    assert_eq!(supervisor.lifecycle().phase(), SandboxPhase::Reserved,);

    let cancellation = AtomicBool::new(false);

    // Retain evidence from the exact preparation
    // boundary without panicking inside the observer.
    let mut prepared_evidence = None;

    let now = Instant::now();

    let execution_deadline = now + EXECUTION_BUDGET;

    let cleanup_deadline = now + CLEANUP_BUDGET;

    let result = if cancel_before_launch {
        supervisor
            .run_with_prepared_observer(
                &transport,
                0,
                &cancellation,
                execution_deadline,
                cleanup_deadline,
                |lifecycle| {
                    prepared_evidence = Some((
                        lifecycle.phase(),
                        lifecycle.launch_requested(),
                        lifecycle.launch_observed(),
                        lifecycle.exit_code(),
                        lifecycle.stop_reason(),
                    ));

                    // Cancellation is requested only
                    // after verified preparation.
                    //
                    // No arbitrary delay or timing race
                    // is involved.
                    cancellation.store(true, Ordering::Release);

                    println!("PASS deterministic cancellation requested after preparation");
                },
            )
            .await
    } else {
        // Preserve regression coverage of the
        // original public supervisor entry point.
        supervisor
            .run(
                &transport,
                0,
                &cancellation,
                execution_deadline,
                cleanup_deadline,
            )
            .await
    };

    // -------------------------------------------------------------
    // Stage 6: verified execution outcome
    // -------------------------------------------------------------

    match (cancel_before_launch, result) {
        (false, Ok(exit)) => {
            assert_eq!(exit.exit_code, 0, "Trusted portable Python fixture failed",);

            assert!(!exit.oom_killed, "Unexpected memory exhaustion",);

            println!("PASS real trusted Python process exited with code 0");
        }

        (
            true,
            Err(ReferenceSupervisionError::Operation {
                stage: ReferenceSupervisionStage::Execution,

                error: OwnedAttemptError::RuntimeBinding(RuntimeBindingError::CancelledBeforeLaunch),
            }),
        ) => {
            // The supervisor returned the original
            // execution cancellation error after
            // independently verified cleanup.
            assert_eq!(
                prepared_evidence,
                Some((SandboxPhase::Created, false, false, None, None,)),
                "Cancellation was not requested at the verified preparation boundary",
            );

            assert!(
                cancellation.load(Ordering::Acquire,),
                "Expected monotonic cancellation flag",
            );

            println!("PASS exact pre-launch cancellation error");

            println!("PASS verified Created phase before cancellation");
        }

        (expected_cancellation, unexpected) => {
            if let Some(creation) = supervisor.attempt().creation() {
                eprintln!(
                    "E4_RETAINED_CONTAINER_ID={}",
                    creation.identity().runtime_id(),
                );
            }

            panic!(
                "Unexpected native supervisor outcome.\n\
             Expected cancellation: {expected_cancellation}\n\
             Result: {unexpected:?}\n\
             Phase: {:?}\n\
             Reconciliation required: {}\n\
             Container name: {container_name}\n\
             Source volume: {volume_name}\n\
             Uncertain resources preserved for diagnosis.",
                supervisor.lifecycle().phase(),
                supervisor.requires_reconciliation(),
            );
        }
    }

    let lifecycle = supervisor.lifecycle();

    // Both paths must independently verify
    // complete infrastructure cleanup.
    assert_eq!(lifecycle.phase(), SandboxPhase::Removed,);

    assert_eq!(lifecycle.attempt(), specification.attempt(),);

    assert!(supervisor.was_invoked(),);

    assert!(
        !supervisor.requires_reconciliation(),
        "Verified execution or cancellation must have established closure",
    );

    println!("PASS authoritative lifecycle is Removed");

    // Verify scenario-specific evidence.
    if cancel_before_launch {
        assert!(
            !lifecycle.launch_requested(),
            "Cancelled container must not receive launch intent",
        );

        assert!(
            !lifecycle.launch_observed(),
            "Cancelled container must never launch",
        );

        assert_eq!(
            lifecycle.exit_code(),
            None,
            "Never-started container must not receive a fabricated exit code",
        );

        assert_eq!(lifecycle.stop_reason(), Some(StopReason::UserCancelled,),);

        assert_eq!(
            lifecycle.quiescence(),
            Some(QuiescenceEvidence::NeverStarted,),
        );

        println!("PASS no launch intent recorded");

        println!("PASS no process launch observed");

        println!("PASS no artificial process exit code");

        println!("PASS original UserCancelled stop reason");

        println!("PASS NeverStarted quiescence evidence");
    } else {
        assert!(lifecycle.launch_requested(),);

        assert!(lifecycle.launch_observed(),);

        assert_eq!(lifecycle.exit_code(), Some(0),);

        assert_eq!(lifecycle.stop_reason(), None,);

        assert_eq!(
            lifecycle.quiescence(),
            Some(QuiescenceEvidence::AllProcessesStopped,),
        );

        println!("PASS normal process lifecycle evidence");
    }

    println!("PASS reconciliation is not required");

    // -------------------------------------------------------------
    // Stage 7: retained native resource evidence
    // -------------------------------------------------------------

    let creation = supervisor
        .attempt()
        .creation()
        .expect("Missing original creation receipt");

    // Both normal execution and pre-launch
    // cancellation retain the original creation
    // receipt for independent verification.
    assert_eq!(creation.identity().attempt(), specification.attempt(),);

    println!(
        "E4_VERIFIED_CONTAINER_ID={}",
        creation.identity().runtime_id(),
    );

    if cancel_before_launch {
        // The process never launched. Therefore
        // no running-process membership binding
        // may be present.
        assert!(
            supervisor.attempt().runtime_binding().is_none(),
            "Never-started container must not have runtime membership evidence",
        );

        println!("PASS no fabricated native runtime binding");
    } else {
        let runtime_binding = supervisor
            .attempt()
            .runtime_binding()
            .expect("Missing native process membership evidence");

        assert!(
            runtime_binding.matches(creation,),
            "Native binding does not match original container",
        );

        println!("PASS retained native process membership evidence");
    }

    // -------------------------------------------------------------
    // Stage 8: independent external removal observations
    // -------------------------------------------------------------

    assert!(
        !container_exists(&container_name,).await,
        "Original execution container still exists",
    );

    require_attempt_parent_absent(&cgroup_plan);

    println!("PASS independent Docker container absence");

    println!("PASS native attempt cgroup absence");

    // -------------------------------------------------------------
    // Stage 9: post-removal source preservation
    // -------------------------------------------------------------

    let preservation = supervisor
        .source_preservation()
        .expect("Missing post-removal source evidence");

    assert_eq!(preservation.plan().name(), volume_name.as_str(),);

    assert_eq!(
        preservation.plan().archive_digest(),
        EXPECTED_REFERENCE_DIGEST,
    );

    assert!(
        source_volume_exists(&volume_name,).await,
        "Execution cleanup unexpectedly deleted the source",
    );

    // Independently inspect the original source
    // contents, not only its Docker metadata.
    provision_or_verify_fixture(&approved, preservation.plan(), &document, "verify").await;

    println!("PASS original source volume preserved");

    println!("PASS source directory structure and bytes unchanged");

    // -------------------------------------------------------------
    // Stage 10: separate acceptance-only source disposal
    // -------------------------------------------------------------

    // This disposal is not performed by the
    // supervisor or production sandbox removal.
    //
    // It occurs only after all acceptance
    // assertions above have succeeded.
    remove_test_source_volume(&volume_name).await;

    println!("PASS separate acceptance source volume disposal");

    if cancel_before_launch {
        println!("M05_NATIVE_PRELAUNCH_CANCELLATION_ACCEPTANCE_OK");
    } else {
        println!("M05_NATIVE_REFERENCE_ACCEPTANCE_OK");
    }
}
