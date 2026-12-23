use quantdesk_strategy_runner::runtime::docker_source::{
    PreparedSourceBinding, SourceBindingError, SourceBindingResult, SourceVolumePlan,
    TrustedStagingReceipt, verify_source_volume_document,
};

use quantdesk_strategy_runner::runtime::sandbox_lifecycle::AttemptIdentity;

use quantdesk_strategy_runner::runtime::sandbox_specification::{
    ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
    EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES, RESOURCE_PROFILE_ID,
    STANDARD_SCRIPT_LIMITS, SandboxSpecification, SourceSelection,
};

use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, validate_source_archive,
};

use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;

use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

use serde_json::{Value, json};

const ENGINE_ID: &str = "test-engine-001";

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

// ---------------------------------------------------------------------
// Shared test fixtures
// ---------------------------------------------------------------------

fn attempt() -> AttemptIdentity {
    AttemptIdentity::new("execution-001", "attempt-001", "worker-001", 1).unwrap()
}

fn specification_for(attempt: AttemptIdentity, file_id: &str, path: &str) -> SandboxSpecification {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    let approved = ApprovedEnvironment::new(
        EnvironmentIdentity {
            profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),
            environment_id: ENVIRONMENT_ID.to_owned(),
            version: ENVIRONMENT_VERSION.to_owned(),
            digest: format!("sha256:{}", "a".repeat(64)),
            python_version: "3.12.0".to_owned(),
        },
        &format!("sha256:{}", "b".repeat(64)),
    )
    .unwrap();

    let parameters = json!({});

    SandboxSpecification::new(
        LaunchRequest {
            attempt,

            mode: "SCRIPT",

            source: SourceSelection {
                archive_digest: workspace.digest(),
                entry_point_file_id: file_id,
                entry_point_path: path,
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
    .unwrap()
}

fn specification() -> SandboxSpecification {
    specification_for(attempt(), "main", "main.py")
}

fn plan() -> SourceVolumePlan {
    SourceVolumePlan::new(&specification(), ENGINE_ID).unwrap()
}

// Synthetic test evidence. Production code must
// construct this only from the trusted provisioner.
fn receipt_for(plan: &SourceVolumePlan) -> TrustedStagingReceipt {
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

fn document_for(plan: &SourceVolumePlan) -> Value {
    json!({
        "Name": plan.name(),
        "Driver": "local",
        "Scope": "local",
        "Labels": plan.labels(),
        "Options": null,

        // Informational only; the backend never
        // treats this value as a host bind path.
        "Mountpoint": "/var/lib/docker/volumes/example/_data"
    })
}

fn verify(document: &Value) -> SourceBindingResult<PreparedSourceBinding> {
    let plan = plan();

    let receipt = receipt_for(&plan);

    verify_source_volume_document(&serde_json::to_vec(document).unwrap(), plan, &receipt)
}

// ---------------------------------------------------------------------
// Source volume identity tests
// ---------------------------------------------------------------------

#[test]
fn derives_stable_volume_name() {
    let first = plan();
    let second = plan();

    assert_eq!(first.name(), second.name(),);

    let digest = first.name().strip_prefix("quantdesk-m05-source-").unwrap();

    assert_eq!(digest.len(), 64,);

    assert!(
        digest
            .bytes()
            .all(|byte| { byte.is_ascii_digit() || matches!(byte, b'a'..=b'f') })
    );

    assert_eq!(first.subpath(), "attempt-attempt-001/workspace",);
}

#[test]
fn workspace_and_specification_produce_identical_source_plans() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    for (entry_id, entry_path) in [
        ("main", "main.py"),
        ("empty-file", "empty.py"),
        ("analysis", "models/analyse_é.py"),
    ] {
        let specification = specification_for(attempt(), entry_id, entry_path);

        let original = SourceVolumePlan::new(&specification, ENGINE_ID).unwrap();

        let reconstructed = SourceVolumePlan::from_workspace(
            attempt(),
            ENGINE_ID,
            &workspace,
            SourceSelection {
                archive_digest: workspace.digest(),

                entry_point_file_id: entry_id,

                entry_point_path: entry_path,
            },
        )
        .unwrap();

        assert_eq!(original.name(), reconstructed.name(),);

        assert_eq!(original.subpath(), reconstructed.subpath(),);

        assert_eq!(original.labels(), reconstructed.labels(),);

        assert_eq!(original.attempt(), reconstructed.attempt(),);

        assert!(reconstructed.matches_specification(&specification,),);
    }
}

#[test]
fn workspace_plan_rejects_archive_digest_substitution() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    let substituted_digest = format!("sha256:{}", "0".repeat(64),);

    let result = SourceVolumePlan::from_workspace(
        attempt(),
        ENGINE_ID,
        &workspace,
        SourceSelection {
            archive_digest: &substituted_digest,

            entry_point_file_id: "main",

            entry_point_path: "main.py",
        },
    );

    assert_eq!(
        result.unwrap_err(),
        SourceBindingError::PolicyMismatch("Source archive digest differs.",),
    );
}

#[test]
fn workspace_plan_rejects_entry_point_substitution() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    for (entry_id, entry_path) in [
        ("main", "models/analyse_é.py"),
        ("analysis", "main.py"),
        ("missing-file", "missing.py"),
    ] {
        let result = SourceVolumePlan::from_workspace(
            attempt(),
            ENGINE_ID,
            &workspace,
            SourceSelection {
                archive_digest: workspace.digest(),

                entry_point_file_id: entry_id,

                entry_point_path: entry_path,
            },
        );

        assert_eq!(
            result.unwrap_err(),
            SourceBindingError::PolicyMismatch("Selected Python entry point differs.",),
        );
    }
}

#[test]
fn isolates_every_attempt_identity_component() {
    let original = plan();

    for identity in [
        AttemptIdentity::new("execution-002", "attempt-001", "worker-001", 1).unwrap(),
        AttemptIdentity::new("execution-001", "attempt-002", "worker-001", 1).unwrap(),
        AttemptIdentity::new("execution-001", "attempt-001", "worker-002", 1).unwrap(),
        AttemptIdentity::new("execution-001", "attempt-001", "worker-001", 2).unwrap(),
    ] {
        let specification = specification_for(identity, "main", "main.py");

        let different = SourceVolumePlan::new(&specification, ENGINE_ID).unwrap();

        assert_ne!(original.name(), different.name(),);
    }

    let different_engine = SourceVolumePlan::new(&specification(), "another-engine").unwrap();

    assert_ne!(original.name(), different_engine.name(),);
}

#[test]
fn identity_hash_has_unambiguous_field_boundaries() {
    let first = specification_for(
        AttemptIdentity::new("ab", "c", "worker", 1).unwrap(),
        "main",
        "main.py",
    );

    let second = specification_for(
        AttemptIdentity::new("a", "bc", "worker", 1).unwrap(),
        "main",
        "main.py",
    );

    let first = SourceVolumePlan::new(&first, ENGINE_ID).unwrap();

    let second = SourceVolumePlan::new(&second, ENGINE_ID).unwrap();

    assert_ne!(first.name(), second.name(),);
}

#[test]
fn changed_entry_point_does_not_allocate_new_volume_name() {
    let original = plan();

    let nested = specification_for(attempt(), "analysis", "models/analyse_é.py");

    let changed = SourceVolumePlan::new(&nested, ENGINE_ID).unwrap();

    assert_eq!(original.name(), changed.name(),);

    assert_ne!(original.labels(), changed.labels(),);

    assert!(!original.matches_specification(&nested));
}

