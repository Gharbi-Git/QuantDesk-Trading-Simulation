//! M05 Docker Engine compatibility verification.
//!
//! This is a preliminary infrastructure admission gate.
//! Advertised capabilities are not proof of effective
//! container isolation or authenticated daemon identity.
//!
//! No containers, images or volumes are modified.

use std::error::Error;
use std::fmt;
use std::time::Instant;

use serde::Deserialize;
use serde_json::Value;

use super::docker_transport::{
    DockerQuery, DockerTransport, MAX_DOCKER_STDOUT_BYTES, TransportError,
};

pub const MINIMUM_API_VERSION: (u16, u16) = (1, 45);

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum EngineError {
    Transport(TransportError),
    InvalidConfiguration,
    InvalidResponse(&'static str),
    PolicyMismatch(&'static str),
    DeadlineExceeded,
}

impl fmt::Display for EngineError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Transport(error) => {
                write!(formatter, "Docker transport: {error}")
            }

            Self::InvalidConfiguration => {
                formatter.write_str("Invalid trusted Docker Engine configuration.")
            }

            Self::InvalidResponse(reason) => {
                write!(formatter, "Invalid Docker response: {reason}")
            }

            Self::PolicyMismatch(reason) => {
                write!(formatter, "Docker Engine policy mismatch: {reason}")
            }

            Self::DeadlineExceeded => {
                formatter.write_str("Docker Engine verification deadline exceeded.")
            }
        }
    }
}

impl Error for EngineError {}

impl From<TransportError> for EngineError {
    fn from(error: TransportError) -> Self {
        Self::Transport(error)
    }
}

pub type EngineResult<T> = Result<T, EngineError>;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum EngineArchitecture {
    Amd64,
    Arm64,
}

impl EngineArchitecture {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::Amd64 => "amd64",
            Self::Arm64 => "arm64",
        }
    }
}

/// Snapshot of a compatible Docker Engine.
///
/// Fields are private so the result cannot be
/// constructed without passing compatibility checks.
///
/// This snapshot is not a durable authorization token.
/// The engine must be reverified at appropriate
/// lifecycle boundaries.
#[derive(Debug)]
pub struct VerifiedEngine {
    engine_id: String,
    server_version: String,
    negotiated_api_version: String,
    architecture: EngineArchitecture,
    cgroup_driver: String,
}

impl VerifiedEngine {
    pub fn engine_id(&self) -> &str {
        &self.engine_id
    }

    pub fn server_version(&self) -> &str {
        &self.server_version
    }

    pub fn negotiated_api_version(&self) -> &str {
        &self.negotiated_api_version
    }

    pub fn architecture(&self) -> EngineArchitecture {
        self.architecture
    }

    pub fn cgroup_driver(&self) -> &str {
        &self.cgroup_driver
    }
}

#[derive(Deserialize)]
struct VersionDocument {
    #[serde(rename = "Client")]
    client: ClientVersion,

    #[serde(rename = "Server")]
    server: ServerVersion,
}

#[derive(Deserialize)]
struct ClientVersion {
    #[serde(rename = "ApiVersion", alias = "APIVersion")]
    api_version: String,
}

#[derive(Deserialize)]
struct ServerVersion {
    #[serde(rename = "Version")]
    version: String,

    #[serde(rename = "ApiVersion", alias = "APIVersion")]
    api_version: String,

    #[serde(rename = "MinAPIVersion", alias = "MinApiVersion")]
    minimum_api_version: String,

    #[serde(rename = "Os")]
    os: String,

    #[serde(rename = "Arch")]
    architecture: String,
}

#[derive(Deserialize)]
struct EngineInfo {
    #[serde(rename = "ID")]
    id: String,

    #[serde(rename = "ServerVersion")]
    server_version: String,

    #[serde(rename = "OSType")]
    os_type: String,

    #[serde(rename = "Architecture")]
    architecture: String,

    #[serde(rename = "CgroupVersion")]
    cgroup_version: String,

    #[serde(rename = "CgroupDriver")]
    cgroup_driver: String,

    #[serde(rename = "MemoryLimit")]
    memory_limit: bool,

    #[serde(rename = "SwapLimit")]
    swap_limit: bool,

    #[serde(rename = "CpuCfsPeriod")]
    cpu_cfs_period: bool,

