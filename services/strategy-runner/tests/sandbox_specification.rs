use quantdesk_strategy_runner::runtime::sandbox_lifecycle::AttemptIdentity;

use quantdesk_strategy_runner::runtime::sandbox_specification::{
    ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
    EnvironmentIdentity, LaunchRequest, POLICY_VERSION, PYTHON_EXECUTABLE, REQUIRED_CAPABILITIES,
    REQUIRED_ISOLATION, RESOURCE_PROFILE_ID, ResourceLimits, SANDBOX_GID, SANDBOX_UID,
    STANDARD_SCRIPT_LIMITS, SandboxSpecification, SourceSelection, SpecificationError,
    SpecificationResult,
};

use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, validate_source_archive,
};

use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;

use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

use serde_json::{Value, json};

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

const SOURCE_DIGEST: &str = concat!(
    "sha256:",
    "cf16c7aaa90d0722350d38da60ecb9f9f",
    "539b580ab7d59449ea946d2ce931c45"
);

// Test-only environment and image identities.
// These values do not identify actual approved images.

const ENVIRONMENT_DIGEST: &str = concat!(
    "sha256:",
    "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
    "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
);

const IMAGE_ID: &str = concat!(
    "sha256:",
    "cccccccccccccccccccccccccccccccc",
    "cccccccccccccccccccccccccccccccc"
);

fn environment_identity() -> EnvironmentIdentity {
    EnvironmentIdentity {
        profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

        environment_id: ENVIRONMENT_ID.to_owned(),

        version: ENVIRONMENT_VERSION.to_owned(),

        digest: ENVIRONMENT_DIGEST.to_owned(),

        python_version: "3.12.0".to_owned(),
    }
}

fn approved_environment() -> ApprovedEnvironment {
    ApprovedEnvironment::new(environment_identity(), IMAGE_ID).unwrap()
}

fn attempt() -> AttemptIdentity {
    AttemptIdentity::new("execution-001", "attempt-001", "worker-linux-001", 1).unwrap()
}

fn request<'a>(environment: &'a EnvironmentIdentity, parameters: &'a Value) -> LaunchRequest<'a> {
    LaunchRequest {
        attempt: attempt(),

        mode: "SCRIPT",

        source: SourceSelection {
            archive_digest: SOURCE_DIGEST,
            entry_point_file_id: "main",
            entry_point_path: "main.py",
        },

        environment,

        resource_profile_id: RESOURCE_PROFILE_ID,

        policy_version: POLICY_VERSION,

        limits: STANDARD_SCRIPT_LIMITS,

        parameters,

        datasets: &[],

        required_capabilities: &REQUIRED_CAPABILITIES,
    }
}

fn build(
    request: LaunchRequest<'_>,
    approved: &ApprovedEnvironment,
) -> SpecificationResult<SandboxSpecification> {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    SandboxSpecification::new(request, approved, &workspace)
}

fn valid_specification() -> SandboxSpecification {
    let approved = approved_environment();
    let parameters = json!({});

    build(request(approved.identity(), &parameters), &approved).unwrap()
}

#[test]
fn creates_valid_script_specification() {
    let specification = valid_specification();

    assert_eq!(specification.attempt(), &attempt());

    assert_eq!(specification.mode(), "SCRIPT");

    assert_eq!(specification.source_digest(), SOURCE_DIGEST);

    assert_eq!(specification.entry_point_file_id(), "main");

    assert_eq!(specification.entry_point_path(), "main.py");

    assert_eq!(specification.resource_profile_id(), "standard");

    assert_eq!(specification.policy_version(), "mvp-002");
}

#[test]
fn uses_fixed_python_command_vector() {
    let specification = valid_specification();

    assert_eq!(
        specification.argv(),
        [PYTHON_EXECUTABLE, "-B", "-u", "/workspace/main.py",]
    );

    assert_eq!(specification.absolute_entry_point(), "/workspace/main.py");

    assert_eq!(specification.working_directory(), "/workspace");
}

