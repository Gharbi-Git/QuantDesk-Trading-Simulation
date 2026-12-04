use quantdesk_strategy_runner::runtime::docker_engine::EngineArchitecture;

use quantdesk_strategy_runner::runtime::docker_image::{
    ImageError, ImageResult, VerifiedImage, verify_image_document,
};

use quantdesk_strategy_runner::runtime::sandbox_specification::{
    ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
    EnvironmentIdentity,
};

use serde_json::{Value, json};

const IMAGE_ID: &str = concat!(
    "sha256:",
    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
);

const ENVIRONMENT_DIGEST: &str = concat!(
    "sha256:",
    "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
    "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
);

const BASE_REFERENCE: &str = concat!(
    "python@sha256:",
    "cccccccccccccccccccccccccccccccc",
    "cccccccccccccccccccccccccccccccc"
);

const PYTHON_VERSION: &str = "3.12.15";

fn approved_environment() -> ApprovedEnvironment {
    ApprovedEnvironment::new(
        EnvironmentIdentity {
            profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

            environment_id: ENVIRONMENT_ID.to_owned(),

            version: ENVIRONMENT_VERSION.to_owned(),

            digest: ENVIRONMENT_DIGEST.to_owned(),

            python_version: PYTHON_VERSION.to_owned(),
        },
        IMAGE_ID,
    )
    .unwrap()
}

/// Synthetic inspection document.
///
/// These image IDs, source checksums and layer
/// digests are test values, not approved images.
fn image() -> Value {
    json!({
        "Id": IMAGE_ID,
        "Os": "linux",
        "Architecture": "amd64",

        "Config": {
            "User": "65532:65532",
            "WorkingDir": "/workspace",

            "Entrypoint": [
                "/usr/local/bin/python3",
                "-B",
                "-u"
            ],

            "Cmd": ["--version"],

            "Env": [
                "PATH=/usr/local/bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin",
                "LANG=C.UTF-8",
                "GPG_KEY=7169605F62C751356D054A26A821E680E5FA6305",
                "PYTHON_VERSION=3.12.15",
                format!("PYTHON_SHA256={}", "d".repeat(64)),

                "PYTHONUNBUFFERED=1",
                "PYTHONDONTWRITEBYTECODE=1",
                "PYTHONNOUSERSITE=1",
                "PYTHONUTF8=1",

                "HOME=/scratch",
                "TMPDIR=/scratch",
                "TMP=/scratch",
                "TEMP=/scratch",

                "XDG_CACHE_HOME=/scratch/.cache",
                "XDG_CONFIG_HOME=/scratch/.config",
                "XDG_DATA_HOME=/scratch/.local/share",

                "PIP_NO_INDEX=1",
                "PIP_DISABLE_PIP_VERSION_CHECK=1"
            ],

            "Labels": {
                "io.quantdesk.environment.id":
                    "python-core",

                "io.quantdesk.environment.version":
                    "0.1.0",

                "io.quantdesk.base.reference":
                    BASE_REFERENCE
            },

            "Volumes": null,
            "ExposedPorts": null,
            "Healthcheck": null,
            "OnBuild": null,
            "Shell": null,
            "StopSignal": "",
            "ArgsEscaped": false,
            "Tty": false,
            "OpenStdin": false,
            "AttachStdin": false,
            "StdinOnce": false
        },

        "RootFS": {
            "Type": "layers",

            "Layers": [
                format!("sha256:{}", "e".repeat(64)),
                format!("sha256:{}", "f".repeat(64))
            ]
        }
    })
}

fn verify(image: &Value) -> ImageResult<VerifiedImage> {
    verify_image_document(
        &serde_json::to_vec(image).unwrap(),
        &approved_environment(),
        EngineArchitecture::Amd64,
        BASE_REFERENCE,
    )
}

fn replace_environment(image: &mut Value, name: &str, replacement: &str) {
    let prefix = format!("{name}=");

    let variables = image["Config"]["Env"].as_array_mut().unwrap();

    let variable = variables
        .iter_mut()
        .find(|variable| variable.as_str().unwrap().starts_with(&prefix))
        .unwrap();

    *variable = json!(format!("{name}={replacement}"));
}

fn assert_policy_rejection(image: &Value) {
    assert!(matches!(verify(image), Err(ImageError::PolicyMismatch(_))));
}

#[test]
fn accepts_approved_python_runtime_image() {
    let verified = verify(&image()).unwrap();

    assert_eq!(verified.image_id(), IMAGE_ID);

    assert_eq!(verified.environment_digest(), ENVIRONMENT_DIGEST);

    assert_eq!(verified.python_version(), PYTHON_VERSION);

    assert_eq!(verified.base_reference(), BASE_REFERENCE);

    assert_eq!(verified.architecture(), EngineArchitecture::Amd64);

    assert_eq!(verified.layer_count(), 2);
}

