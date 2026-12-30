//! Native acceptance of bounded binary source
//! transfer through the actual trusted Docker CLI.
//!
//! This module is deliberately test-only.
//!
//! Demonstrates real source volume allocation,
//! Rust materialization through stdin and separate
//! independent read-only verification through stdin.
//!
//! Does not issue TrustedStagingReceipt.
//!
//! Requires exclusive trusted access to the
//! acceptance resources on the selected engine.
//!
//! Unexpected failures retain allocated source
//! volumes for trusted diagnosis.

use std::collections::BTreeMap;
use std::fs::{self, DirBuilder};
use std::os::unix::fs::{DirBuilderExt, PermissionsExt};
use std::path::PathBuf;
use std::time::{Duration, Instant};

use serde::Deserialize;
use serde_json::{Value, json};

use super::{
    CapturedOutput, DockerTransport, MAX_DOCKER_STDERR_BYTES, MAX_DOCKER_STDOUT_BYTES, run_command,
    run_command_with_input,
};

use crate::runtime::docker_engine::verify_engine;

use crate::runtime::docker_source::{SourceVolumeLabels, SourceVolumePlan};

use crate::runtime::sandbox_lifecycle::AttemptIdentity;

use crate::runtime::sandbox_specification::SourceSelection;

use crate::runtime::source_archive::{ArchiveMetadata, validate_source_archive};

use crate::runtime::source_provisioning_input::write_source_input;

use crate::runtime::validated_workspace::validate_workspace_paths;

use crate::runtime::workspace_manifest::validate_workspace_hierarchy;

const DOCKER_EXECUTABLE: &str = "/usr/local/bin/docker";

const PROVISIONER_EXECUTABLE: &str = "/usr/local/bin/source-provisioner";

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../../../tests/contracts/fixtures/source-archives/v1/portable.json");

const COMPRESSIBLE_ARCHIVE: &[u8] =
    include_bytes!("../../../../../tests/contracts/fixtures/source-archives/v1/compressible.zip");

const COMPRESSIBLE_METADATA: &[u8] =
    include_bytes!("../../../../../tests/contracts/fixtures/source-archives/v1/compressible.json");

struct Fixture {
    name: &'static str,
    metadata: &'static [u8],
    archive: &'static [u8],
    entry_id: &'static str,
    entry_path: &'static str,
}

const FIXTURES: [Fixture; 2] = [
    Fixture {
        name: "portable",

        metadata: PORTABLE_METADATA,

        archive: PORTABLE_ARCHIVE,

        entry_id: "analysis",

        entry_path: "models/analyse_é.py",
    },
    Fixture {
        name: "compressible",

        metadata: COMPRESSIBLE_METADATA,

        archive: COMPRESSIBLE_ARCHIVE,

        entry_id: "repetitive",

        entry_path: "repetitive.py",
    },
];