#[test]
fn resolves_nested_unicode_entry_point() {
    let approved = approved_environment();
    let parameters = json!({});

    let mut launch = request(approved.identity(), &parameters);

    launch.source.entry_point_file_id = "analysis";

    launch.source.entry_point_path = "models/analyse_é.py";

    let specification = build(launch, &approved).unwrap();

    assert_eq!(
        specification.argv(),
        [
            PYTHON_EXECUTABLE,
            "-B",
            "-u",
            "/workspace/models/analyse_é.py",
        ]
    );

    assert_eq!(specification.entry_point_file_id(), "analysis");
}

#[test]
fn preserves_exact_standard_resource_limits() {
    let specification = valid_specification();

    let expected = ResourceLimits {
        cpu_millicores: 4000,
        memory_bytes: 4_294_967_296,
        wall_time_ms: 60_000,
        max_processes: 32,
        writable_bytes: 268_435_456,
        max_writable_files: 1024,
        max_output_bytes: 1_048_576,
        max_dataset_bytes: 0,
        max_dataset_count: 0,
        max_artifact_bytes: 0,
        max_artifact_file_bytes: 0,
        max_artifact_count: 0,
    };

    assert_eq!(specification.limits(), expected);
}

#[test]
fn requires_all_mandatory_isolation_controls() {
    let specification = valid_specification();

    let policy = specification.isolation();

    assert_eq!(policy, REQUIRED_ISOLATION);

    assert_eq!(policy.uid, SANDBOX_UID);
    assert_eq!(policy.gid, SANDBOX_GID);

    assert!(policy.network_disabled);

    assert!(policy.read_only_root);
    assert!(policy.read_only_workspace);
    assert!(policy.read_only_inputs);
    assert!(policy.read_only_datasets);

    assert!(policy.drop_all_capabilities);
    assert!(policy.no_new_privileges);
    assert!(policy.seccomp_required);

    assert!(policy.private_pid_namespace);
    assert!(policy.private_ipc_namespace);
    assert!(policy.private_cgroup_namespace);

    assert!(policy.swap_disabled);
    assert!(policy.restart_disabled);

    assert!(!policy.privileged);
    assert!(!policy.arbitrary_host_mounts);
    assert!(!policy.host_credentials);
    assert!(!policy.host_device_access);
    assert!(!policy.runtime_socket_access);
    assert!(!policy.inherited_host_environment);
    assert!(!policy.gpu_access);
}

#[test]
fn defines_exact_logical_filesystem_paths() {
    let specification = valid_specification();

    assert_eq!(
        specification.read_only_paths(),
        ["/workspace", "/inputs", "/datasets",]
    );

    assert_eq!(specification.writable_paths(), ["/outputs", "/scratch",]);
}

#[test]
fn provides_fixed_python_environment() {
    let specification = valid_specification();

    let variables = specification.environment_variables();

    for expected in [
        ("PYTHONUNBUFFERED", "1"),
        ("PYTHONDONTWRITEBYTECODE", "1"),
        ("PYTHONNOUSERSITE", "1"),
        ("PYTHONUTF8", "1"),
        ("HOME", "/scratch"),
        ("TMPDIR", "/scratch"),
        ("TMP", "/scratch"),
        ("TEMP", "/scratch"),
        ("XDG_CACHE_HOME", "/scratch/.cache"),
        ("XDG_CONFIG_HOME", "/scratch/.config"),
        ("XDG_DATA_HOME", "/scratch/.local/share"),
        ("PIP_NO_INDEX", "1"),
        ("PIP_DISABLE_PIP_VERSION_CHECK", "1"),
    ] {
        assert!(
            variables.contains(&expected),
            "Missing fixed environment variable: {}",
            expected.0
        );
    }

    assert_eq!(variables.len(), 13);

    for (name, _) in variables {
        assert!(!name.starts_with("QD_"));
        assert!(!name.starts_with("POSTGRES_"));
        assert!(!name.starts_with("KC_"));
        assert!(!name.starts_with("KEYCLOAK_"));
        assert!(!name.starts_with("CONNECTIONSTRINGS"));
    }
}

