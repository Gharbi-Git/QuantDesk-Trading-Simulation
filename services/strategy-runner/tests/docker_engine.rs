use quantdesk_strategy_runner::runtime::docker_engine::{
    EngineArchitecture, EngineError, EngineResult, VerifiedEngine, verify_engine_documents,
};

use serde_json::{Value, json};

const ENGINE_ID: &str = "quantdesk-test-engine-001";

fn version() -> Value {
    json!({
        "Client": {
            "ApiVersion": "1.51"
        },
        "Server": {
            "Version": "28.5.1",
            "ApiVersion": "1.51",
            "MinAPIVersion": "1.24",
            "Os": "linux",
            "Arch": "amd64"
        }
    })
}

fn info() -> Value {
    json!({
        "ID": ENGINE_ID,
        "ServerVersion": "28.5.1",
        "OSType": "linux",
        "Architecture": "x86_64",
        "CgroupVersion": "2",
        "CgroupDriver": "cgroupfs",
        "MemoryLimit": true,
        "SwapLimit": true,
        "CpuCfsPeriod": true,
        "CpuCfsQuota": true,
        "PidsLimit": true,
        "SecurityOptions": [
            "name=seccomp,profile=builtin",
            "name=cgroupns"
        ],
        "DefaultRuntime": "runc",
        "Runtimes": {
            "runc": {
                "path": "runc"
            }
        }
    })
}

fn verify(version: &Value, info: &Value) -> EngineResult<VerifiedEngine> {
    verify_engine_documents(
        &serde_json::to_vec(version).unwrap(),
        &serde_json::to_vec(info).unwrap(),
        ENGINE_ID,
    )
}

#[test]
fn accepts_compatible_linux_engine() {
    let engine = verify(&version(), &info()).unwrap();

    assert_eq!(engine.engine_id(), ENGINE_ID);
    assert_eq!(engine.server_version(), "28.5.1");
    assert_eq!(engine.negotiated_api_version(), "1.51");
    assert_eq!(engine.architecture(), EngineArchitecture::Amd64);
    assert_eq!(engine.architecture().as_str(), "amd64");
    assert_eq!(engine.cgroup_driver(), "cgroupfs");
}

#[test]
fn accepts_new_api_version_property_spelling() {
    let mut version = version();

    let server = version["Server"].as_object_mut().unwrap();

    let api_version = server.remove("ApiVersion").unwrap();

    server.insert("APIVersion".to_owned(), api_version);

    assert!(verify(&version, &info()).is_ok());
}

#[test]
fn accepts_arm64_with_systemd_cgroups() {
    let mut version = version();
    let mut info = info();

    version["Server"]["Arch"] = json!("arm64");

    info["Architecture"] = json!("aarch64");
    info["CgroupDriver"] = json!("systemd");

    let engine = verify(&version, &info).unwrap();

    assert_eq!(engine.architecture(), EngineArchitecture::Arm64);
    assert_eq!(engine.architecture().as_str(), "arm64");
    assert_eq!(engine.cgroup_driver(), "systemd");
}

#[test]
fn rejects_invalid_trusted_identity() {
    let version = serde_json::to_vec(&version()).unwrap();
    let info = serde_json::to_vec(&info()).unwrap();

    for invalid in ["", "../engine", "engine\nid", "é"] {
        assert_eq!(
            verify_engine_documents(&version, &info, invalid,).unwrap_err(),
            EngineError::InvalidConfiguration
        );
    }
}

#[test]
fn rejects_unexpected_engine_identity() {
    let mut info = info();

    info["ID"] = json!("another-engine");

    assert!(matches!(
        verify(&version(), &info),
        Err(EngineError::PolicyMismatch(_))
    ));
}

#[test]
fn rejects_non_linux_daemon() {
    let mut version = version();

    version["Server"]["Os"] = json!("windows");

    assert!(verify(&version, &info()).is_err());

    let mut info = info();

    info["OSType"] = json!("windows");

    assert!(verify(&version, &info).is_err());
}

#[test]
fn rejects_architecture_mismatch() {
    let mut info = info();

    info["Architecture"] = json!("aarch64");

    assert!(matches!(
        verify(&version(), &info),
        Err(EngineError::PolicyMismatch(_))
    ));

    info["Architecture"] = json!("riscv64");

    assert!(verify(&version(), &info).is_err());
}

#[test]
fn rejects_disagreement_between_server_versions() {
    let mut info = info();

    info["ServerVersion"] = json!("29.0.0");

    assert!(matches!(
        verify(&version(), &info),
        Err(EngineError::PolicyMismatch(_))
    ));
}

#[test]
fn enforces_negotiated_api_boundaries() {
    let cases = [
        ("1.45", "1.45", "1.24", true),
        ("1.51", "1.52", "1.44", true),
        ("1.100", "1.101", "1.45", true),
        ("1.44", "1.52", "1.44", false),
        ("1.53", "1.52", "1.44", false),
        ("1.45", "1.52", "1.46", false),
        ("1.51", "1.52", "1.53", false),
        ("2.0", "2.0", "1.45", false),
    ];

    for (client, server, minimum, expected) in cases {
        let mut version = version();

        version["Client"]["ApiVersion"] = json!(client);
        version["Server"]["ApiVersion"] = json!(server);

        version["Server"]["MinAPIVersion"] = json!(minimum);

        assert_eq!(
            verify(&version, &info()).is_ok(),
            expected,
            "Unexpected API decision: {client}, {server}, {minimum}"
        );
    }
}

