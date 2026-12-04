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
        &format!("sha256:{}", "b".repeat(64),),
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

#[test]
fn derives_stable_volume_name() {
    let first = plan();
    let second = plan();

    assert_eq!(first.name(), second.name());

    let digest = first.name().strip_prefix("quantdesk-m05-source-").unwrap();

    assert_eq!(digest.len(), 64);

    assert!(
        digest
            .bytes()
            .all(|byte| { byte.is_ascii_digit() || matches!(byte, b'a'..=b'f') })
    );

    assert_eq!(first.subpath(), "attempt-attempt-001/workspace");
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

        assert_ne!(original.name(), different.name());
    }

    let different_engine = SourceVolumePlan::new(&specification(), "another-engine").unwrap();

    assert_ne!(original.name(), different_engine.name());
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

    assert_ne!(first.name(), second.name());
}

#[test]
fn changed_entry_point_does_not_allocate_new_volume_name() {
    let original = plan();

    let nested = specification_for(attempt(), "analysis", "models/analyse_é.py");

    let changed = SourceVolumePlan::new(&nested, ENGINE_ID).unwrap();

    assert_eq!(original.name(), changed.name());

    assert_ne!(original.labels(), changed.labels());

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
            SourceBindingError::InvalidEngineIdentity
        );
    }
}

#[test]
fn accepts_exact_metadata_and_staging_receipt() {
    let plan = plan();
    let document = document_for(&plan);

    let binding = verify(&document).unwrap();

    assert_eq!(binding.plan().name(), plan.name());

    assert!(binding.matches_specification(&specification()));

    assert_eq!(
        binding.plan().archive_digest(),
        specification().source_digest()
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
        )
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

            1 => receipt.engine_id = "different-engine".to_owned(),

            2 => receipt.volume_name = "different-volume".to_owned(),

            3 => receipt.workspace_subpath = "../unexpected".to_owned(),

            4 => receipt.archive_digest = format!("sha256:{}", "c".repeat(64)),

            5 => receipt.entry_point_file_id = "analysis".to_owned(),

            6 => receipt.entry_point_path = "models/analyse_é.py".to_owned(),

            _ => unreachable!(),
        }

        assert_eq!(
            verify_source_volume_document(&bytes, plan, &receipt,).unwrap_err(),
            SourceBindingError::ReceiptMismatch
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

    assert_ne!(duplicate, bytes);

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

mod container_creation {
    use super::*;

    use quantdesk_strategy_runner::runtime::docker_container::{
        CONTAINER_PURPOSE, CreationError, DockerContainerPlan, OUTPUT_TMPFS, SCRATCH_TMPFS,
        expected_container_name,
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

        assert_eq!(first.name(), second.name());

        assert_eq!(first.name(), expected_container_name(&plan()));

        let digest = first.name().strip_prefix("quantdesk-m05-sandbox-").unwrap();

        assert_eq!(digest.len(), 64);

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

        assert_eq!(arguments[0], "container");

        assert_eq!(arguments[1], "create");

        assert_eq!(option_values(arguments, "--name",), vec![plan.name()]);

        assert_eq!(
            option_values(arguments, "--entrypoint",),
            vec!["/usr/local/bin/python3"]
        );

        assert_eq!(arguments[arguments.len() - 4], plan.image_id());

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
        }),);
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
                arguments.iter().any(|argument| { argument == required }),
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
            ("--cpus", "1.000"),
            ("--memory", "1073741824"),
            ("--memory-swap", "1073741824"),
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
            vec![OUTPUT_TMPFS, SCRATCH_TMPFS,],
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

        assert_eq!(plan.labels().len(), 13);

        assert_eq!(plan.labels()["io.quantdesk.purpose"], CONTAINER_PURPOSE);

        assert_eq!(plan.labels()["io.quantdesk.engine"], ENGINE_ID);

        assert_eq!(plan.labels()["io.quantdesk.fence"], "1");

        assert_eq!(
            plan.labels()["io.quantdesk.source.digest"],
            specification.source_digest()
        );

        assert_eq!(
            plan.labels()["io.quantdesk.runtime.image"],
            specification.image_id()
        );

        assert_eq!(
            plan.labels()["io.quantdesk.environment.digest"],
            specification.environment().digest
        );

        let labels = option_values(plan.arguments(), "--label");

        assert_eq!(labels.len(), plan.labels().len());

        for (key, value) in plan.labels() {
            let expected = format!("{key}={value}");

            assert!(labels.contains(&expected.as_str()));
        }
    }
}