#[test]
fn distinguishes_environment_digest_and_image_identity() {
    let specification = valid_specification();

    assert_eq!(specification.environment().digest, ENVIRONMENT_DIGEST);

    assert_eq!(specification.image_id(), IMAGE_ID);

    assert_ne!(specification.environment().digest, specification.image_id());
}

#[test]
fn rejects_mutable_or_invalid_image_references() {
    for invalid in [
        "",
        "latest",
        "python:3.12",
        "quantdesk-python-core:0.1.0",
        "sha256:abc",
        "../image",
    ] {
        let error = ApprovedEnvironment::new(environment_identity(), invalid).unwrap_err();

        assert_eq!(error, SpecificationError::InvalidImageIdentity);
    }
}

#[test]
fn rejects_noncanonical_environment_digest() {
    for invalid in [
        "",
        "latest",
        "sha256:abc",
        concat!(
            "sha256:",
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"
        ),
        concat!(
            "sha256:",
            "gggggggggggggggggggggggggggggggg",
            "gggggggggggggggggggggggggggggggg"
        ),
    ] {
        let mut identity = environment_identity();

        identity.digest = invalid.to_owned();

        let error = ApprovedEnvironment::new(identity, IMAGE_ID).unwrap_err();

        assert_eq!(error, SpecificationError::InvalidEnvironmentDigest);
    }
}

#[test]
fn rejects_unsupported_environment_configuration() {
    let mut identity = environment_identity();

    identity.profile_id = "python-custom".to_owned();

    assert_eq!(
        ApprovedEnvironment::new(identity, IMAGE_ID,).unwrap_err(),
        SpecificationError::UnsupportedEnvironment
    );

    let mut identity = environment_identity();

    identity.environment_id = "python-untrusted".to_owned();

    assert_eq!(
        ApprovedEnvironment::new(identity, IMAGE_ID,).unwrap_err(),
        SpecificationError::UnsupportedEnvironment
    );

    let mut identity = environment_identity();

    identity.version = "latest".to_owned();

    assert_eq!(
        ApprovedEnvironment::new(identity, IMAGE_ID,).unwrap_err(),
        SpecificationError::UnsupportedEnvironment
    );
}

#[test]
fn requires_exact_supported_python_patch_version() {
    for valid in ["3.12.0", "3.12.9", "3.12.15"] {
        let mut identity = environment_identity();

        identity.python_version = valid.to_owned();

        assert!(ApprovedEnvironment::new(identity, IMAGE_ID,).is_ok());
    }

    for invalid in [
        "",
        "3.12",
        "3.11.0",
        "3.13.0",
        "3.12.x",
        "3.12.01",
        "3.12.+1",
        "3.12.1rc1",
        "3.12.1 ",
    ] {
        let mut identity = environment_identity();

        identity.python_version = invalid.to_owned();

        assert_eq!(
            ApprovedEnvironment::new(identity, IMAGE_ID,).unwrap_err(),
            SpecificationError::UnsupportedPythonVersion
        );
    }
}

#[test]
fn rejects_job_environment_substitution() {
    let approved = approved_environment();
    let parameters = json!({});

    let mut requested = environment_identity();

    requested.digest = IMAGE_ID.to_owned();

    let error = build(request(&requested, &parameters), &approved).unwrap_err();

    assert_eq!(error, SpecificationError::EnvironmentMismatch);

    requested = environment_identity();

    requested.python_version = "3.12.1".to_owned();

    assert_eq!(
        build(request(&requested, &parameters), &approved,).unwrap_err(),
        SpecificationError::EnvironmentMismatch
    );
}