// ----------------------------------------------------------
// Strict acceptance evidence
// ----------------------------------------------------------

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct HelperDocument {
    volume_name: String,

    workspace_subpath: String,

    archive_digest: String,

    labels: SourceVolumeLabels,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct ObservedVolume {
    name: String,

    driver: String,

    scope: String,

    options: Option<BTreeMap<String, String>>,

    labels: SourceVolumeLabels,
}

fn require_clean_output(output: &CapturedOutput) {
    assert!(
        output.stderr().is_empty(),
        "Unexpected trusted Docker diagnostic output",
    );
}

fn output_text(output: &CapturedOutput) -> &str {
    require_clean_output(output);

    std::str::from_utf8(output.stdout()).expect("Expected valid UTF-8 Docker output")
}

fn verify_helper_document(document: &str, plan: &SourceVolumePlan) {
    let observed: HelperDocument =
        serde_json::from_str(document).expect("Invalid source helper document");

    assert_eq!(observed.volume_name, plan.name(),);

    assert_eq!(observed.workspace_subpath, plan.subpath(),);

    assert_eq!(observed.archive_digest, plan.archive_digest(),);

    assert_eq!(&observed.labels, plan.labels(),);
}

fn verify_helper_output(
    output: &CapturedOutput,
    plan: &SourceVolumePlan,
    expected_marker: Option<&str>,
) {
    let mut lines = output_text(output).lines();

    let document = lines.next().expect("Missing source helper document");

    verify_helper_document(document, plan);

    assert_eq!(lines.next(), expected_marker,);

    assert!(
        lines.next().is_none(),
        "Unexpected additional helper output",
    );
}

// ----------------------------------------------------------
// Trusted acceptance Docker operations
// ----------------------------------------------------------

async fn docker_operation(
    transport: &DockerTransport,
    arguments: &[String],
    deadline: Instant,
) -> CapturedOutput {
    let mut command = transport.base_command();

    command.args(arguments);

    run_command(
        command,
        deadline,
        MAX_DOCKER_STDOUT_BYTES,
        MAX_DOCKER_STDERR_BYTES,
    )
    .await
    .expect("Trusted acceptance Docker operation failed")
}

async fn require_volume_absence(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    deadline: Instant,
) {
    let arguments = vec![
        "volume".to_owned(),
        "ls".to_owned(),
        "--filter".to_owned(),
        format!("name={}", plan.name(),),
        "--format".to_owned(),
        "{{.Name}}".to_owned(),
    ];

    let output = docker_operation(transport, &arguments, deadline).await;

    assert!(
        output_text(&output).is_empty(),
        "Expected source volume absence",
    );
}

async fn require_no_volume_consumers(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    deadline: Instant,
) {
    let arguments = vec![
        "container".to_owned(),
        "ls".to_owned(),
        "--all".to_owned(),
        "--no-trunc".to_owned(),
        "--quiet".to_owned(),
        "--filter".to_owned(),
        format!("volume={}", plan.name(),),
    ];

    let output = docker_operation(transport, &arguments, deadline).await;

    assert!(
        output_text(&output).is_empty(),
        "Unexpected source volume consumer",
    );
}

async fn require_helper_absence(transport: &DockerTransport, helper_name: &str, deadline: Instant) {
    let arguments = vec![
        "container".to_owned(),
        "ls".to_owned(),
        "--all".to_owned(),
        "--no-trunc".to_owned(),
        "--quiet".to_owned(),
        "--filter".to_owned(),
        format!("name={helper_name}",),
    ];

    let output = docker_operation(transport, &arguments, deadline).await;

    assert!(
        output_text(&output).is_empty(),
        "Expected acceptance helper absence",
    );
}

async fn verify_volume_metadata(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    deadline: Instant,
) {
    let output = transport
        .inspect_source_volume(plan, deadline)
        .await
        .unwrap();

    require_clean_output(&output);

    let observed: ObservedVolume = serde_json::from_slice(output.stdout()).unwrap();

    assert_eq!(observed.name, plan.name(),);

    assert_eq!(observed.driver, "local",);

    assert_eq!(observed.scope, "local",);

    assert!(observed.options.as_ref().is_none_or(BTreeMap::is_empty,),);

    assert_eq!(&observed.labels, plan.labels(),);
}

async fn allocate_fresh_volume(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    deadline: Instant,
) {
    require_volume_absence(transport, plan, deadline).await;

    let labels: BTreeMap<String, String> =
        serde_json::from_value(serde_json::to_value(plan.labels()).unwrap()).unwrap();

    let mut arguments = vec![
        "volume".to_owned(),
        "create".to_owned(),
        "--driver".to_owned(),
        "local".to_owned(),
    ];

    for (key, value) in labels {
        arguments.push("--label".to_owned());

        arguments.push(format!("{key}={value}"));
    }

    arguments.push(plan.name().to_owned());

    let output = docker_operation(transport, &arguments, deadline).await;

    assert_eq!(output_text(&output).trim(), plan.name(),);

    verify_volume_metadata(transport, plan, deadline).await;

    require_no_volume_consumers(transport, plan, deadline).await;
}

// ----------------------------------------------------------
// Trusted helper invocation
// ----------------------------------------------------------

#[derive(Clone, Copy)]
enum HelperMode {
    Plan,
    Stage,
    Verify,
}

impl HelperMode {
    fn argument(self) -> &'static str {
        match self {
            Self::Plan => "plan",

            Self::Stage => "stage",

            Self::Verify => "verify",
        }
    }

    fn marker(self) -> Option<&'static str> {
        match self {
            Self::Plan => None,

            Self::Stage => Some("M05_SOURCE_VOLUME_POPULATED_OK"),

            Self::Verify => Some("M05_SOURCE_VOLUME_VERIFIED_OK"),
        }
    }
}

async fn invoke_helper(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    image_id: &str,
    frame: &[u8],
    mode: HelperMode,
    deadline: Instant,
) {
    let helper_name = format!("{}-{}", plan.name(), mode.argument(),);

    require_helper_absence(transport, &helper_name, deadline).await;

    let mut command = transport.base_command();

    command.args([
        "run",
        "--rm",
        "--interactive",
        "--pull=never",
        "--network=none",
        "--read-only",
        "--user=65532:65532",
        "--cap-drop=ALL",
        "--security-opt=no-new-privileges=true",
        "--memory=256m",
        "--memory-swap=256m",
        "--pids-limit=16",
        "--cpus=1",
        "--name",
        helper_name.as_str(),
    ]);

    match mode {
        HelperMode::Plan => {
            // No source volume mount.
        }

        HelperMode::Stage => {
            // First mount permits initialization
            // from the approved image's seed.
            command.arg("--mount").arg(format!(
                "type=volume,source={},target=/staging",
                plan.name(),
            ));
        }

        HelperMode::Verify => {
            // Independent helper receives only
            // read-only access to the same volume.
            command.arg("--mount").arg(format!(
                "type=volume,source={},target=/staging,readonly,volume-nocopy",
                plan.name(),
            ));
        }
    }

    let fence_generation = plan.attempt().fence_generation().to_string();

    command.args([
        "--entrypoint",
        PROVISIONER_EXECUTABLE,
        image_id,
        mode.argument(),
        plan.engine_id(),
        plan.attempt().execution_id(),
        plan.attempt().attempt_id(),
        plan.attempt().worker_id(),
        fence_generation.as_str(),
        plan.archive_digest(),
        plan.entry_point_file_id(),
        plan.entry_point_path(),
        "--stdin",
    ]);

    // No input files or host directories are
    // mounted into this helper.
    //
    // The complete immutable source input
    // travels through binary stdin.
    let output = run_command_with_input(
        command,
        Some(frame),
        deadline,
        16 * 1024,
        MAX_DOCKER_STDERR_BYTES,
    )
    .await
    .expect("Native binary helper operation failed");

    verify_helper_output(&output, plan, mode.marker());

    require_helper_absence(transport, &helper_name, deadline).await;
}