#[test]
fn rejects_malformed_api_versions() {
    for invalid in [
        "", "1", "v1.45", "1.045", "01.45", "1.+45", "1.45.0", "1.65536", "1.45 ",
    ] {
        let mut version = version();

        version["Client"]["ApiVersion"] = json!(invalid);

        assert!(matches!(
            verify(&version, &info()),
            Err(EngineError::InvalidResponse(_))
        ));
    }
}

#[test]
fn rejects_unsupported_cgroup_configuration() {
    let mut info = info();

    info["CgroupVersion"] = json!("1");

    assert!(verify(&version(), &info).is_err());

    info["CgroupVersion"] = json!("2");
    info["CgroupDriver"] = json!("unknown");

    assert!(verify(&version(), &info).is_err());
}

#[test]
fn rejects_missing_resource_capabilities() {
    for field in [
        "MemoryLimit",
        "SwapLimit",
        "CpuCfsPeriod",
        "CpuCfsQuota",
        "PidsLimit",
    ] {
        let mut info = info();

        info.as_object_mut().unwrap().remove(field);

        assert!(matches!(
            verify(&version(), &info),
            Err(EngineError::InvalidResponse(_))
        ));
    }
}

#[test]
fn rejects_disabled_resource_capabilities() {
    for field in [
        "MemoryLimit",
        "SwapLimit",
        "CpuCfsPeriod",
        "CpuCfsQuota",
        "PidsLimit",
    ] {
        let mut info = info();

        info[field] = json!(false);

        assert!(matches!(
            verify(&version(), &info),
            Err(EngineError::PolicyMismatch(_))
        ));
    }
}

#[test]
fn rejects_missing_or_unapproved_seccomp_profile() {
    for options in [
        json!(["name=cgroupns"]),
        json!(["name=seccomp,profile=unconfined", "name=cgroupns"]),
        json!(["name=seccomp,profile=custom", "name=cgroupns"]),
        json!([
            "name=seccomp,profile=builtin",
            "name=seccomp,profile=unconfined",
            "name=cgroupns"
        ]),
        json!([
            "name=seccomp,profile=builtin",
            "name=seccomp,profile=builtin",
            "name=cgroupns"
        ]),
    ] {
        let mut info = info();

        info["SecurityOptions"] = options;

        assert!(matches!(
            verify(&version(), &info),
            Err(EngineError::PolicyMismatch(_))
        ));
    }
}

#[test]
fn rejects_missing_cgroup_namespace_support() {
    let mut info = info();

    info["SecurityOptions"] = json!(["name=seccomp,profile=builtin"]);

    assert!(verify(&version(), &info).is_err());
}

#[test]
fn rejects_unapproved_or_missing_oci_runtime() {
    let mut info = info();

    info["DefaultRuntime"] = json!("custom-runtime");

    assert!(verify(&version(), &info).is_err());

    info["DefaultRuntime"] = json!("runc");
    info["Runtimes"] = json!({});

    assert!(verify(&version(), &info).is_err());

    info["Runtimes"] = json!({"runc": null});

    assert!(verify(&version(), &info).is_err());
}

#[test]
fn rejects_malformed_response_documents() {
    let valid_info = serde_json::to_vec(&info()).unwrap();

    let valid_version = serde_json::to_vec(&version()).unwrap();

    for invalid in [
        b"".as_slice(),
        b"null".as_slice(),
        b"[]".as_slice(),
        b"{}".as_slice(),
        b"{invalid}".as_slice(),
        b"{} {}".as_slice(),
        b"\xff".as_slice(),
    ] {
        assert!(verify_engine_documents(invalid, &valid_info, ENGINE_ID,).is_err());

        assert!(verify_engine_documents(&valid_version, invalid, ENGINE_ID,).is_err());
    }
}

#[test]
fn rejects_duplicate_consumed_json_properties() {
    let mut version = version();

    // Both spellings map to the same required field.
    version["Server"]["APIVersion"] = json!("1.51");

    assert!(matches!(
        verify(&version, &info()),
        Err(EngineError::InvalidResponse(_))
    ));

    let info = serde_json::to_vec(&info()).unwrap();

    let duplicate_client = br#"{
        "Client": {"ApiVersion":"1.51","ApiVersion":"1.51"},
        "Server": {
            "Version":"28.5.1",
            "ApiVersion":"1.51",
            "MinAPIVersion":"1.24",
            "Os":"linux",
            "Arch":"amd64"
        }
    }"#;

    assert!(matches!(
        verify_engine_documents(duplicate_client, &info, ENGINE_ID,),
        Err(EngineError::InvalidResponse(_))
    ));
}

#[test]
fn rejects_wrong_required_field_types() {
    let mut info = info();

    info["MemoryLimit"] = json!("true");

    assert!(verify(&version(), &info).is_err());

    info["MemoryLimit"] = json!(true);
    info["CgroupVersion"] = json!(2);

    assert!(verify(&version(), &info).is_err());

    info["CgroupVersion"] = json!("2");
    info["Runtimes"] = json!([{}]);

    assert!(verify(&version(), &info).is_err());
}

#[test]
fn tolerates_unknown_forward_compatible_fields() {
    let mut version = version();
    let mut info = info();

    version["Client"]["FutureField"] = json!(42);
    version["Server"]["FutureCapability"] = json!(true);

    info["UnrelatedMetadata"] = json!({
        "newField": "value"
    });

    info["Runtimes"]["another-runtime"] = json!({
        "path": "another-runtime"
    });

    assert!(verify(&version, &info).is_ok());
}