#[test]
fn accepts_compatible_arm64_image() {
    let mut image = image();

    image["Architecture"] = json!("arm64");

    let verified = verify_image_document(
        &serde_json::to_vec(&image).unwrap(),
        &approved_environment(),
        EngineArchitecture::Arm64,
        BASE_REFERENCE,
    )
    .unwrap();

    assert_eq!(verified.architecture(), EngineArchitecture::Arm64);
}

#[test]
fn rejects_image_identity_substitution() {
    for invalid in ["latest", "sha256:abc", ENVIRONMENT_DIGEST] {
        let mut image = image();

        image["Id"] = json!(invalid);

        assert_policy_rejection(&image);
    }
}

#[test]
fn rejects_wrong_operating_system_or_architecture() {
    let mut document = image();

    document["Os"] = json!("windows");

    assert_policy_rejection(&document);

    let mut document = image();

    document["Architecture"] = json!("arm64");

    assert_policy_rejection(&document);
}

#[test]
fn rejects_substituted_environment_labels() {
    for (name, replacement) in [
        ("io.quantdesk.environment.id", "python-custom"),
        ("io.quantdesk.environment.version", "0.2.0"),
        ("io.quantdesk.base.reference", "python:latest"),
    ] {
        let mut image = image();

        image["Config"]["Labels"][name] = json!(replacement);

        assert_policy_rejection(&image);
    }
}

#[test]
fn rejects_unpinned_or_invalid_trusted_base_reference() {
    let bytes = serde_json::to_vec(&image()).unwrap();

    for invalid in [
        "",
        "python:latest",
        "python:3.12-slim-bookworm",
        "python@sha256:abc",
        "untrusted/python@sha256:abc",
    ] {
        assert_eq!(
            verify_image_document(
                &bytes,
                &approved_environment(),
                EngineArchitecture::Amd64,
                invalid,
            )
            .unwrap_err(),
            ImageError::InvalidConfiguration
        );
    }
}

#[test]
fn rejects_root_user_or_wrong_working_directory() {
    for user in ["", "root", "0:0", "65532", "65532:0"] {
        let mut image = image();

        image["Config"]["User"] = json!(user);

        assert_policy_rejection(&image);
    }

    let mut document = image();

    document["Config"]["WorkingDir"] = json!("/tmp");

    assert_policy_rejection(&document);
}

#[test]
fn rejects_arbitrary_entry_point_and_default_command() {
    for command in [
        json!(["/bin/sh", "-c", "echo unexpected"]),
        json!(["python3"]),
        json!([]),
    ] {
        let mut image = image();

        image["Config"]["Entrypoint"] = command;

        assert_policy_rejection(&image);
    }

    let mut document = image();

    document["Config"]["Cmd"] = json!(["/workspace/main.py"]);

    assert_policy_rejection(&document);
}

#[test]
fn rejects_changes_to_every_fixed_environment_value() {
    for name in [
        "PYTHONUNBUFFERED",
        "PYTHONDONTWRITEBYTECODE",
        "PYTHONNOUSERSITE",
        "PYTHONUTF8",
        "HOME",
        "TMPDIR",
        "TMP",
        "TEMP",
        "XDG_CACHE_HOME",
        "XDG_CONFIG_HOME",
        "XDG_DATA_HOME",
        "PIP_NO_INDEX",
        "PIP_DISABLE_PIP_VERSION_CHECK",
    ] {
        let mut image = image();

        replace_environment(&mut image, name, "unexpected");

        assert_policy_rejection(&image);
    }
}

#[test]
fn rejects_missing_duplicate_and_extra_environment_variables() {
    let mut document = image();

    document["Config"]["Env"].as_array_mut().unwrap().pop();

    assert_policy_rejection(&document);

    let mut document = image();

    document["Config"]["Env"]
        .as_array_mut()
        .unwrap()
        .push(json!("HOME=/scratch"));

    assert!(matches!(
        verify(&document),
        Err(ImageError::InvalidResponse(_))
    ));

    for extra in [
        "PYTHONPATH=/unapproved",
        "LD_PRELOAD=/unapproved.so",
        "POSTGRES_PASSWORD=test",
        "HTTP_PROXY=http://localhost:9999",
    ] {
        let mut image = image();

        image["Config"]["Env"]
            .as_array_mut()
            .unwrap()
            .push(json!(extra));

        assert_policy_rejection(&image);
    }
}