    #[serde(rename = "CpuCfsQuota")]
    cpu_cfs_quota: bool,

    #[serde(rename = "PidsLimit")]
    pids_limit: bool,

    #[serde(rename = "SecurityOptions")]
    security_options: Vec<String>,

    #[serde(rename = "DefaultRuntime")]
    default_runtime: String,

    #[serde(rename = "Runtimes")]
    runtimes: RuntimeRegistry,
}

#[derive(Deserialize)]
struct RuntimeRegistry {
    runc: Value,
}

/// Queries the configured local engine and checks
/// its advertised compatibility.
///
/// Both queries share one absolute monotonic deadline.
/// The expected engine identity must originate from
/// trusted worker configuration.
pub async fn verify_engine(
    transport: &DockerTransport,
    expected_engine_id: &str,
    deadline: Instant,
) -> EngineResult<VerifiedEngine> {
    validate_expected_identity(expected_engine_id)?;

    check_deadline(deadline)?;

    let version = transport.query(DockerQuery::Version, deadline).await?;

    let info = transport.query(DockerQuery::Info, deadline).await?;

    let engine = verify_engine_documents(version.stdout(), info.stdout(), expected_engine_id)?;

    check_deadline(deadline)?;

    Ok(engine)
}

/// Pure compatibility validation of Docker responses.
///
/// Unknown extension properties are tolerated for
/// forward compatibility. Required properties must
/// have their exact expected types, and duplicate
/// consumed properties are rejected by typed decoding.
pub fn verify_engine_documents(
    version_bytes: &[u8],
    info_bytes: &[u8],
    expected_engine_id: &str,
) -> EngineResult<VerifiedEngine> {
    validate_expected_identity(expected_engine_id)?;

    let version_shape = parse_object(version_bytes)?;

    if !version_shape.get("Client").is_some_and(Value::is_object)
        || !version_shape.get("Server").is_some_and(Value::is_object)
    {
        return Err(EngineError::InvalidResponse(
            "Client and Server objects are required.",
        ));
    }

    let info_shape = parse_object(info_bytes)?;

    if !info_shape.get("Runtimes").is_some_and(Value::is_object) {
        return Err(EngineError::InvalidResponse(
            "Runtimes must be a JSON object.",
        ));
    }

    // Decode the original bytes, not the intermediate
    // Value. This preserves duplicate-property checks
    // for the typed fields we actually consume.
    let version: VersionDocument = serde_json::from_slice(version_bytes)
        .map_err(|_| EngineError::InvalidResponse("Invalid version document fields."))?;

    let info: EngineInfo = serde_json::from_slice(info_bytes)
        .map_err(|_| EngineError::InvalidResponse("Invalid engine information fields."))?;

    if !valid_identity(&info.id) {
        return Err(EngineError::InvalidResponse("Malformed engine identity."));
    }

    require(
        info.id == expected_engine_id,
        "Engine identity does not match trusted configuration.",
    )?;

    require(
        version.server.os == "linux" && info.os_type == "linux",
        "A Linux Docker Engine is required.",
    )?;

    if !valid_version_label(&version.server.version) {
        return Err(EngineError::InvalidResponse("Malformed server version."));
    }

    require(
        version.server.version == info.server_version,
        "Server versions disagree between responses.",
    )?;

    let architecture = verify_architecture(&version.server.architecture, &info.architecture)?;

    verify_api_compatibility(
        &version.client.api_version,
        &version.server.api_version,
        &version.server.minimum_api_version,
    )?;

    require(info.cgroup_version == "2", "Linux cgroup v2 is required.")?;

    require(
        matches!(info.cgroup_driver.as_str(), "systemd" | "cgroupfs"),
        "Unsupported cgroup driver.",
    )?;

    require(info.memory_limit, "Memory limit support is required.")?;

    require(info.swap_limit, "Swap limit support is required.")?;

    require(
        info.cpu_cfs_period && info.cpu_cfs_quota,
        "CPU quota and period support are required.",
    )?;

    require(info.pids_limit, "PID limit support is required.")?;

    verify_security_options(&info.security_options)?;

    require(
        info.default_runtime == "runc",
        "The initial runtime policy requires runc.",
    )?;

    require(
        info.runtimes.runc.is_object(),
        "The registered runc runtime is invalid.",
    )?;

    Ok(VerifiedEngine {
        engine_id: info.id,
        server_version: version.server.version,
        negotiated_api_version: version.client.api_version,
        architecture,
        cgroup_driver: info.cgroup_driver,
    })
}