// ----------------------------------------------------------
// Approved acceptance infrastructure
// ----------------------------------------------------------

fn valid_image_id(image_id: &str) -> bool {
    image_id.strip_prefix("sha256:").is_some_and(|digest| {
        digest.len() == 64
            && digest
                .bytes()
                .all(|byte| byte.is_ascii_digit() || matches!(byte, b'a'..=b'f'))
    })
}

async fn verify_provisioner_image(
    transport: &DockerTransport,
    image_id: &str,
    architecture: &str,
    deadline: Instant,
) {
    assert!(
        valid_image_id(image_id),
        "Expected immutable provisioner image ID",
    );

    let output = run_command(
        transport.build_image_inspect_command(image_id),
        deadline,
        MAX_DOCKER_STDOUT_BYTES,
        MAX_DOCKER_STDERR_BYTES,
    )
    .await
    .unwrap();

    require_clean_output(&output);

    let document: Value = serde_json::from_slice(output.stdout()).unwrap();

    assert_eq!(document["Id"], image_id,);

    assert_eq!(document["Os"], "linux",);

    assert_eq!(document["Architecture"], architecture,);

    assert_eq!(document["Config"]["User"], "65532:65532",);

    assert_eq!(document["Config"]["WorkingDir"], "/input",);

    assert_eq!(
        document["Config"]["Entrypoint"],
        json!([PROVISIONER_EXECUTABLE]),
    );

    assert!(
        document["Config"]["Cmd"].is_null()
            || document["Config"]["Cmd"]
                .as_array()
                .is_some_and(Vec::is_empty,),
    );
}

fn create_private_configuration(run_id: &str) -> PathBuf {
    let directory = PathBuf::from("/tmp").join(format!("quantdesk-e53c2-docker-{run_id}",));

    DirBuilder::new().mode(0o700).create(&directory).unwrap();

    fs::set_permissions(&directory, fs::Permissions::from_mode(0o700)).unwrap();

    directory
}

// ----------------------------------------------------------
// Genuine automated source provisioning acceptance
// ----------------------------------------------------------

#[tokio::test]
#[ignore = "requires trusted local Docker Engine access"]
async fn provisions_and_verifies_source_over_native_docker_stdin() {
    let run_id = std::env::var("QUANTDESK_E53C2_RUN_ID").unwrap();

    let engine_id = std::env::var("QUANTDESK_E53C2_ENGINE_ID").unwrap();

    let provisioner_image_id = std::env::var("QUANTDESK_E53C2_PROVISIONER_IMAGE_ID").unwrap();

    assert_eq!(run_id.len(), 32,);

    assert!(
        run_id
            .bytes()
            .all(|byte| { byte.is_ascii_digit() || matches!(byte, b'a'..=b'f') }),
    );

    let configuration = create_private_configuration(&run_id);

    let transport =
        DockerTransport::new(PathBuf::from(DOCKER_EXECUTABLE), configuration.clone()).unwrap();

    let engine = verify_engine(
        &transport,
        &engine_id,
        Instant::now() + Duration::from_secs(30),
    )
    .await
    .unwrap();

    verify_provisioner_image(
        &transport,
        &provisioner_image_id,
        engine.architecture().as_str(),
        Instant::now() + Duration::from_secs(30),
    )
    .await;

    println!("PASS trusted engine and provisioner image");

    for fixture in FIXTURES {
        // One absolute acceptance budget for
        // all operations belonging to this case.
        let deadline = Instant::now() + Duration::from_secs(120);

        println!("FIXTURE={}", fixture.name,);

        // Independently reconstruct the expected
        // source plan inside the trusted worker.
        let metadata = ArchiveMetadata::from_json(fixture.metadata).unwrap();

        let archive = validate_source_archive(fixture.archive, &metadata).unwrap();

        let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

        let workspace = validate_workspace_paths(&hierarchy).unwrap();

        let execution_id = format!("e53c2-execution-{}-{run_id}", fixture.name,);

        let attempt_id = format!("e53c2-attempt-{}-{run_id}", fixture.name,);

        let attempt =
            AttemptIdentity::new(&execution_id, &attempt_id, "e53c2-native-worker", 1).unwrap();

        let plan = SourceVolumePlan::from_workspace(
            attempt,
            &engine_id,
            &workspace,
            SourceSelection {
                archive_digest: workspace.digest(),

                entry_point_file_id: fixture.entry_id,

                entry_point_path: fixture.entry_path,
            },
        )
        .unwrap();

        let mut frame = Vec::new();

        write_source_input(&mut frame, fixture.metadata, fixture.archive).unwrap();

        println!("SOURCE_VOLUME={}", plan.name(),);

        println!("PASS independently validated worker source plan");

        // Planning receives the original frame
        // through Docker stdin, without a volume.
        invoke_helper(
            &transport,
            &plan,
            &provisioner_image_id,
            &frame,
            HelperMode::Plan,
            deadline,
        )
        .await;

        require_volume_absence(&transport, &plan, deadline).await;

        println!("PASS native binary planning without volume allocation");

        verify_engine(&transport, &engine_id, deadline)
            .await
            .unwrap();

        allocate_fresh_volume(&transport, &plan, deadline).await;

        println!("PASS automated fresh dedicated volume allocation");

        // Populate the genuine volume without
        // a host source bind mount.
        invoke_helper(
            &transport,
            &plan,
            &provisioner_image_id,
            &frame,
            HelperMode::Stage,
            deadline,
        )
        .await;

        require_no_volume_consumers(&transport, &plan, deadline).await;

        verify_volume_metadata(&transport, &plan, deadline).await;

        println!("PASS native binary source materialization");

        // Independently validate the same
        // immutable source through a different
        // read-only helper invocation.
        invoke_helper(
            &transport,
            &plan,
            &provisioner_image_id,
            &frame,
            HelperMode::Verify,
            deadline,
        )
        .await;

        require_no_volume_consumers(&transport, &plan, deadline).await;

        verify_volume_metadata(&transport, &plan, deadline).await;

        println!("PASS independent native binary read-only verification");

        println!("PASS no remaining acceptance volume consumers");

        // No TrustedStagingReceipt is issued.
        //
        // Automatic removal here is solely
        // acceptance resource disposal.
        verify_engine(&transport, &engine_id, deadline)
            .await
            .unwrap();

        let removal_arguments = vec!["volume".to_owned(), "rm".to_owned(), plan.name().to_owned()];

        let removal = docker_operation(&transport, &removal_arguments, deadline).await;

        assert_eq!(output_text(&removal).trim(), plan.name(),);

        require_volume_absence(&transport, &plan, deadline).await;

        println!("PASS separate acceptance volume disposal");

        println!("M05_NATIVE_BINARY_SOURCE_CASE_OK={}", fixture.name,);
    }

    fs::remove_dir(configuration).unwrap();

    println!("M05_NATIVE_BINARY_SOURCE_ACCEPTANCE_OK");
}