#[test]
fn rejects_upstream_environment_mismatches() {
    for (name, replacement) in [
        ("PATH", "/tmp:/usr/bin"),
        ("LANG", "C"),
        ("GPG_KEY", "unapproved"),
        ("PYTHON_VERSION", "3.12.14"),
        ("PYTHON_SHA256", "invalid"),
    ] {
        let mut image = image();

        replace_environment(&mut image, name, replacement);

        assert_policy_rejection(&image);
    }
}

#[test]
fn rejects_unapproved_image_defaults() {
    let cases = [
        ("Volumes", json!({"/unexpected": {}})),
        ("ExposedPorts", json!({"8080/tcp": {}})),
        (
            "Healthcheck",
            json!({
                "Test": ["CMD", "python3", "--version"]
            }),
        ),
        ("OnBuild", json!(["RUN echo unexpected"])),
        ("Shell", json!(["/bin/sh", "-c"])),
        ("StopSignal", json!("SIGKILL")),
        ("Tty", json!(true)),
        ("OpenStdin", json!(true)),
        ("AttachStdin", json!(true)),
        ("StdinOnce", json!(true)),
    ];

    for (field, value) in cases {
        let mut image = image();

        image["Config"][field] = value;

        assert_policy_rejection(&image);
    }
}

#[test]
fn rejects_malformed_or_duplicate_json_properties() {
    let approved = approved_environment();

    for invalid in [
        b"".as_slice(),
        b"[]".as_slice(),
        b"null".as_slice(),
        b"{}".as_slice(),
        b"{} {}".as_slice(),
        b"\xff".as_slice(),
    ] {
        assert!(matches!(
            verify_image_document(
                invalid,
                &approved,
                EngineArchitecture::Amd64,
                BASE_REFERENCE,
            ),
            Err(ImageError::InvalidResponse(_))
        ));
    }

    let valid = serde_json::to_string(&image()).unwrap();

    let duplicate = format!("{{\"Id\":\"{IMAGE_ID}\",{}", &valid[1..],);

    assert!(matches!(
        verify_image_document(
            duplicate.as_bytes(),
            &approved,
            EngineArchitecture::Amd64,
            BASE_REFERENCE,
        ),
        Err(ImageError::InvalidResponse(_))
    ));

    let mut document = image();

    document["Config"]["Labels"] = json!([]);

    assert!(matches!(
        verify(&document),
        Err(ImageError::InvalidResponse(_))
    ));
}

#[test]
fn rejects_invalid_root_filesystem_metadata() {
    let mut document = image();

    document["RootFS"]["Type"] = json!("unsupported");

    assert_policy_rejection(&document);

    let mut document = image();

    document["RootFS"]["Layers"] = json!([]);

    assert_policy_rejection(&document);

    let mut document = image();

    document["RootFS"]["Layers"] = json!(["sha256:invalid"]);

    assert_policy_rejection(&document);
}

#[test]
fn tolerates_absent_optional_and_unknown_metadata() {
    let mut image = image();

    let config = image["Config"].as_object_mut().unwrap();

    for field in [
        "Volumes",
        "ExposedPorts",
        "Healthcheck",
        "OnBuild",
        "Shell",
        "StopSignal",
        "ArgsEscaped",
        "Tty",
        "OpenStdin",
        "AttachStdin",
        "StdinOnce",
    ] {
        config.remove(field);
    }

    config.insert("FutureMetadata".to_owned(), json!({"version": 2}));

    image["FutureImageMetadata"] = json!("supported extension");

    assert!(verify(&image).is_ok());
}

#[test]
fn accepts_legacy_args_escaped_metadata_on_linux() {
    for value in [true, false] {
        let mut document = image();

        document["Config"]["ArgsEscaped"] = json!(value);

        assert!(
            verify(&document).is_ok(),
            "Legacy ArgsEscaped metadata must not reject Linux images."
        );

        // Windows images remain prohibited.
        document["Os"] = json!("windows");

        assert_policy_rejection(&document);
    }
}

#[test]
fn legacy_args_escaped_does_not_bypass_command_validation() {
    let mut document = image();

    document["Config"]["ArgsEscaped"] = json!(true);

    document["Config"]["Entrypoint"] = json!(["/bin/sh", "-c", "echo unexpected"]);

    assert_policy_rejection(&document);

    let mut document = image();

    document["Config"]["ArgsEscaped"] = json!(true);

    document["Config"]["Cmd"] = json!(["--unexpected"]);

    assert_policy_rejection(&document);

    let mut document = image();

    document["Config"]["ArgsEscaped"] = json!("true");

    assert!(matches!(
        verify(&document),
        Err(ImageError::InvalidResponse(_))
    ));
}