fn parse_object(bytes: &[u8]) -> EngineResult<Value> {
    if bytes.is_empty() || bytes.len() > MAX_DOCKER_STDOUT_BYTES {
        return Err(EngineError::InvalidResponse(
            "Response size exceeds permitted bounds.",
        ));
    }

    let document: Value = serde_json::from_slice(bytes)
        .map_err(|_| EngineError::InvalidResponse("Malformed JSON document."))?;

    if !document.is_object() {
        return Err(EngineError::InvalidResponse("Expected a JSON object."));
    }

    Ok(document)
}

fn validate_expected_identity(value: &str) -> EngineResult<()> {
    if valid_identity(value) {
        Ok(())
    } else {
        Err(EngineError::InvalidConfiguration)
    }
}

fn valid_identity(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= 128
        && value
            .bytes()
            .all(|byte| byte.is_ascii_alphanumeric() || matches!(byte, b'-' | b'_' | b':' | b'.'))
}

fn valid_version_label(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= 128
        && value
            .bytes()
            .all(|byte| byte.is_ascii_alphanumeric() || matches!(byte, b'.' | b'-' | b'+' | b'_'))
}

fn verify_architecture(server: &str, info: &str) -> EngineResult<EngineArchitecture> {
    match (server, info) {
        ("amd64", "x86_64" | "amd64") => Ok(EngineArchitecture::Amd64),

        ("arm64", "aarch64" | "arm64") => Ok(EngineArchitecture::Arm64),

        _ => Err(EngineError::PolicyMismatch(
            "Unsupported or inconsistent engine architecture.",
        )),
    }
}

fn parse_component(value: &str) -> Option<u16> {
    let number = value.parse::<u16>().ok()?;

    if number.to_string() == value {
        Some(number)
    } else {
        None
    }
}

fn parse_api_version(value: &str) -> EngineResult<(u16, u16)> {
    let invalid = EngineError::InvalidResponse("Malformed Docker API version.");

    let (major, minor) = value.split_once('.').ok_or(invalid.clone())?;

    let major = parse_component(major).ok_or(invalid.clone())?;

    let minor = parse_component(minor).ok_or(invalid)?;

    Ok((major, minor))
}

fn verify_api_compatibility(client: &str, server: &str, server_minimum: &str) -> EngineResult<()> {
    let client = parse_api_version(client)?;
    let server = parse_api_version(server)?;
    let server_minimum = parse_api_version(server_minimum)?;

    // A future API major version requires a new
    // compatibility review, not implicit acceptance.
    require(
        client.0 == 1 && server.0 == 1 && server_minimum.0 == 1,
        "Unsupported Docker API major version.",
    )?;

    require(
        server_minimum <= server && server_minimum <= client && client <= server,
        "Inconsistent negotiated Docker API range.",
    )?;

    require(
        client >= MINIMUM_API_VERSION,
        "Docker API 1.45 or newer is required.",
    )
}

fn verify_security_options(options: &[String]) -> EngineResult<()> {
    // The initial development policy uses Docker's
    // built-in seccomp profile. Custom profiles need
    // a separate review and explicit approval.
    let mut seccomp = options
        .iter()
        .filter(|option| option.split(',').next() == Some("name=seccomp"));

    require(
        seccomp.next().map(String::as_str) == Some("name=seccomp,profile=builtin")
            && seccomp.next().is_none(),
        "Docker built-in seccomp profile is required.",
    )?;

    require(
        options.iter().any(|option| option == "name=cgroupns"),
        "Cgroup namespace support is required.",
    )
}

fn check_deadline(deadline: Instant) -> EngineResult<()> {
    if Instant::now() < deadline {
        Ok(())
    } else {
        Err(EngineError::DeadlineExceeded)
    }
}

fn require(condition: bool, reason: &'static str) -> EngineResult<()> {
    if condition {
        Ok(())
    } else {
        Err(EngineError::PolicyMismatch(reason))
    }
}