#[test]
fn rejects_unavailable_execution_modes() {
    let approved = approved_environment();
    let parameters = json!({});

    for mode in [
        "",
        "script",
        "RESEARCH",
        "MODEL",
        "BACKTEST",
        "SIMULATION",
        "SHELL",
    ] {
        let mut launch = request(approved.identity(), &parameters);

        launch.mode = mode;

        assert_eq!(
            build(launch, &approved).unwrap_err(),
            SpecificationError::UnsupportedMode
        );
    }
}

#[test]
fn rejects_unavailable_resource_profiles() {
    let approved = approved_environment();
    let parameters = json!({});

    for profile in ["", "research", "compute", "custom"] {
        let mut launch = request(approved.identity(), &parameters);

        launch.resource_profile_id = profile;

        assert_eq!(
            build(launch, &approved).unwrap_err(),
            SpecificationError::UnsupportedResourceProfile
        );
    }
}

#[test]
fn rejects_unavailable_policy_versions() {
    let approved = approved_environment();
    let parameters = json!({});

    for version in ["", "mvp-000", "mvp-001", "latest"] {
        let mut launch = request(approved.identity(), &parameters);

        launch.policy_version = version;

        assert_eq!(
            build(launch, &approved).unwrap_err(),
            SpecificationError::UnsupportedPolicyVersion
        );
    }
}

#[test]
fn rejects_changes_to_every_resolved_resource_limit() {
    let approved = approved_environment();
    let parameters = json!({});

    let standard = STANDARD_SCRIPT_LIMITS;

    let modifications = [
        ResourceLimits {
            cpu_millicores: 2000,
            ..standard
        },
        ResourceLimits {
            memory_bytes: 2_147_483_648,
            ..standard
        },
        ResourceLimits {
            wall_time_ms: 300_000,
            ..standard
        },
        ResourceLimits {
            max_processes: 64,
            ..standard
        },
        ResourceLimits {
            writable_bytes: 536_870_912,
            ..standard
        },
        ResourceLimits {
            max_writable_files: 2048,
            ..standard
        },
        ResourceLimits {
            max_output_bytes: 2_097_152,
            ..standard
        },
        ResourceLimits {
            max_dataset_bytes: 1,
            ..standard
        },
        ResourceLimits {
            max_dataset_count: 1,
            ..standard
        },
        ResourceLimits {
            max_artifact_bytes: 1,
            ..standard
        },
        ResourceLimits {
            max_artifact_file_bytes: 1,
            ..standard
        },
        ResourceLimits {
            max_artifact_count: 1,
            ..standard
        },
        ResourceLimits {
            memory_bytes: 0,
            ..standard
        },
        ResourceLimits {
            cpu_millicores: 500,
            ..standard
        },
    ];

    for limits in modifications {
        let mut launch = request(approved.identity(), &parameters);

        launch.limits = limits;

        assert_eq!(
            build(launch, &approved).unwrap_err(),
            SpecificationError::ResourceLimitsMismatch
        );
    }
}

#[test]
fn rejects_nonempty_or_invalid_parameters() {
    let approved = approved_environment();

    for parameters in [
        json!(null),
        json!([]),
        json!(1),
        json!(""),
        json!({"seed": 42}),
        json!({"lookback": 20}),
    ] {
        assert_eq!(
            build(request(approved.identity(), &parameters,), &approved,).unwrap_err(),
            SpecificationError::ParametersDisabled
        );
    }
}

#[test]
fn rejects_dataset_inputs() {
    let approved = approved_environment();
    let parameters = json!({});

    let datasets = [json!({
        "datasetId": "dataset-001",
        "alias": "market_data",
    })];

    let mut launch = request(approved.identity(), &parameters);

    launch.datasets = &datasets;

    assert_eq!(
        build(launch, &approved).unwrap_err(),
        SpecificationError::DatasetsDisabled
    );
}