#[test]
fn rejects_invalid_engine_identity() {
    let specification = specification();

    for invalid in [
        "",
        "../engine",
        "engine,readonly",
        "engine\nid",
        "engine/path",
    ] {
        assert_eq!(
            SourceVolumePlan::new(&specification, invalid,).unwrap_err(),
            SourceBindingError::InvalidEngineIdentity,
        );
    }
}

// ---------------------------------------------------------------------
// Source volume binding tests
// ---------------------------------------------------------------------

#[test]
fn accepts_exact_metadata_and_staging_receipt() {
    let plan = plan();

    let document = document_for(&plan);

    let binding = verify(&document).unwrap();

    assert_eq!(binding.plan().name(), plan.name(),);

    assert!(binding.matches_specification(&specification()));

    assert_eq!(
        binding.plan().archive_digest(),
        specification().source_digest(),
    );
}

#[test]
fn produces_only_fixed_read_only_workspace_mount() {
    let plan = plan();

    let binding = verify(&document_for(&plan)).unwrap();

    assert_eq!(
        binding.mount_argument(),
        format!(
            "type=volume,source={},target=/workspace,\
             volume-subpath=attempt-attempt-001/workspace,\
             readonly,volume-nocopy",
            plan.name(),
        ),
    );
}

#[test]
fn rejects_every_staging_receipt_substitution() {
    let original = plan();

    let bytes = serde_json::to_vec(&document_for(&original)).unwrap();

    for field in 0..7 {
        let plan = plan();

        let mut receipt = receipt_for(&plan);

        match field {
            0 => {
                receipt.attempt =
                    AttemptIdentity::new("execution-001", "attempt-001", "worker-001", 2).unwrap();
            }

            1 => {
                receipt.engine_id = "different-engine".to_owned();
            }

            2 => {
                receipt.volume_name = "different-volume".to_owned();
            }

            3 => {
                receipt.workspace_subpath = "../unexpected".to_owned();
            }

            4 => {
                receipt.archive_digest = format!("sha256:{}", "c".repeat(64));
            }

            5 => {
                receipt.entry_point_file_id = "analysis".to_owned();
            }

            6 => {
                receipt.entry_point_path = "models/analyse_é.py".to_owned();
            }

            _ => unreachable!(),
        }

        assert_eq!(
            verify_source_volume_document(&bytes, plan, &receipt,).unwrap_err(),
            SourceBindingError::ReceiptMismatch,
        );
    }
}

#[test]
fn rejects_wrong_volume_name_driver_and_scope() {
    for (field, invalid) in [
        ("Name", "another-volume"),
        ("Driver", "remote-driver"),
        ("Scope", "global"),
    ] {
        let mut document = document_for(&plan());

        document[field] = json!(invalid);

        assert!(matches!(
            verify(&document),
            Err(SourceBindingError::PolicyMismatch(_))
        ));
    }
}

#[test]
fn rejects_every_ownership_and_source_label_mismatch() {
    for label in [
        "io.quantdesk.purpose",
        "io.quantdesk.engine",
        "io.quantdesk.execution",
        "io.quantdesk.attempt",
        "io.quantdesk.worker",
        "io.quantdesk.fence",
        "io.quantdesk.source.digest",
        "io.quantdesk.source.entry-id",
        "io.quantdesk.source.entry-path",
    ] {
        let mut document = document_for(&plan());

        document["Labels"][label] = json!("unexpected");

        assert!(matches!(
            verify(&document),
            Err(SourceBindingError::PolicyMismatch(_))
        ));

        document["Labels"].as_object_mut().unwrap().remove(label);

        assert!(matches!(
            verify(&document),
            Err(SourceBindingError::InvalidResponse(_))
        ));
    }
}

#[test]
fn rejects_custom_driver_options() {
    for options in [
        json!({
            "type": "none",
            "o": "bind",
            "device": "/unexpected"
        }),
        json!({
            "type": "nfs",
            "device": ":/unexpected"
        }),
        json!({
            "o": "unexpected"
        }),
    ] {
        let mut document = document_for(&plan());

        document["Options"] = options;

        assert!(matches!(
            verify(&document),
            Err(SourceBindingError::PolicyMismatch(_))
        ));
    }

    let mut document = document_for(&plan());

    document["Options"] = json!({});

    assert!(verify(&document).is_ok());
}

#[test]
fn rejects_duplicate_unknown_and_malformed_labels() {
    let mut document = document_for(&plan());

    document["Labels"]["unexpected.label"] = json!("value");

    assert!(matches!(
        verify(&document),
        Err(SourceBindingError::InvalidResponse(_))
    ));

    let document = document_for(&plan());

    let bytes = serde_json::to_string(&document).unwrap();

    let duplicate = bytes.replacen(
        "\"Labels\":{",
        "\"Labels\":{\"io.quantdesk.fence\":\"1\",",
        1,
    );

    assert_ne!(duplicate, bytes,);

    let plan = plan();

    let receipt = receipt_for(&plan);

    assert!(matches!(
        verify_source_volume_document(duplicate.as_bytes(), plan, &receipt,),
        Err(SourceBindingError::InvalidResponse(_))
    ));
}

#[test]
fn rejects_invalid_volume_documents() {
    for invalid in [
        b"".as_slice(),
        b"null".as_slice(),
        b"[]".as_slice(),
        b"{}".as_slice(),
        b"{} {}".as_slice(),
        b"\xff".as_slice(),
    ] {
        let plan = plan();

        let receipt = receipt_for(&plan);

        assert!(matches!(
            verify_source_volume_document(invalid, plan, &receipt,),
            Err(SourceBindingError::InvalidResponse(_))
        ));
    }

    let mut document = document_for(&plan());

    document["Labels"] = json!([]);

    assert!(matches!(
        verify(&document),
        Err(SourceBindingError::InvalidResponse(_))
    ));
}

#[test]
fn binding_cannot_be_reused_for_another_specification() {
    let plan = plan();

    let binding = verify(&document_for(&plan)).unwrap();

    let other = specification_for(
        AttemptIdentity::new("execution-001", "attempt-001", "worker-001", 2).unwrap(),
        "main",
        "main.py",
    );

    assert!(!binding.matches_specification(&other));

    let nested = specification_for(attempt(), "analysis", "models/analyse_é.py");

    assert!(!binding.matches_specification(&nested));
}

// ---------------------------------------------------------------------
// Docker container creation tests
// ---------------------------------------------------------------------

mod container_creation {
    use super::*;

    use quantdesk_strategy_runner::runtime::attempt_cgroup::{AttemptCgroupPlan, CgroupDriver};

    use quantdesk_strategy_runner::runtime::docker_container::{
        CONTAINER_PURPOSE, CreationError, DockerContainerPlan, MQUEUE_TMPFS, OUTPUT_TMPFS,
        SCRATCH_TMPFS, SHM_TMPFS, expected_container_name,
    };

    fn container_plan() -> DockerContainerPlan {
        let source_plan = plan();

        let binding = verify(&document_for(&source_plan)).unwrap();

        DockerContainerPlan::new(&specification(), &binding).unwrap()
    }