#[tokio::test]
#[ignore = "requires trusted local Docker Engine access"]
async fn prepares_owned_source_and_issues_verified_receipt() {
    use super::{OwnedSourcePreparation, SourcePreparationError, SourcePreparationPhase};

    use crate::runtime::docker_source::verify_prepared_source;

    let run_id = std::env::var("QUANTDESK_E53C2_RUN_ID").unwrap();

    let engine_id = std::env::var("QUANTDESK_E53C2_ENGINE_ID").unwrap();

    let image_id = std::env::var("QUANTDESK_E53C2_PROVISIONER_IMAGE_ID").unwrap();

    assert_eq!(run_id.len(), 32,);

    assert!(
        run_id
            .bytes()
            .all(|byte| { byte.is_ascii_digit() || matches!(byte, b'a'..=b'f') }),
    );

    assert!(valid_image_id(&image_id),);

    let configuration = create_private_configuration(&run_id);

    let transport =
        DockerTransport::new(PathBuf::from(DOCKER_EXECUTABLE), configuration.clone()).unwrap();

    for fixture in FIXTURES {
        let deadline = Instant::now() + Duration::from_secs(120);

        let metadata = ArchiveMetadata::from_json(fixture.metadata).unwrap();

        let archive = validate_source_archive(fixture.archive, &metadata).unwrap();

        let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

        let workspace = validate_workspace_paths(&hierarchy).unwrap();

        let execution_id = format!("e53-owned-exec-{}-{run_id}", fixture.name,);

        let attempt_id = format!("e53-owned-attempt-{}-{run_id}", fixture.name,);

        let attempt =
            AttemptIdentity::new(&execution_id, &attempt_id, "e53-owned-worker", 1).unwrap();

        let make_plan = || {
            SourceVolumePlan::from_workspace(
                attempt.clone(),
                &engine_id,
                &workspace,
                SourceSelection {
                    archive_digest: workspace.digest(),

                    entry_point_file_id: fixture.entry_id,

                    entry_point_path: fixture.entry_path,
                },
            )
            .unwrap()
        };

        println!("FIXTURE={}", fixture.name,);

        // -----------------------------------------
        // Invalid input must not allocate resources.
        // -----------------------------------------

        let mut rejected = OwnedSourcePreparation::new(make_plan(), &image_id).unwrap();

        assert_eq!(rejected.phase(), SourcePreparationPhase::Reserved,);

        assert!(rejected.receipt().is_none(),);

        let result = rejected
            .prepare(
                &transport,
                fixture.metadata,
                b"invalid-source-archive",
                deadline,
            )
            .await;

        assert!(matches!(result, Err(SourcePreparationError::InvalidInput)),);

        assert_eq!(
            rejected.phase(),
            SourcePreparationPhase::RejectedBeforeMutation,
        );

        assert!(rejected.receipt().is_none(),);

        assert!(!rejected.requires_reconciliation(),);

        assert!(rejected.staging_helper_id().is_none(),);

        assert!(rejected.verification_helper_id().is_none(),);

        require_volume_absence(&transport, rejected.plan(), deadline).await;

        println!("PASS invalid source rejected before allocation");

        // -----------------------------------------
        // Execute genuine owned source preparation.
        // -----------------------------------------

        let mut owner = OwnedSourcePreparation::new(make_plan(), &image_id).unwrap();

        println!("SOURCE_VOLUME={}", owner.plan().name(),);

        println!("STAGING_HELPER={}", owner.staging_helper_name(),);

        println!("VERIFICATION_HELPER={}", owner.verification_helper_name(),);

        let result = owner
            .prepare(&transport, fixture.metadata, fixture.archive, deadline)
            .await;

        if let Err(error) = result {
            panic!(
                "Owned preparation failed at {}; \
                 phase={:?}; \
                 stage-id={:?}; \
                 verify-id={:?}; \
                 error={error}",
                owner.last_operation(),
                owner.phase(),
                owner.staging_helper_id(),
                owner.verification_helper_id(),
            );
        }

        assert_eq!(owner.phase(), SourcePreparationPhase::Prepared,);

        assert!(!owner.requires_reconciliation(),);

        let staging_id = owner.staging_helper_id().unwrap();

        let verification_id = owner.verification_helper_id().unwrap();

        assert_ne!(staging_id, verification_id,);

        assert!(owner.staging_helper_removed(),);

        assert!(owner.verification_helper_removed(),);

        println!("PASS separately owned and removed staging helper");

        println!("PASS separately owned and removed read-only verifier");

        // -----------------------------------------
        // Validate the issued receipt using our
        // existing execution-compatible binding.
        // -----------------------------------------

        let receipt = owner.receipt().unwrap();

        assert_eq!(receipt.attempt, attempt,);

        assert_eq!(receipt.engine_id, engine_id,);

        assert_eq!(receipt.volume_name, owner.plan().name(),);

        assert_eq!(receipt.workspace_subpath, owner.plan().subpath(),);

        assert_eq!(receipt.archive_digest, workspace.digest(),);

        assert_eq!(receipt.entry_point_file_id, fixture.entry_id,);

        assert_eq!(receipt.entry_point_path, fixture.entry_path,);

        let binding = verify_prepared_source(&transport, make_plan(), receipt, deadline)
            .await
            .unwrap();

        assert_eq!(binding.plan().name(), owner.plan().name(),);

        assert_eq!(
            binding.mount_argument(),
            format!(
                "type=volume,source={},target=/workspace,\
                 volume-subpath={},readonly,volume-nocopy",
                owner.plan().name(),
                owner.plan().subpath(),
            ),
        );

        println!("PASS authoritative staging receipt matches existing source binding");

        // -----------------------------------------
        // Reject duplicate preparation invocation.
        // -----------------------------------------

        assert!(matches!(
            owner
                .prepare(&transport, fixture.metadata, fixture.archive, deadline,)
                .await,
            Err(SourcePreparationError::AlreadyInvoked),
        ),);

        assert_eq!(owner.phase(), SourcePreparationPhase::Prepared,);

        println!("PASS duplicate owner invocation rejected");

        // -----------------------------------------
        // A different owner must not adopt the
        // already prepared volume.
        // -----------------------------------------

        let mut duplicate_owner = OwnedSourcePreparation::new(make_plan(), &image_id).unwrap();

        assert!(
            duplicate_owner
                .prepare(&transport, fixture.metadata, fixture.archive, deadline,)
                .await
                .is_err(),
        );

        assert_eq!(
            duplicate_owner.phase(),
            SourcePreparationPhase::RejectedBeforeMutation,
        );

        assert!(duplicate_owner.receipt().is_none(),);

        assert!(duplicate_owner.staging_helper_id().is_none(),);

        assert!(duplicate_owner.verification_helper_id().is_none(),);

        println!("PASS existing source volume adoption rejected");

        // -----------------------------------------
        // Independently verify original helper
        // absence and final volume preservation.
        // -----------------------------------------

        require_helper_absence(&transport, &owner.staging_helper_name(), deadline).await;

        require_helper_absence(&transport, &owner.verification_helper_name(), deadline).await;

        require_no_volume_consumers(&transport, owner.plan(), deadline).await;

        verify_volume_metadata(&transport, owner.plan(), deadline).await;

        let mut frame = Vec::new();

        write_source_input(&mut frame, fixture.metadata, fixture.archive).unwrap();

        // Independent acceptance-only reinspection
        // after the owner has issued its receipt.
        invoke_helper(
            &transport,
            owner.plan(),
            &image_id,
            &frame,
            HelperMode::Verify,
            deadline,
        )
        .await;

        require_no_volume_consumers(&transport, owner.plan(), deadline).await;

        println!("PASS preserved source contents independently verified");

        // -----------------------------------------
        // Separate acceptance-only volume disposal.
        //
        // Production disposal remains owned by
        // the future execution/recovery lifecycle.
        // -----------------------------------------

        verify_engine(&transport, &engine_id, deadline)
            .await
            .unwrap();

        verify_volume_metadata(&transport, owner.plan(), deadline).await;

        let arguments = vec![
            "volume".to_owned(),
            "rm".to_owned(),
            owner.plan().name().to_owned(),
        ];

        let output = docker_operation(&transport, &arguments, deadline).await;

        assert_eq!(output_text(&output).trim(), owner.plan().name(),);

        require_volume_absence(&transport, owner.plan(), deadline).await;

        println!("PASS separate acceptance source disposal");

        println!("M05_OWNED_SOURCE_CASE_OK={}", fixture.name,);
    }

    fs::remove_dir(configuration).unwrap();

    println!("M05_OWNED_SOURCE_PREPARATION_ACCEPTANCE_OK");
}