#[test]
fn accepts_required_capabilities_in_any_order() {
    let approved = approved_environment();
    let parameters = json!({});

    let capabilities = ["cancellation", "python-entrypoint", "process-output"];

    let mut launch = request(approved.identity(), &parameters);

    launch.required_capabilities = &capabilities;

    let specification = build(launch, &approved).unwrap();

    assert_eq!(
        specification.capabilities(),
        REQUIRED_CAPABILITIES.as_slice()
    );
}

#[test]
fn rejects_missing_duplicate_and_extra_capabilities() {
    let approved = approved_environment();
    let parameters = json!({});

    let cases: &[&[&str]] = &[
        &[],
        &["python-entrypoint", "process-output"],
        &["python-entrypoint", "python-entrypoint", "cancellation"],
        &["python-entrypoint", "process-output", "dataset-inputs"],
        &[
            "python-entrypoint",
            "process-output",
            "cancellation",
            "structured-parameters",
        ],
    ];

    for capabilities in cases {
        let mut launch = request(approved.identity(), &parameters);

        launch.required_capabilities = capabilities;

        assert_eq!(
            build(launch, &approved).unwrap_err(),
            SpecificationError::CapabilityMismatch
        );
    }
}

#[test]
fn rejects_source_archive_substitution() {
    let approved = approved_environment();
    let parameters = json!({});

    let mut launch = request(approved.identity(), &parameters);

    launch.source.archive_digest = ENVIRONMENT_DIGEST;

    assert_eq!(
        build(launch, &approved).unwrap_err(),
        SpecificationError::SourceDigestMismatch
    );
}

#[test]
fn rejects_entry_point_substitution() {
    let approved = approved_environment();
    let parameters = json!({});

    for (id, path) in [
        ("main", "empty.py"),
        ("main", "MAIN.py"),
        ("main", "../main.py"),
        ("main", "/workspace/main.py"),
        ("missing", "main.py"),
        ("requirements", "requirements.txt"),
        ("models", "models"),
    ] {
        let mut launch = request(approved.identity(), &parameters);

        launch.source.entry_point_file_id = id;

        launch.source.entry_point_path = path;

        assert_eq!(
            build(launch, &approved).unwrap_err(),
            SpecificationError::EntryPointMismatch
        );
    }
}

#[test]
fn specification_owns_its_validated_configuration() {
    let specification = {
        let approved = approved_environment();
        let parameters = json!({});

        build(request(approved.identity(), &parameters), &approved).unwrap()
    };

    // The original request, archive and trusted
    // configuration values are no longer in scope.

    assert_eq!(specification.source_digest(), SOURCE_DIGEST);

    assert_eq!(specification.image_id(), IMAGE_ID);

    assert_eq!(specification.argv()[3], "/workspace/main.py");
}

#[test]
fn native_workspace_binds_only_a_saved_directory() {
    use quantdesk_strategy_runner::runtime::sandbox_specification::NATIVE_WORKSPACE_POLICY;
    let approved = approved_environment();
    let parameters = json!({});
    let mut launch = request(approved.identity(), &parameters);
    launch.policy_version = NATIVE_WORKSPACE_POLICY;
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();
    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();
    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();
    let workspace = validate_workspace_paths(&hierarchy).unwrap();
    let mut specification = SandboxSpecification::new(launch, &approved, &workspace).unwrap();
    assert_eq!(specification.policy_version(), NATIVE_WORKSPACE_POLICY);
    assert!(specification.native_workspace());
    specification.bind_working_directory(&workspace, "models").unwrap();
    assert_eq!(specification.working_directory(), "/workspace/models");
    assert!(specification.bind_working_directory(&workspace, "../models").is_err());
    assert!(specification.bind_working_directory(&workspace, "main.py").is_err());
    let mut legacy = valid_specification();
    assert!(legacy.bind_working_directory(&workspace, "models").is_err());
}