    fn option_values<'a>(arguments: &'a [String], option: &str) -> Vec<&'a str> {
        arguments
            .windows(2)
            .filter(|pair| pair[0] == option)
            .map(|pair| pair[1].as_str())
            .collect()
    }

    #[test]
    fn derives_stable_fenced_container_name() {
        let first = container_plan();

        let second = container_plan();

        assert_eq!(first.name(), second.name(),);

        assert_eq!(first.name(), expected_container_name(&plan()),);

        let digest = first.name().strip_prefix("quantdesk-m05-sandbox-").unwrap();

        assert_eq!(digest.len(), 64,);

        assert!(
            digest
                .bytes()
                .all(|byte| { byte.is_ascii_digit() || matches!(byte, b'a'..=b'f') })
        );

        let different = specification_for(
            AttemptIdentity::new("execution-001", "attempt-001", "worker-001", 2).unwrap(),
            "main",
            "main.py",
        );

        let different_source = SourceVolumePlan::new(&different, ENGINE_ID).unwrap();

        assert_ne!(first.name(), expected_container_name(&different_source),);
    }

    #[test]
    fn rejects_mismatched_prepared_source() {
        let original = plan();

        let binding = verify(&document_for(&original)).unwrap();

        let different = specification_for(attempt(), "analysis", "models/analyse_é.py");

        assert_eq!(
            DockerContainerPlan::new(&different, &binding,).unwrap_err(),
            CreationError::InvalidBinding,
        );
    }

    #[test]
    fn generates_creation_only_command() {
        let plan = container_plan();

        let arguments = plan.arguments();

        assert_eq!(arguments[0], "container",);

        assert_eq!(arguments[1], "create",);

        assert_eq!(option_values(arguments, "--name",), vec![plan.name()],);

        assert_eq!(
            option_values(arguments, "--entrypoint",),
            vec!["/usr/local/bin/python3"],
        );

        assert_eq!(arguments[arguments.len() - 4], plan.image_id(),);

        assert_eq!(
            &arguments[arguments.len() - 3..],
            &[
                "-B".to_owned(),
                "-u".to_owned(),
                "/workspace/main.py".to_owned(),
            ],
        );

        assert!(!arguments.iter().any(|argument| {
            matches!(
                argument.as_str(),
                "run" | "start" | "exec" | "--rm" | "--interactive" | "--tty"
            )
        }));
    }

    #[test]
    fn requires_mandatory_creation_security_flags() {
        let plan = container_plan();

        let arguments = plan.arguments();

        for required in [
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
        ] {
            assert!(
                arguments.iter().any(|argument| argument == required),
                "Missing mandatory flag: {required}",
            );
        }

        for prohibited in [
            "--cap-add",
            "--device",
            "--gpus",
            "--privileged",
            "--network=host",
            "--pid=host",
            "--ipc=host",
            "--cgroupns=host",
            "--security-opt=seccomp=unconfined",
            "--volume",
            "-v",
            "--env-file",
            "--publish",
            "--use-api-socket",
        ] {
            assert!(
                !arguments.iter().any(|argument| {
                    argument == prohibited
                        || argument.starts_with(&format!("{prohibited}="))
                            && prohibited != "--privileged"
                }),
                "Prohibited option: {prohibited}",
            );
        }
    }

    #[test]
    fn applies_exact_resource_and_mount_configuration() {
        let plan = container_plan();

        let arguments = plan.arguments();

        for (option, expected) in [
            ("--user", "65532:65532"),
            ("--workdir", "/workspace"),
            ("--cpus", "4.000"),
            ("--memory", "4294967296"),
            ("--memory-swap", "4294967296"),
            ("--pids-limit", "32"),
            ("--shm-size", "1048576"),
        ] {
            assert_eq!(option_values(arguments, option,), vec![expected],);
        }

        let source_plan = super::plan();

        let expected_mount = format!(
            "type=volume,source={},target=/workspace,\
             volume-subpath=attempt-attempt-001/workspace,\
             readonly,volume-nocopy",
            source_plan.name(),
        );

        assert_eq!(
            option_values(arguments, "--mount",),
            vec![expected_mount.as_str()],
        );

        assert_eq!(
            option_values(arguments, "--tmpfs",),
            vec![OUTPUT_TMPFS, SCRATCH_TMPFS, SHM_TMPFS, MQUEUE_TMPFS],
        );
    }

    #[test]
    fn preserves_exact_environment_and_ownership_metadata() {
        let plan = container_plan();

        let specification = specification();

        let environment = option_values(plan.arguments(), "--env");

        let expected: Vec<String> = specification
            .environment_variables()
            .iter()
            .map(|(key, value)| format!("{key}={value}"))
            .collect();

        assert_eq!(
            environment,
            expected.iter().map(String::as_str).collect::<Vec<_>>(),
        );

        assert_eq!(plan.labels().len(), 13,);

        assert_eq!(plan.labels()["io.quantdesk.purpose"], CONTAINER_PURPOSE,);

        assert_eq!(plan.labels()["io.quantdesk.engine"], ENGINE_ID,);

        assert_eq!(plan.labels()["io.quantdesk.fence"], "1",);

        assert_eq!(
            plan.labels()["io.quantdesk.source.digest"],
            specification.source_digest(),
        );

        assert_eq!(
            plan.labels()["io.quantdesk.runtime.image"],
            specification.image_id(),
        );

        assert_eq!(
            plan.labels()["io.quantdesk.environment.digest"],
            specification.environment().digest,
        );

        let labels = option_values(plan.arguments(), "--label");

        assert_eq!(labels.len(), plan.labels().len(),);

        for (key, value) in plan.labels() {
            let expected = format!("{key}={value}");

            assert!(labels.contains(&expected.as_str()));
        }
    }

    // -----------------------------------------------------------------
    // Phase 6.4F.2C.1 — Attempt cgroup creation binding
    // -----------------------------------------------------------------

    #[test]
    fn binds_container_to_exact_attempt_cgroup() {
        let plan = container_plan();

        let source_plan = super::plan();

        let expected = AttemptCgroupPlan::new(&source_plan, CgroupDriver::CgroupFs).unwrap();

        assert_eq!(plan.cgroup_plan(), &expected,);

        assert_eq!(plan.cgroup_plan().driver(), CgroupDriver::CgroupFs,);

        assert_eq!(
            option_values(plan.arguments(), "--cgroup-parent",),
            vec![expected.docker_parent()],
        );

        assert_eq!(
            plan.cgroup_plan().kernel_parent().as_str(),
            plan.cgroup_plan().docker_parent(),
        );

        assert_eq!(
            plan.labels()
                .get("io.quantdesk.source.volume")
                .unwrap()
                .as_str(),
            plan.cgroup_plan().source_volume(),
        );

        assert!(plan.cgroup_plan().matches_source(&source_plan));
    }

    #[test]
    fn preserves_deterministic_cgroup_binding() {
        let first = container_plan();

        let second = container_plan();

        assert_eq!(first.cgroup_plan(), second.cgroup_plan(),);

        assert_eq!(first.cgroup_plan().attempt_digest().len(), 64,);

        // A different fence must never reuse
        // the original attempt cgroup.
        let different_specification = specification_for(
            AttemptIdentity::new("execution-001", "attempt-001", "worker-001", 2).unwrap(),
            "main",
            "main.py",
        );

        let different_source = SourceVolumePlan::new(&different_specification, ENGINE_ID).unwrap();

        let different_receipt = receipt_for(&different_source);

        let different_document = serde_json::to_vec(&document_for(&different_source)).unwrap();

        let different_binding = verify_source_volume_document(
            &different_document,
            different_source,
            &different_receipt,
        )
        .unwrap();

        let different_plan =
            DockerContainerPlan::new(&different_specification, &different_binding).unwrap();

        assert_ne!(
            first.cgroup_plan().attempt_digest(),
            different_plan.cgroup_plan().attempt_digest(),
        );

        assert_ne!(
            first.cgroup_plan().docker_parent(),
            different_plan.cgroup_plan().docker_parent(),
        );

        assert_ne!(
            first.cgroup_plan().kernel_parent(),
            different_plan.cgroup_plan().kernel_parent(),
        );
    }

    #[test]
    fn places_cgroup_parent_before_runtime_image() {
        let plan = container_plan();

        let arguments = plan.arguments();

        let parent_index = arguments
            .iter()
            .position(|value| value == "--cgroup-parent")
            .unwrap();

        let image_index = arguments.len() - 4;

        assert!(parent_index + 1 < image_index);

        assert_eq!(
            arguments[parent_index + 1],
            plan.cgroup_plan().docker_parent(),
        );

        assert_eq!(arguments[image_index], plan.image_id(),);

        assert_eq!(option_values(arguments, "--cgroup-parent",).len(), 1,);

        assert!(
            arguments[..image_index]
                .iter()
                .all(|argument| { !argument.starts_with("--cgroup-parent=") })
        );
    }

    // -----------------------------------------------------------------
    // Independent Docker container inspection
    // -----------------------------------------------------------------

    mod container_inspection {
        use super::*;

        use std::collections::BTreeMap;

        use quantdesk_strategy_runner::runtime::docker_container::DockerContainerPlan;
        use quantdesk_strategy_runner::runtime::docker_inspection::{
            InspectionError, InspectionExpectation, InspectionResult, ProcessObservation,
            verify_container_document, verify_container_observation,
        };
        use quantdesk_strategy_runner::runtime::script_gate::ScriptGateCommand;

        use quantdesk_strategy_runner::runtime::sandbox_lifecycle::SandboxIdentity;

        struct Fixture {
            plan: DockerContainerPlan,

            identity: SandboxIdentity,

            image_environment: Vec<String>,

            image_labels: BTreeMap<String, String>,
        }

        impl Fixture {
            fn new() -> Self {
                let source_plan = super::plan();

                let binding = super::verify(&document_for(&source_plan)).unwrap();

                let specification = specification();

                let plan = DockerContainerPlan::new(&specification, &binding).unwrap();

                let identity =
                    SandboxIdentity::new(specification.attempt().clone(), &"d".repeat(64)).unwrap();

                let mut image_environment: Vec<String> = specification
                    .environment_variables()
                    .iter()
                    .map(|(key, value)| format!("{key}={value}"))
                    .collect();

                image_environment.extend([
                    "PATH=/usr/local/bin:/usr/bin:/bin".to_owned(),
                    "LANG=C.UTF-8".to_owned(),
                    "PYTHON_VERSION=3.12.0".to_owned(),
                    format!("PYTHON_SHA256={}", "a".repeat(64),),
                    "GPG_KEY=fixture".to_owned(),
                ]);

                let image_labels = BTreeMap::from([
                    (
                        "io.quantdesk.environment.id".to_owned(),
                        "python-core".to_owned(),
                    ),
                    (
                        "io.quantdesk.environment.version".to_owned(),
                        "0.1.0".to_owned(),
                    ),
                    (
                        "io.quantdesk.base.reference".to_owned(),
                        format!("python@sha256:{}", "b".repeat(64),),
                    ),
                ]);

                Self {
                    plan,
                    identity,
                    image_environment,
                    image_labels,
                }
            }

            fn document(&self) -> Value {
                let mut labels = self.image_labels.clone();

                labels.extend(self.plan.labels().clone());

                let volume = &self.plan.labels()["io.quantdesk.source.volume"];

                let config = json!({
                    "Image": self.plan.image_id(),

                    "User": "65532:65532",

                    "WorkingDir": "/workspace",

                    "Hostname": "quantdesk-sandbox",

                    "Entrypoint": [
                        "/usr/local/bin/python3"
                    ],

                    "Cmd": [
                        "-B",
                        "-u",
                        "/workspace/main.py"
                    ],

                    "Env": self.image_environment,

                    "Labels": labels,

                    "Tty": false,

                    "OpenStdin": false,

                    "StdinOnce": false,

                    "AttachStdin": false,

                    "StopSignal": "SIGTERM",

                    "StopTimeout": 2,

                    "Healthcheck": {
                        "Test": ["NONE"]
                    },

                    "Volumes": null,

                    "ExposedPorts": null
                });

                let host = json!({
                    "Runtime": "runc",

                    "Privileged": false,

                    "ReadonlyRootfs": true,

                    "NetworkMode": "none",

                    "IpcMode": "private",

                    "CgroupnsMode": "private",

                    // Mandatory deterministic cgroup parent.
                    "CgroupParent":
                        self.plan.cgroup_plan().docker_parent(),

                    "PidMode": "",

                    "UTSMode": "",

                    "UsernsMode": "",

                    "NanoCpus": 4000000000_u64,

                    "Memory": 4294967296_u64,

                    "MemorySwap": 4294967296_u64,

                    "PidsLimit": 32,

                    "ShmSize": 1048576,

                    "CapDrop": ["ALL"],

                    "CapAdd": null,

                    "SecurityOpt": [
                        "no-new-privileges=true"
                    ],

                    "RestartPolicy": {
                        "Name": "no",
                        "MaximumRetryCount": 0
                    },

                    "LogConfig": {
                        "Type": "none",
                        "Config": {}
                    },

                    "AutoRemove": false,

                    "PublishAllPorts": false,

                    "Init": false,

                    "Binds": null,

                    "Devices": [],

                    "DeviceRequests": null,

                    "PortBindings": {},

                    "MaskedPaths": [
                        "/proc/kcore",
                        "/proc/keys",
                        "/proc/timer_list",
                        "/sys/firmware"
                    ],

                    "ReadonlyPaths": [
                        "/proc/bus",
                        "/proc/irq",
                        "/proc/sys",
                        "/proc/sysrq-trigger"
                    ],

                    "Mounts": [
                        {
                            "Type": "volume",

                            "Source": volume,

                            "Target": "/workspace",

                            "ReadOnly": true,

                            "VolumeOptions": {
                                "NoCopy": true,

                                "Subpath":
                                    "attempt-attempt-001/workspace"
                            }
                        }
                    ],

                    "Tmpfs": {
                        "/outputs":
                            "rw,nosuid,nodev,noexec,size=64m,nr_inodes=256,uid=65532,gid=65532,mode=0700",

                        "/scratch":
                            "rw,nosuid,nodev,noexec,size=128m,nr_inodes=512,uid=65532,gid=65532,mode=0700",
                        "/dev/shm":
                            "rw,nosuid,nodev,noexec,size=1m,nr_inodes=128,uid=65532,gid=65532,mode=0700",
                        "/dev/mqueue":
                            "ro,nosuid,nodev,noexec,size=4k,nr_inodes=1,uid=0,gid=0,mode=0555"
                    }
                });

                json!({
                    "Id":
                        self.identity.runtime_id(),

                    "Name":
                        format!(
                            "/{}",
                            self.plan.name(),
                        ),

                    "Image":
                        self.plan.image_id(),

                    "RestartCount": 0,

                    "Path":
                        "/usr/local/bin/python3",

                    "Args": [
                        "-B",
                        "-u",
                        "/workspace/main.py"
                    ],

                    "State": {
                        "Status": "created",

                        "Running": false,

                        "Paused": false,

                        "Restarting": false,

                        "OOMKilled": false,

                        "Dead": false,

                        "Pid": 0,

                        "ExitCode": 0,

                        "Error": "",

                        "StartedAt":
                            "0001-01-01T00:00:00Z",

                        "FinishedAt":
                            "0001-01-01T00:00:00Z"
                    },

                    "Config": config,

                    "HostConfig": host,

                    "Mounts": [
                        {
                            "Type": "volume",

                            "Name": volume,

                            "Driver": "local",

                            "Destination": "/workspace",

                            "RW": false
                        }
                    ],

                    "NetworkSettings": {
                        "Ports": {},

                        "Networks": {
                            "none": {}
                        }
                    }
                })
            }

            fn verify_bytes(&self, bytes: &[u8]) -> InspectionResult<()> {
                verify_container_document(
                    bytes,
                    InspectionExpectation {
                        plan: &self.plan,

                        identity: &self.identity,

                        image_environment: &self.image_environment,

                        image_labels: &self.image_labels,
                    },
                )
            }

            fn verify(&self, document: &Value) -> InspectionResult<()> {
                self.verify_bytes(&serde_json::to_vec(document).unwrap())
            }

            fn reject(&self, path: &str, replacement: Value) {
                let mut document = self.document();

                *document.pointer_mut(path).unwrap() = replacement;

                assert!(
                    self.verify(&document).is_err(),
                    "Unexpected acceptance: {path}",
                );
            }
        }

        fn gated_fixture_for(entry_id: &str, entry_path: &str) -> Fixture {
            let mut fixture = Fixture::new();

            let specification = crate::specification_for(crate::attempt(), entry_id, entry_path);

            let source_plan = SourceVolumePlan::new(&specification, ENGINE_ID).unwrap();

            let receipt = crate::receipt_for(&source_plan);

            let document = crate::document_for(&source_plan);

            let source = verify_source_volume_document(
                &serde_json::to_vec(&document).unwrap(),
                source_plan,
                &receipt,
            )
            .unwrap();

            fixture.plan =
                DockerContainerPlan::new_gated_reference(&specification, &source).unwrap();

            fixture
        }

        fn gated_fixture() -> Fixture {
            gated_fixture_for("main", "main.py")
        }

        fn gated_document(fixture: &Fixture) -> Value {
            let entry_path = &fixture.plan.labels()["io.quantdesk.source.entry-path"];

            let gate = ScriptGateCommand::from_relative_entry_point(entry_path).unwrap();

            let mut document = fixture.document();

            document["Path"] = json!(gate.executable());

            document["Args"] = json!(gate.arguments());

            document["Config"]["Entrypoint"] = json!([gate.executable()]);

            document["Config"]["Cmd"] = json!(gate.arguments());

            document
        }

        #[test]
        fn preserves_exact_gated_creation_configuration() {
            use quantdesk_strategy_runner::runtime::docker_container::ContainerLaunchMode;

            let direct = Fixture::new();
            let gated = gated_fixture();

            let gate = ScriptGateCommand::from_relative_entry_point("main.py").unwrap();

            assert_eq!(direct.plan.launch_mode(), ContainerLaunchMode::DirectScript,);

            assert_eq!(
                gated.plan.launch_mode(),
                ContainerLaunchMode::GatedReference,
            );

            // Changing launch configuration must not
            // allocate an alternative fenced resource.
            assert_eq!(direct.plan.name(), gated.plan.name(),);

            assert_eq!(direct.plan.cgroup_plan(), gated.plan.cgroup_plan(),);

            assert_eq!(direct.plan.labels(), gated.plan.labels(),);

            assert_eq!(direct.plan.image_id(), gated.plan.image_id(),);

            let arguments = gated.plan.arguments();

            let image_position = arguments
                .iter()
                .position(|value| value == gated.plan.image_id())
                .unwrap();

            assert_eq!(arguments[image_position - 2], "--entrypoint",);

            assert_eq!(arguments[image_position - 1], gate.executable(),);

            assert_eq!(&arguments[image_position + 1..], gate.arguments(),);

            // Every infrastructure option before the
            // immutable image must remain unchanged.
            let direct_arguments = direct.plan.arguments();

            let direct_image_position = direct_arguments
                .iter()
                .position(|value| value == direct.plan.image_id())
                .unwrap();

            assert_eq!(
                &arguments[..image_position],
                &direct_arguments[..direct_image_position],
            );
        }

        #[test]
        fn accepts_exact_gated_configuration() {
            let fixture = gated_fixture();

            fixture.verify(&gated_document(&fixture)).unwrap();
        }

        #[test]
        fn accepts_general_gated_nested_unicode_entry_point() {
            let fixture = gated_fixture_for("analysis", "models/analyse_é.py");

            let gate = ScriptGateCommand::from_relative_entry_point("models/analyse_é.py").unwrap();

            let arguments = fixture.plan.arguments();

            let image_position = arguments
                .iter()
                .position(|value| value == fixture.plan.image_id())
                .unwrap();

            assert_eq!(&arguments[image_position + 1..], gate.arguments(),);

            assert_eq!(
                fixture.plan.labels()["io.quantdesk.source.entry-id"],
                "analysis",
            );

            assert_eq!(
                fixture.plan.labels()["io.quantdesk.source.entry-path"],
                "models/analyse_é.py",
            );

            fixture.verify(&gated_document(&fixture)).unwrap();
        }

        #[test]
        fn rejects_general_gate_entry_point_substitution() {
            let fixture = gated_fixture_for("analysis", "models/analyse_é.py");

            let original = gated_document(&fixture);

            fixture.verify(&original).unwrap();

            let substituted = ScriptGateCommand::from_relative_entry_point("main.py").unwrap();

            // Substitution in either Docker representation
            // must independently be rejected.
            for field in ["/Args", "/Config/Cmd"] {
                let mut document = original.clone();

                *document.pointer_mut(field).unwrap() = json!(substituted.arguments());

                assert!(
                    fixture.verify(&document).is_err(),
                    "Unexpected acceptance: {field}",
                );
            }

            // Consistently substituting both representations
            // must not bypass the original entry-point binding.
            let mut document = original;

            document["Args"] = json!(substituted.arguments());

            document["Config"]["Cmd"] = json!(substituted.arguments());

            assert!(fixture.verify(&document).is_err(),);
        }

        #[test]
        fn rejects_general_gated_plan_with_mismatched_source_binding() {
            let selected_specification =
                crate::specification_for(crate::attempt(), "analysis", "models/analyse_é.py");

            let original_source_plan = crate::plan();

            let original_source =
                crate::verify(&crate::document_for(&original_source_plan)).unwrap();

            // Both selections belong to the same archive,
            // but the staging receipt binds the original
            // entry-point identity and path.
            //
            // General command support must not bypass
            // that existing source association.
            assert!(
        DockerContainerPlan::new_gated_reference(
            &selected_specification,
            &original_source,
        )
        .is_err(),
    );
        }

        #[test]
        fn rejects_direct_and_gated_configuration_substitution() {
            let direct = Fixture::new();
            let gated = gated_fixture();

            // A direct command cannot satisfy the gated
            // verification expectations.
            assert!(gated.verify(&direct.document()).is_err());

            // A gated command cannot satisfy the legacy
            // direct verification expectations.
            assert!(direct.verify(&gated_document(&gated)).is_err());

            let valid = gated_document(&gated);

            for (path, replacement) in [
                ("/Path", json!("/bin/sh")),
                ("/Args", json!(["-B", "-u", "/workspace/main.py"])),
                ("/Config/Entrypoint", json!(["/bin/sh"])),
                ("/Config/Cmd", json!(["-c", "print('unexpected')"])),
            ] {
                let mut modified = valid.clone();

                *modified.pointer_mut(path).unwrap() = replacement;

                assert!(
                    gated.verify(&modified).is_err(),
                    "Unexpected acceptance: {path}"
                );
            }

            // Even a one-character modification of the
            // embedded launcher must be rejected.
            let mut modified = valid.clone();

            let original = modified["Args"][7].as_str().unwrap().to_owned();

            modified["Args"][7] = json!(format!("{original}\n"));

            assert!(gated.verify(&modified).is_err());
        }

        #[test]
        fn rechecks_gated_configuration_during_process_observation() {
            use quantdesk_strategy_runner::runtime::docker_inspection::{
                ProcessObservation, verify_container_observation,
            };

            let fixture = gated_fixture();

            let mut document = gated_document(&fixture);

            let started_at = "2026-12-05T12:00:00Z";

            document["State"]["Status"] = json!("running");

            document["State"]["Running"] = json!(true);

            document["State"]["Pid"] = json!(1234);

            document["State"]["StartedAt"] = json!(started_at);

            let observe = |document: &Value| {
                verify_container_observation(
                    &serde_json::to_vec(document).unwrap(),
                    InspectionExpectation {
                        plan: &fixture.plan,
                        identity: &fixture.identity,
                        image_environment: &fixture.image_environment,
                        image_labels: &fixture.image_labels,
                    },
                )
            };

            assert!(matches!(
                observe(&document).unwrap(),
                ProcessObservation::Running { pid: 1234, .. }
            ));

            let mut substituted = document.clone();

            substituted["Config"]["Cmd"] = json!(["-B", "-u", "/workspace/main.py"]);

            assert!(observe(&substituted).is_err());

            document["State"]["Status"] = json!("exited");

            document["State"]["Running"] = json!(false);

            document["State"]["Pid"] = json!(0);

            document["State"]["ExitCode"] = json!(0);

            document["State"]["FinishedAt"] = json!("2026-12-05T12:00:01Z");

            assert!(matches!(
                observe(&document).unwrap(),
                ProcessObservation::Exited {
                    exit_code: 0,
                    oom_killed: false,
                    ..
                }
            ));

            document["Args"] = json!(["-B", "-u", "/workspace/main.py"]);

            assert!(observe(&document).is_err());
        }

        // -------------------------------------------------------------
        // Created-container acceptance
        // -------------------------------------------------------------

        #[test]
        fn accepts_expected_unstarted_container() {
            let fixture = Fixture::new();

            let document = fixture.document();

            assert_eq!(
                document
                    .pointer("/HostConfig/CgroupParent")
                    .and_then(Value::as_str),
                Some(fixture.plan.cgroup_plan().docker_parent()),
            );

            fixture.verify(&document).unwrap();
        }

        #[test]
        fn accepts_environment_and_tmpfs_order_changes() {
            let fixture = Fixture::new();

            let mut document = fixture.document();

            document["Config"]["Env"].as_array_mut().unwrap().reverse();

            document["HostConfig"]["Tmpfs"]["/outputs"] = json!(
                "mode=0700,gid=65532,uid=65532,nr_inodes=256,size=64m,noexec,nodev,nosuid,rw"
            );

            fixture.verify(&document).unwrap();
        }

        #[test]
        fn rejects_identity_and_fence_substitution() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/Id", json!("wrong")),
                ("/Name", json!("/wrong")),
                ("/Image", json!(format!("sha256:{}", "c".repeat(64)))),
                ("/Config/Labels/io.quantdesk.fence", json!("2")),
                (
                    "/Config/Labels/io.quantdesk.worker",
                    json!("another-worker"),
                ),
                ("/Config/Labels/io.quantdesk.source.digest", json!("wrong")),
            ] {
                fixture.reject(path, value);
            }
        }

        #[test]
        fn rejects_any_previous_or_current_launch() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/State/Status", json!("running")),
                ("/State/Running", json!(true)),
                ("/State/Paused", json!(true)),
                ("/State/Restarting", json!(true)),
                ("/State/OOMKilled", json!(true)),
                ("/State/Dead", json!(true)),
                ("/State/Pid", json!(42)),
                ("/State/ExitCode", json!(1)),
                ("/State/Error", json!("unexpected")),
                ("/RestartCount", json!(1)),
                ("/State/StartedAt", json!("2026-12-04T12:00:00Z")),
                ("/State/FinishedAt", json!("2026-12-04T12:00:01Z")),
            ] {
                fixture.reject(path, value);
            }
        }

        #[test]
        fn rejects_process_configuration_changes() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/Path", json!("/bin/sh")),
                ("/Args", json!(["-c", "unexpected"])),
                ("/Config/User", json!("0:0")),
                ("/Config/WorkingDir", json!("/tmp")),
                ("/Config/Entrypoint", json!(["/bin/sh"])),
                ("/Config/Cmd", json!(["/workspace/empty.py"])),
                ("/Config/Tty", json!(true)),
                ("/Config/OpenStdin", json!(true)),
                ("/Config/Healthcheck/Test", json!(["CMD", "unexpected"])),
                ("/Config/StopTimeout", json!(30)),
            ] {
                fixture.reject(path, value);
            }
        }

        #[test]
        fn rejects_extra_or_duplicate_environment() {
            let fixture = Fixture::new();

            for variable in [
                "PYTHONPATH=/unexpected",
                "LD_PRELOAD=/unexpected.so",
                "HOME=/scratch",
                "HOSTNAME=unexpected",
            ] {
                let mut document = fixture.document();

                document["Config"]["Env"]
                    .as_array_mut()
                    .unwrap()
                    .push(json!(variable));

                assert!(fixture.verify(&document).is_err());
            }

            let mut document = fixture.document();

            document["Config"]["Env"].as_array_mut().unwrap().pop();

            assert!(fixture.verify(&document).is_err());
        }

        // -------------------------------------------------------------
        // Resource and isolation policy
        // -------------------------------------------------------------

        #[test]
        fn rejects_resource_limit_changes() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/HostConfig/NanoCpus", json!(2000000000_u64)),
                ("/HostConfig/Memory", json!(2147483648_u64)),
                ("/HostConfig/MemorySwap", json!(-1)),
                ("/HostConfig/PidsLimit", json!(64)),
                ("/HostConfig/ShmSize", json!(67108864)),
            ] {
                fixture.reject(path, value);
            }
        }

        #[test]
        fn rejects_privilege_and_isolation_changes() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/HostConfig/Privileged", json!(true)),
                ("/HostConfig/ReadonlyRootfs", json!(false)),
                ("/HostConfig/PidMode", json!("host")),
                ("/HostConfig/IpcMode", json!("host")),
                ("/HostConfig/CgroupnsMode", json!("host")),
                ("/HostConfig/UsernsMode", json!("host")),
                ("/HostConfig/CapDrop", json!([])),
                ("/HostConfig/CapAdd", json!(["SYS_ADMIN"])),
                (
                    "/HostConfig/SecurityOpt",
                    json!(["no-new-privileges=true", "seccomp=unconfined"]),
                ),
                ("/HostConfig/MaskedPaths", json!([])),
                ("/HostConfig/ReadonlyPaths", json!([])),
                // Phase 6.4F.2C.1:
                // The configured parent must match
                // the original attempt exactly.
                ("/HostConfig/CgroupParent", json!("")),
                ("/HostConfig/CgroupParent", json!("/")),
                ("/HostConfig/CgroupParent", json!("/docker")),
                (
                    "/HostConfig/CgroupParent",
                    json!("/quantdesk/m05/unrelated"),
                ),
                ("/HostConfig/CgroupParent", json!(null)),
                ("/HostConfig/CgroupParent", json!(123)),
            ] {
                fixture.reject(path, value);
            }

            let original_parent = fixture.plan.cgroup_plan().docker_parent();

            fixture.reject(
                "/HostConfig/CgroupParent",
                json!(format!("{original_parent}/child")),
            );

            fixture.reject(
                "/HostConfig/CgroupParent",
                json!(format!("{original_parent}/")),
            );

            // A different fenced attempt must never
            // be accepted as the current parent.
            let different_specification = specification_for(
                AttemptIdentity::new("execution-001", "attempt-001", "worker-001", 2).unwrap(),
                "main",
                "main.py",
            );

            let different_source =
                SourceVolumePlan::new(&different_specification, ENGINE_ID).unwrap();

            let different_cgroup =
                AttemptCgroupPlan::new(&different_source, CgroupDriver::CgroupFs).unwrap();

            fixture.reject(
                "/HostConfig/CgroupParent",
                json!(different_cgroup.docker_parent()),
            );
        }

        #[test]
        fn rejects_source_mount_substitution() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/HostConfig/Mounts/0/ReadOnly", json!(false)),
                ("/HostConfig/Mounts/0/Source", json!("another-volume")),
                (
                    "/HostConfig/Mounts/0/VolumeOptions/Subpath",
                    json!("another-workspace"),
                ),
                ("/HostConfig/Mounts/0/VolumeOptions/NoCopy", json!(false)),
                ("/Mounts/0/RW", json!(true)),
                ("/Mounts/0/Driver", json!("another-driver")),
            ] {
                fixture.reject(path, value);
            }
        }

        #[test]
        fn rejects_unapproved_tmpfs_and_extra_mounts() {
            let fixture = Fixture::new();

            let mut document = fixture.document();

            document["HostConfig"]["Tmpfs"]["/tmp"] = json!("rw,size=1g");

            assert!(fixture.verify(&document).is_err());

            let mut document = fixture.document();

            document["HostConfig"]["Tmpfs"]["/outputs"] = json!("rw,size=1g");

            assert!(fixture.verify(&document).is_err());

            let mut document = fixture.document();

            document["Mounts"].as_array_mut().unwrap().push(json!({
                "Type": "bind",

                "Destination": "/unexpected",

                "RW": true
            }));

            assert!(fixture.verify(&document).is_err());
        }

        #[test]
        fn rejects_legacy_or_unbounded_shared_memory_configuration() {
            let fixture = Fixture::new();
            let mut document = fixture.document();
            document["HostConfig"]["Tmpfs"]
                .as_object_mut()
                .unwrap()
                .remove("/dev/shm");
            document["HostConfig"]["Tmpfs"]
                .as_object_mut()
                .unwrap()
                .remove("/dev/mqueue");
            assert!(fixture.verify(&document).is_err());
            let mut document = fixture.document();
            document["HostConfig"]["Tmpfs"]["/dev/shm"] = json!("rw,nosuid,nodev,noexec,size=1m");
            assert!(fixture.verify(&document).is_err());
            let mut document = fixture.document();
            document["HostConfig"]["Tmpfs"]["/dev/mqueue"] = json!("rw,size=4k");
            assert!(fixture.verify(&document).is_err());
        }

        #[test]
        fn rejects_extra_host_access_and_networking() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/HostConfig/Binds", json!(["/unexpected:/unexpected"])),
                (
                    "/HostConfig/Devices",
                    json!([
                        {
                            "PathOnHost": "/dev/example"
                        }
                    ]),
                ),
                (
                    "/HostConfig/DeviceRequests",
                    json!([
                        {
                            "Count": -1
                        }
                    ]),
                ),
                ("/HostConfig/NetworkMode", json!("host")),
                (
                    "/HostConfig/PortBindings",
                    json!({
                        "8080/tcp": []
                    }),
                ),
                (
                    "/NetworkSettings/Networks",
                    json!({
                        "bridge": {}
                    }),
                ),
                ("/HostConfig/RestartPolicy/Name", json!("always")),
                ("/HostConfig/LogConfig/Type", json!("json-file")),
                ("/HostConfig/AutoRemove", json!(true)),
            ] {
                fixture.reject(path, value);
            }
        }

        // -------------------------------------------------------------
        // Strict inspection document validation
        // -------------------------------------------------------------

        #[test]
        fn rejects_missing_or_malformed_required_fields() {
            let fixture = Fixture::new();

            let mut document = fixture.document();

            document["HostConfig"]
                .as_object_mut()
                .unwrap()
                .remove("Memory");

            assert!(fixture.verify(&document).is_err());

            fixture.reject("/HostConfig/Memory", json!("4294967296"));

            // CgroupParent is now mandatory.
            let mut document = fixture.document();

            document["HostConfig"]
                .as_object_mut()
                .unwrap()
                .remove("CgroupParent");

            assert_eq!(
                fixture.verify(&document),
                Err(InspectionError::PolicyMismatch("HostConfig.CgroupParent")),
            );

            for invalid in [
                b"".as_slice(),
                b"null".as_slice(),
                b"[]".as_slice(),
                b"{} {}".as_slice(),
                b"\xff".as_slice(),
            ] {
                assert_eq!(
                    fixture.verify_bytes(invalid).unwrap_err(),
                    InspectionError::InvalidResponse,
                );
            }
        }

        #[test]
        fn rejects_duplicate_json_keys_at_any_depth() {
            let fixture = Fixture::new();

            let valid = serde_json::to_string(&fixture.document()).unwrap();

            let duplicate = valid.replacen(
                "\"HostConfig\":{",
                "\"HostConfig\":{\"Memory\":4294967296,",
                1,
            );

            assert_ne!(valid, duplicate,);

            assert_eq!(
                fixture.verify_bytes(duplicate.as_bytes()).unwrap_err(),
                InspectionError::InvalidResponse,
            );

            let duplicate_label = valid.replacen(
                "\"Labels\":{",
                "\"Labels\":{\"io.quantdesk.fence\":\"1\",",
                1,
            );

            assert_ne!(valid, duplicate_label,);

            assert_eq!(
                fixture
                    .verify_bytes(duplicate_label.as_bytes())
                    .unwrap_err(),
                InspectionError::InvalidResponse,
            );

            // Even if the last duplicate property
            // contains the correct parent, the entire
            // document must be rejected.
            let duplicate_parent = valid.replacen(
                "\"HostConfig\":{",
                "\"HostConfig\":{\"CgroupParent\":\"/unrelated\",",
                1,
            );

            assert_ne!(valid, duplicate_parent,);

            assert_eq!(
                fixture
                    .verify_bytes(duplicate_parent.as_bytes())
                    .unwrap_err(),
                InspectionError::InvalidResponse,
            );
        }

        // -------------------------------------------------------------
        // Phase 6.4E — Process observation fixtures
        // -------------------------------------------------------------

        fn observe_process(
            fixture: &Fixture,
            document: &Value,
        ) -> InspectionResult<ProcessObservation> {
            verify_container_observation(
                &serde_json::to_vec(document).unwrap(),
                InspectionExpectation {
                    plan: &fixture.plan,

                    identity: &fixture.identity,

                    image_environment: &fixture.image_environment,

                    image_labels: &fixture.image_labels,
                },
            )
        }

        fn running_document(fixture: &Fixture) -> Value {
            let mut document = fixture.document();

            document["State"]["Status"] = json!("running");

            document["State"]["Running"] = json!(true);

            document["State"]["Pid"] = json!(1234);

            document["State"]["StartedAt"] = json!("2026-12-04T12:00:00.123456789Z");

            document
        }

        fn exited_document(fixture: &Fixture, exit_code: i32, oom_killed: bool) -> Value {
            let mut document = running_document(fixture);

            document["State"]["Status"] = json!("exited");

            document["State"]["Running"] = json!(false);

            document["State"]["Pid"] = json!(0);

            document["State"]["ExitCode"] = json!(exit_code);

            document["State"]["OOMKilled"] = json!(oom_killed);

            document["State"]["FinishedAt"] = json!("2026-12-04T12:00:01Z");

            document
        }

        // -------------------------------------------------------------
        // Independent process observation
        // -------------------------------------------------------------

        #[test]
        fn observes_never_started_container() {
            let fixture = Fixture::new();

            assert_eq!(
                observe_process(&fixture, &fixture.document(),).unwrap(),
                ProcessObservation::NeverStarted,
            );
        }

        #[test]
        fn observes_running_process() {
            let fixture = Fixture::new();

            assert_eq!(
                observe_process(&fixture, &running_document(&fixture),).unwrap(),
                ProcessObservation::Running {
                    pid: 1234,
                    started_at: "2026-12-04T12:00:00.123456789Z".to_owned(),
                    oom_killed: false,
                },
            );
        }

        #[test]
        fn preserves_running_oom_without_claiming_exit() {
            let fixture = Fixture::new();
            let mut document = running_document(&fixture);
            document["State"]["OOMKilled"] = json!(true);

            assert_eq!(
                observe_process(&fixture, &document).unwrap(),
                ProcessObservation::Running {
                    pid: 1234,
                    started_at: "2026-12-04T12:00:00.123456789Z".to_owned(),
                    oom_killed: true,
                }
            );

            // OOM is not an exemption from any ownership or state checks.
            document["State"]["Pid"] = json!(0);
            assert!(observe_process(&fixture, &document).is_err());
        }

        #[test]
        fn observes_immediate_exit_without_prior_running() {
            let fixture = Fixture::new();

            for code in [0, 1, 42, 143, 255] {
                assert_eq!(
                    observe_process(&fixture, &exited_document(&fixture, code, false,),).unwrap(),
                    ProcessObservation::Exited {
                        exit_code: code,

                        oom_killed: false,

                        started_at: "2026-12-04T12:00:00.123456789Z".to_owned(),
                    },
                );
            }
        }

        #[test]
        fn preserves_out_of_memory_exit_evidence() {
            let fixture = Fixture::new();

            assert_eq!(
                observe_process(&fixture, &exited_document(&fixture, 137, true,),).unwrap(),
                ProcessObservation::Exited {
                    exit_code: 137,

                    oom_killed: true,

                    started_at: "2026-12-04T12:00:00.123456789Z".to_owned(),
                },
            );
        }

        #[test]
        fn rejects_contradictory_running_state() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/State/Running", json!(false)),
                ("/State/Pid", json!(0)),
                ("/State/Pid", json!(-1)),
                ("/State/Paused", json!(true)),
                ("/State/Restarting", json!(true)),
                ("/State/Dead", json!(true)),
                ("/State/OOMKilled", json!("true")),
                ("/State/ExitCode", json!(1)),
                ("/RestartCount", json!(1)),
                ("/State/FinishedAt", json!("2026-12-04T12:00:01Z")),
                ("/State/Status", json!("paused")),
                ("/State/Error", json!("runtime failure")),
            ] {
                let mut document = running_document(&fixture);

                *document.pointer_mut(path).unwrap() = value;

                assert!(
                    observe_process(&fixture, &document,).is_err(),
                    "Accepted contradictory state: {path}",
                );
            }
        }

        #[test]
        fn rejects_contradictory_exit_state() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/State/Running", json!(true)),
                ("/State/Pid", json!(1234)),
                ("/State/ExitCode", json!(-1)),
                ("/State/ExitCode", json!(256)),
                ("/State/ExitCode", json!("0")),
                ("/State/FinishedAt", json!("0001-01-01T00:00:00Z")),
                ("/State/StartedAt", json!("0001-01-01T00:00:00Z")),
                ("/State/Status", json!("dead")),
            ] {
                let mut document = exited_document(&fixture, 0, false);

                *document.pointer_mut(path).unwrap() = value;

                assert!(
                    observe_process(&fixture, &document,).is_err(),
                    "Accepted contradictory exit: {path}",
                );
            }
        }

        #[test]
        fn rejects_invalid_launch_timestamps() {
            let fixture = Fixture::new();

            for timestamp in [
                "",
                "unknown",
                "0001-01-01T00:00:00Z",
                "2026-13-04T12:00:00Z",
                "2026-02-30T12:00:00Z",
                "2026-12-04T25:00:00Z",
                "2026-12-04T12:60:00Z",
                "2026-12-04T12:00:60Z",
                "2026-12-04T12:00:00.Z",
                "2026-12-04T12:00:00.1234567890Z",
                "2026-12-04T12:00:00",
            ] {
                let mut document = running_document(&fixture);

                document["State"]["StartedAt"] = json!(timestamp);

                assert!(
                    observe_process(&fixture, &document,).is_err(),
                    "Accepted invalid timestamp: {timestamp}",
                );
            }
        }

        // -------------------------------------------------------------
        // Phase 6.4F.2C.1 — Continuous cgroup policy verification
        // -------------------------------------------------------------

        #[test]
        fn rechecks_policy_during_process_observation() {
            let fixture = Fixture::new();

            for (path, value) in [
                ("/Id", json!("substituted")),
                ("/Config/Labels/io.quantdesk.fence", json!("99")),
                ("/HostConfig/Memory", json!(2147483648_u64)),
                ("/HostConfig/NetworkMode", json!("host")),
                ("/HostConfig/Mounts/0/ReadOnly", json!(false)),
                ("/HostConfig/CgroupnsMode", json!("host")),
                ("/HostConfig/CgroupParent", json!("/unrelated")),
                ("/HostConfig/CgroupParent", json!("")),
                ("/HostConfig/CgroupParent", json!(null)),
            ] {
                // Policy must remain valid while
                // the execution is running.
                let mut document = running_document(&fixture);

                *document.pointer_mut(path).unwrap() = value.clone();

                assert!(
                    observe_process(&fixture, &document,).is_err(),
                    "Accepted modified running policy: {path}",
                );

                // Process exit does not permit the
                // immutable policy to be weakened.
                let mut document = exited_document(&fixture, 0, false);

                *document.pointer_mut(path).unwrap() = value;

                assert!(
                    observe_process(&fixture, &document,).is_err(),
                    "Accepted modified exited policy: {path}",
                );
            }

            // Verify that missing parent evidence is
            // rejected in every supported process state.
            for mut document in [
                fixture.document(),
                running_document(&fixture),
                exited_document(&fixture, 0, false),
            ] {
                document["HostConfig"]
                    .as_object_mut()
                    .unwrap()
                    .remove("CgroupParent");

                assert_eq!(
                    observe_process(&fixture, &document,),
                    Err(InspectionError::PolicyMismatch("HostConfig.CgroupParent")),
                );
            }
        }
    }
}