#[tokio::test]
#[ignore = "requires trusted Docker and native Linux cgroup access"]
async fn completes_immutable_source_to_native_execution() {
    use std::sync::atomic::AtomicBool;

    use crate::runtime::cgroup_observer::{CgroupObserver, CgroupPath};

    use crate::runtime::owned_script_attempt::{
        OwnedScriptAttempt, ScriptAttemptError, SourceDisposition,
    };

    use crate::runtime::sandbox_lifecycle::{QuiescenceEvidence, SandboxPhase};

    use crate::runtime::sandbox_specification::{
        ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
        EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES,
        RESOURCE_PROFILE_ID, STANDARD_SCRIPT_LIMITS, SandboxSpecification,
    };

    // -----------------------------------------------------
    // Trusted acceptance configuration
    // -----------------------------------------------------

    let run_id = std::env::var("QUANTDESK_E54_RUN_ID").unwrap();

    let engine_id = std::env::var("QUANTDESK_E54_ENGINE_ID").unwrap();

    let provisioner_image_id = std::env::var("QUANTDESK_E54_PROVISIONER_IMAGE_ID").unwrap();

    let runtime_image_id = std::env::var("QUANTDESK_E54_RUNTIME_IMAGE_ID").unwrap();

    let base_reference = std::env::var("QUANTDESK_E54_BASE_REFERENCE").unwrap();

    let python_version = std::env::var("QUANTDESK_E54_PYTHON_VERSION").unwrap();

    assert_eq!(run_id.len(), 32);

    assert!(
        run_id
            .bytes()
            .all(|byte| { byte.is_ascii_digit() || matches!(byte, b'a'..=b'f') }),
    );

    assert!(valid_image_id(&provisioner_image_id),);

    assert!(valid_image_id(&runtime_image_id),);

    let configuration = create_private_configuration(&run_id);

    let transport =
        DockerTransport::new(PathBuf::from(DOCKER_EXECUTABLE), configuration.clone()).unwrap();

    let engine = verify_engine(
        &transport,
        &engine_id,
        Instant::now() + Duration::from_secs(30),
    )
    .await
    .unwrap();

    assert_eq!(engine.cgroup_driver(), "cgroupfs",);

    // This administrative acceptance harness
    // provisions the trusted parent hierarchy.
    //
    // Individual researcher attempt parents are
    // allocated exclusively by the native owner.
    fs::create_dir_all("/sys/fs/cgroup/quantdesk/m05").unwrap();

    let trusted_root = CgroupObserver::open(CgroupPath::new("/quantdesk/m05").unwrap()).unwrap();

    let root_events = trusted_root.observe().unwrap();

    assert!(!root_events.frozen(),);

    println!("PASS trusted native execution infrastructure");

    // The logical environment digest is a
    // development acceptance configuration value.
    //
    // It is distinct from the actual immutable
    // local Python runtime image identity.
    let approved_environment = ApprovedEnvironment::new(
        EnvironmentIdentity {
            profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

            environment_id: ENVIRONMENT_ID.to_owned(),

            version: ENVIRONMENT_VERSION.to_owned(),

            digest: format!("sha256:{}", "a".repeat(64),),

            python_version,
        },
        &runtime_image_id,
    )
    .unwrap();

    // -----------------------------------------------------
    // Independent immutable source scenarios
    // -----------------------------------------------------

    let cases = [
        (
            "portable-root",
            PORTABLE_METADATA,
            PORTABLE_ARCHIVE,
            "main",
            "main.py",
            0_i32,
        ),
        (
            "portable-nested-unicode",
            PORTABLE_METADATA,
            PORTABLE_ARCHIVE,
            "analysis",
            "models/analyse_é.py",
            0_i32,
        ),
        (
            "compressible-nonzero",
            COMPRESSIBLE_METADATA,
            COMPRESSIBLE_ARCHIVE,
            "repetitive",
            "repetitive.py",
            1_i32,
        ),
    ];

    for (case_name, metadata_bytes, archive_bytes, entry_id, entry_path, expected_exit) in cases {
        println!();

        println!("EXECUTION_CASE={case_name}");

        // ---------------------------------------------
        // Validate original immutable project source.
        // ---------------------------------------------

        let metadata = ArchiveMetadata::from_json(metadata_bytes).unwrap();

        let archive = validate_source_archive(archive_bytes, &metadata).unwrap();

        let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

        let workspace = validate_workspace_paths(&hierarchy).unwrap();

        let execution_id = format!("e54-exec-{case_name}-{run_id}",);

        let attempt_id = format!("e54-attempt-{case_name}-{run_id}",);

        let identity =
            AttemptIdentity::new(&execution_id, &attempt_id, "e54-native-worker", 1).unwrap();

        let parameters = json!({});

        let specification = SandboxSpecification::new(
            LaunchRequest {
                attempt: identity.clone(),

                mode: "SCRIPT",

                source: SourceSelection {
                    archive_digest: workspace.digest(),

                    entry_point_file_id: entry_id,

                    entry_point_path: entry_path,
                },

                environment: approved_environment.identity(),

                resource_profile_id: RESOURCE_PROFILE_ID,

                policy_version: POLICY_VERSION,

                limits: STANDARD_SCRIPT_LIMITS,

                parameters: &parameters,

                datasets: &[],

                required_capabilities: &REQUIRED_CAPABILITIES,
            },
            &approved_environment,
            &workspace,
        )
        .unwrap();

        println!("PASS immutable project and selected entry validated");

        // ---------------------------------------------
        // Construct the unified preparation owner.
        // ---------------------------------------------

        let mut attempt = OwnedScriptAttempt::new(
            &specification,
            &approved_environment,
            &base_reference,
            &engine_id,
            &provisioner_image_id,
        )
        .unwrap();

        let cancellation = AtomicBool::new(false);

        assert!(!attempt.preparation_requested(),);

        assert!(!attempt.execution_claimed(),);

        assert!(attempt.source().receipt().is_none(),);

        let source_name = attempt.source().plan().name().to_owned();

        println!("SOURCE_VOLUME={source_name}");

        require_volume_absence(
            &transport,
            attempt.source().plan(),
            Instant::now() + Duration::from_secs(30),
        )
        .await;

        // Execution cannot be obtained before
        // successful source preparation.
        assert!(matches!(
            attempt.claim_execution(),
            Err(ScriptAttemptError::SourceNotPrepared),
        ),);

        assert!(!attempt.execution_claimed(),);

        println!("PASS execution denied before source preparation");

        // ---------------------------------------------
        // Automatically provision the source.
        //
        // No manually prepared volume.
        // No manually constructed staging receipt.
        // ---------------------------------------------

        let preparation = attempt
            .prepare(
                &transport,
                metadata_bytes,
                archive_bytes,
                &cancellation,
                Instant::now() + Duration::from_secs(120),
            )
            .await;

        if let Err(error) = preparation {
            panic!(
                "Preparation failed: case={case_name}; \
                 phase={:?}; \
                 operation={}; \
                 stage-id={:?}; \
                 verify-id={:?}; \
                 error={error}",
                attempt.source().phase(),
                attempt.source().last_operation(),
                attempt.source().staging_helper_id(),
                attempt.source().verification_helper_id(),
            );
        }

        assert!(attempt.preparation_requested(),);

        let receipt = attempt.source().receipt().unwrap();

        assert_eq!(receipt.attempt, identity,);

        assert_eq!(receipt.volume_name, source_name,);

        assert_eq!(receipt.archive_digest, workspace.digest(),);

        assert_eq!(receipt.entry_point_file_id, entry_id,);

        assert_eq!(receipt.entry_point_path, entry_path,);

        assert!(attempt.source().staging_helper_removed(),);

        assert!(attempt.source().verification_helper_removed(),);

        println!("PASS automatically issued source staging receipt");

        // Preparation is single-use.
        assert!(matches!(
            attempt
                .prepare(
                    &transport,
                    metadata_bytes,
                    archive_bytes,
                    &cancellation,
                    Instant::now() + Duration::from_secs(30),
                )
                .await,
            Err(ScriptAttemptError::PreparationAlreadyRequested),
        ),);

        // ---------------------------------------------
        // Hand off to the existing native supervisor.
        // ---------------------------------------------

        {
            let mut execution = attempt.claim_execution().unwrap();

            assert_eq!(
                execution.supervisor().lifecycle().phase(),
                SandboxPhase::Reserved,
            );

            assert_eq!(execution.source_disposition(), SourceDisposition::Retained,);

            assert!(!execution.can_dispose_source(),);

            // Explicitly reject premature source
            // disposal before sandbox execution.
            assert!(matches!(
                execution
                    .dispose_source(&transport, Instant::now() + Duration::from_secs(30),)
                    .await,
                Err(ScriptAttemptError::SourceDisposalNotPermitted),
            ),);

            assert_eq!(execution.source_disposition(), SourceDisposition::Retained,);

            println!("PASS premature source disposal rejected");

            // -----------------------------------------
            // Execute real researcher Python source.
            // -----------------------------------------

            let started = Instant::now();

            let result = execution
                .run(
                    &transport,
                    // Trusted cgroup infrastructure owner.
                    0,
                    &cancellation,
                    started + Duration::from_secs(60),
                    started + Duration::from_secs(120),
                )
                .await;

            let outcome = match result {
                Ok(outcome) => outcome,

                Err(error) => {
                    panic!(
                        "Native execution failed: \
                         case={case_name}; \
                         phase={:?}; \
                         reconciliation={}; \
                         source={source_name}; \
                         error={error}",
                        execution.supervisor().lifecycle().phase(),
                        execution.requires_reconciliation(),
                    );
                }
            };

            assert_eq!(outcome.exit_code, expected_exit,);

            assert!(!outcome.oom_killed,);

            println!("PYTHON_EXIT_CODE={}", outcome.exit_code,);

            println!("PASS genuine selected Python entry point executed");

            // E7 regression through the actual unified source-to-execution owner.
            let local = execution.execution_result();
            use crate::runtime::execution_output::CaptureStatus;
            use crate::runtime::local_execution_result::LocalOutcome;
            assert_eq!(local.capture_status, CaptureStatus::Complete);
            assert_eq!(
                local.outcome,
                if expected_exit == 0 {
                    LocalOutcome::Succeeded
                } else {
                    LocalOutcome::Failed
                }
            );
            let output = local.output.expect("missing native output evidence");
            match case_name {
                "portable-root" => assert_eq!(output.stdout().bytes(), b"QuantDesk\n"),
                "portable-nested-unicode" => assert_eq!(output.captured_bytes(), 0),
                "compressible-nonzero" => assert!(!output.stderr().bytes().is_empty()),
                _ => panic!("unexpected case"),
            }
            println!("PASS verified selected-entry output capture");

            // -----------------------------------------
            // Verify execution lifecycle closure.
            // -----------------------------------------

            let lifecycle = execution.supervisor().lifecycle();

            assert_eq!(lifecycle.phase(), SandboxPhase::Removed,);

            assert_eq!(lifecycle.attempt(), &identity,);

            assert_eq!(lifecycle.exit_code(), Some(expected_exit),);

            assert_eq!(
                lifecycle.quiescence(),
                Some(QuiescenceEvidence::AllProcessesStopped,),
            );

            assert!(lifecycle.launch_requested(),);

            assert!(lifecycle.launch_observed(),);

            assert!(!execution.requires_reconciliation(),);

            println!("PASS native process quiescence and sandbox removal");

            // ---------------------------------------------
            // E6.2b — Verify retained native watchdog
            // evidence from actual researcher execution.
            // ---------------------------------------------

            let runtime_binding = execution
                .supervisor()
                .attempt()
                .runtime_binding()
                .expect("Missing verified runtime binding");

            let watchdog_report = runtime_binding
                .watchdog_report()
                .expect("Missing native watchdog report");

            let baseline = watchdog_report.baseline;

            let latest = watchdog_report
                .final_report
                .last_snapshot
                .expect("Missing final resource observation");

            assert!(baseline.observed_until >= baseline.observed_from,);

            assert!(baseline.counters.cpu.usage_usec > 0,);

            assert!(baseline.counters.memory_current_bytes > 0,);

            assert!(baseline.counters.pids_current > 0,);

            assert_eq!(baseline.counters.memory_events.oom_kill, 0,);

            assert!(latest.observed_until >= baseline.observed_until,);

            assert!(latest.counters.cpu.usage_usec >= baseline.counters.cpu.usage_usec,);

            assert!(
                latest.counters.memory_events.oom_kill >= baseline.counters.memory_events.oom_kill,
            );

            assert!(latest.counters.pids_events.max >= baseline.counters.pids_events.max,);

            assert_eq!(watchdog_report.final_report.stop_reason, None,);

            println!("WATCHDOG_BASELINE={:?}", baseline.counters,);

            println!("WATCHDOG_LAST_SNAPSHOT={:?}", latest.counters,);

            println!(
                "WATCHDOG_STOP_REASON={:?}",
                watchdog_report.final_report.stop_reason,
            );

            println!("PASS verified native watchdog baseline");

            println!("PASS retained watchdog resource evidence");

            println!("M05_E62B_BOUND_WATCHDOG_CASE_OK={case_name}");

            // Independently establish that the native
            // attempt parent directory is absent.
            let cgroup_plan = execution.supervisor().attempt().cgroup_plan();

            let parent_path = format!("/sys/fs/cgroup{}", cgroup_plan.kernel_parent().as_str(),);

            match fs::symlink_metadata(&parent_path) {
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
                    // Expected verified absence.
                }

                other => {
                    panic!("Unexpected native parent state: {other:?}",);
                }
            }

            println!("PASS independent native cgroup absence");

            // -----------------------------------------
            // The supervisor must preserve source.
            // -----------------------------------------

            let preserved = execution.supervisor().source_preservation().unwrap();

            assert_eq!(preserved.plan().name(), source_name,);

            assert_eq!(preserved.plan().archive_digest(), workspace.digest(),);

            verify_volume_metadata(
                &transport,
                execution.source().plan(),
                Instant::now() + Duration::from_secs(30),
            )
            .await;

            require_no_volume_consumers(
                &transport,
                execution.source().plan(),
                Instant::now() + Duration::from_secs(30),
            )
            .await;

            assert_eq!(execution.source_disposition(), SourceDisposition::Retained,);

            println!("PASS source preserved after sandbox removal");

            // -----------------------------------------
            // Independent acceptance-only content
            // verification after researcher execution.
            // -----------------------------------------

            let mut frame = Vec::new();

            write_source_input(&mut frame, metadata_bytes, archive_bytes).unwrap();

            invoke_helper(
                &transport,
                execution.source().plan(),
                &provisioner_image_id,
                &frame,
                HelperMode::Verify,
                Instant::now() + Duration::from_secs(30),
            )
            .await;

            println!("PASS exact original source contents preserved");

            // -----------------------------------------
            // Explicit production source disposal.
            // -----------------------------------------

            assert!(execution.can_dispose_source(),);

            execution
                .dispose_source(&transport, Instant::now() + Duration::from_secs(30))
                .await
                .unwrap();

            assert_eq!(execution.source_disposition(), SourceDisposition::Removed,);

            assert!(!execution.requires_reconciliation(),);

            assert!(!execution.can_dispose_source(),);

            require_volume_absence(
                &transport,
                execution.source().plan(),
                Instant::now() + Duration::from_secs(30),
            )
            .await;

            println!("PASS explicit verified source volume disposal");

            // Source removal is also single-use.
            assert!(matches!(
                execution
                    .dispose_source(&transport, Instant::now() + Duration::from_secs(30),)
                    .await,
                Err(ScriptAttemptError::SourceDisposalAlreadyRequested),
            ),);

            println!("PASS repeated source disposal rejected");
        }

        // ---------------------------------------------
        // Releasing the execution owner must never
        // restore the consumed execution authority.
        // ---------------------------------------------

        assert!(attempt.execution_claimed(),);

        assert!(matches!(
            attempt.claim_execution(),
            Err(ScriptAttemptError::ExecutionAlreadyClaimed),
        ),);

        println!("PASS duplicate execution handoff rejected");

        println!("M05_SOURCE_TO_EXECUTION_CASE_OK={case_name}");
    }

    fs::remove_dir(configuration).unwrap();

    println!("M05_E54_SOURCE_TO_EXECUTION_ACCEPTANCE_OK");
}
