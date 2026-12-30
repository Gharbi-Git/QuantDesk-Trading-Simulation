//! M05 immutable Python runtime image verification.
//!
//! Inspects an image selected by trusted configuration.
//! Image metadata is checked against the approved
//! environment and existing sandbox policy.
//!
//! This module does not create or start containers.
//! Metadata verification does not establish image
//! provenance, executable integrity or actual isolation.

use std::collections::BTreeMap;
use std::error::Error;
use std::fmt;
use std::time::Instant;

use serde::Deserialize;
use serde_json::Value;

use super::docker_engine::{EngineArchitecture, EngineError, verify_engine};

use super::docker_transport::{DockerTransport, MAX_DOCKER_STDOUT_BYTES, TransportError};

use super::sandbox_specification::{
    ApprovedEnvironment, FIXED_ENVIRONMENT, PYTHON_EXECUTABLE, WORKSPACE_PATH, is_canonical_sha256,
};

const STANDARD_PATH: &str = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin";

const PYTHON_PATH: &str =
    "/usr/local/bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin";

const PYTHON_SIGNING_KEY: &str = "7169605F62C751356D054A26A821E680E5FA6305";

const EXPECTED_UPSTREAM_VARIABLES: usize = 5;

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ImageError {
    Engine(EngineError),
    Transport(TransportError),
    InvalidConfiguration,
    InvalidResponse(&'static str),
    PolicyMismatch(&'static str),
    DeadlineExceeded,
}

impl fmt::Display for ImageError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Engine(error) => {
                write!(formatter, "Docker Engine: {error}")
            }

            Self::Transport(error) => {
                write!(formatter, "Docker transport: {error}")
            }

            Self::InvalidConfiguration => {
                formatter.write_str("Invalid trusted image configuration.")
            }

            Self::InvalidResponse(reason) => {
                write!(formatter, "Invalid image inspection response: {reason}")
            }

            Self::PolicyMismatch(reason) => {
                write!(formatter, "Runtime image policy mismatch: {reason}")
            }

            Self::DeadlineExceeded => {
                formatter.write_str("Runtime image verification deadline exceeded.")
            }
        }
    }
}

impl Error for ImageError {}

impl From<EngineError> for ImageError {
    fn from(error: EngineError) -> Self {
        Self::Engine(error)
    }
}

impl From<TransportError> for ImageError {
    fn from(error: TransportError) -> Self {
        Self::Transport(error)
    }
}

pub type ImageResult<T> = Result<T, ImageError>;

/// Validated snapshot of approved image metadata.
///
/// This is not a launch authorization or proof that
/// an actual Python process has been inspected.
#[derive(Debug)]
pub struct VerifiedImage {
    image_id: String,
    environment_digest: String,
    base_reference: String,
    python_version: String,
    architecture: EngineArchitecture,
    layer_count: usize,
    environment_variables: Vec<String>,
    image_labels: BTreeMap<String, String>,
}

impl VerifiedImage {
    pub fn image_id(&self) -> &str {
        &self.image_id
    }

    pub fn environment_digest(&self) -> &str {
        &self.environment_digest
    }

    pub fn base_reference(&self) -> &str {
        &self.base_reference
    }

    pub fn python_version(&self) -> &str {
        &self.python_version
    }

    pub fn architecture(&self) -> EngineArchitecture {
        self.architecture
    }

    pub fn layer_count(&self) -> usize {
        self.layer_count
    }
    pub fn environment_variables(&self) -> &[String] {
        &self.environment_variables
    }

    pub fn image_labels(&self) -> &BTreeMap<String, String> {
        &self.image_labels
    }
}

#[derive(Deserialize)]
struct ImageDocument {
    #[serde(rename = "Id")]
    id: String,

    #[serde(rename = "Os")]
    os: String,

    #[serde(rename = "Architecture")]
    architecture: String,

    #[serde(rename = "Config")]
    config: ImageConfig,

    #[serde(rename = "RootFS")]
    root_fs: RootFileSystem,
}

#[derive(Deserialize)]
struct ImageConfig {
    #[serde(rename = "User")]
    user: String,

    #[serde(rename = "WorkingDir")]
    working_directory: String,

    #[serde(rename = "Entrypoint")]
    entry_point: Vec<String>,

    #[serde(rename = "Cmd")]
    command: Vec<String>,

    #[serde(rename = "Env")]
    environment: Vec<String>,

    #[serde(rename = "Labels")]
    labels: EnvironmentLabels,

    #[serde(rename = "Volumes")]
    volumes: Option<BTreeMap<String, Value>>,

    #[serde(rename = "ExposedPorts")]
    exposed_ports: Option<BTreeMap<String, Value>>,

    #[serde(rename = "Healthcheck")]
    health_check: Option<Value>,

    #[serde(rename = "OnBuild")]
    on_build: Option<Vec<String>>,

    #[serde(rename = "Shell")]
    shell: Option<Vec<String>>,

    #[serde(rename = "StopSignal")]
    stop_signal: Option<String>,

    // Legacy Windows-specific metadata.
    //
    // Linux execution uses an explicit argument vector.
    // Retain typed decoding to reject malformed or
    // duplicate values without treating this flag as
    // a Linux image admission requirement.
    #[serde(rename = "ArgsEscaped", default)]
    _args_escaped: bool,

    #[serde(rename = "Tty", default)]
    tty: bool,

    #[serde(rename = "OpenStdin", default)]
    open_stdin: bool,

    #[serde(rename = "AttachStdin", default)]
    attach_stdin: bool,

    #[serde(rename = "StdinOnce", default)]
    stdin_once: bool,
}

#[derive(Deserialize)]
struct EnvironmentLabels {
    #[serde(rename = "io.quantdesk.environment.id")]
    environment_id: String,

    #[serde(rename = "io.quantdesk.environment.version")]
    environment_version: String,

    #[serde(rename = "io.quantdesk.base.reference")]
    base_reference: String,
    #[serde(flatten)]
    extra: BTreeMap<String, String>,
}

#[derive(Deserialize)]
struct RootFileSystem {
    #[serde(rename = "Type")]
    kind: String,

    #[serde(rename = "Layers")]
    layers: Vec<String>,
}

/// Verifies the configured engine and then inspects
/// the exact approved image on that local engine.
///
/// All operations share one absolute monotonic
/// deadline.
///
/// Neither the engine ID nor base reference may be
/// supplied by an execution job.
pub async fn verify_image(
    transport: &DockerTransport,
    expected_engine_id: &str,
    approved: &ApprovedEnvironment,
    expected_base_reference: &str,
    deadline: Instant,
) -> ImageResult<VerifiedImage> {
    validate_base_reference(expected_base_reference)?;

    check_deadline(deadline)?;

    let engine = verify_engine(transport, expected_engine_id, deadline).await?;

    let output = transport.inspect_image(approved, deadline).await?;

    let verified = verify_image_document(
        output.stdout(),
        approved,
        engine.architecture(),
        expected_base_reference,
    )?;

    check_deadline(deadline)?;

    Ok(verified)
}

/// Pure validation of one formatted Docker image
/// inspection document.
///
/// Unknown metadata properties are tolerated for
/// compatibility. Required consumed properties
/// must have their expected JSON types.
pub fn verify_image_document(
    bytes: &[u8],
    approved: &ApprovedEnvironment,
    architecture: EngineArchitecture,
    expected_base_reference: &str,
) -> ImageResult<VerifiedImage> {
    validate_base_reference(expected_base_reference)?;

    let document = parse_image_document(bytes)?;

    require(
        is_canonical_sha256(&document.id) && document.id == approved.image_id(),
        "Image identity does not match trusted configuration.",
    )?;

    require(document.os == "linux", "A Linux runtime image is required.")?;

    require(
        document.architecture == architecture.as_str(),
        "Image architecture does not match the engine.",
    )?;

    verify_labels(&document.config.labels, approved, expected_base_reference)?;

    verify_process_configuration(&document.config)?;

    verify_environment(&document.config.environment, approved)?;

    verify_optional_configuration(&document.config)?;

    verify_root_fs(&document.root_fs)?;
    let mut image_labels = document.config.labels.extra.clone();

    image_labels.insert(
        "io.quantdesk.environment.id".to_owned(),
        document.config.labels.environment_id.clone(),
    );

    image_labels.insert(
        "io.quantdesk.environment.version".to_owned(),
        document.config.labels.environment_version.clone(),
    );

    image_labels.insert(
        "io.quantdesk.base.reference".to_owned(),
        document.config.labels.base_reference.clone(),
    );

    Ok(VerifiedImage {
        image_id: document.id,

        environment_digest: approved.identity().digest.clone(),

        base_reference: document.config.labels.base_reference,

        python_version: approved.identity().python_version.clone(),

        architecture,

        layer_count: document.root_fs.layers.len(),
        environment_variables: document.config.environment,
        image_labels,
    })
}

fn parse_image_document(bytes: &[u8]) -> ImageResult<ImageDocument> {
    if bytes.is_empty() || bytes.len() > MAX_DOCKER_STDOUT_BYTES {
        return Err(ImageError::InvalidResponse(
            "Image inspection response size is invalid.",
        ));
    }

    let shape: Value = serde_json::from_slice(bytes)
        .map_err(|_| ImageError::InvalidResponse("Malformed image inspection JSON."))?;

    if !shape.is_object()
        || !shape.get("Config").is_some_and(Value::is_object)
        || !shape.get("RootFS").is_some_and(Value::is_object)
        || !shape["Config"].get("Labels").is_some_and(Value::is_object)
    {
        return Err(ImageError::InvalidResponse(
            "Expected image, Config, Labels and RootFS objects.",
        ));
    }

    // Decode the original JSON bytes so Serde
    // rejects duplicate consumed properties.
    serde_json::from_slice(bytes)
        .map_err(|_| ImageError::InvalidResponse("Invalid image inspection document fields."))
}

fn validate_base_reference(reference: &str) -> ImageResult<()> {
    let Some((repository, digest)) = reference.split_once('@') else {
        return Err(ImageError::InvalidConfiguration);
    };

    let approved_repository = matches!(
        repository,
        "python"
            | "library/python"
            | "docker.io/library/python"
            | "python:3.12-slim-bookworm"
            | "library/python:3.12-slim-bookworm"
            | "docker.io/library/python:3.12-slim-bookworm"
    );

    if approved_repository && is_canonical_sha256(digest) {
        Ok(())
    } else {
        Err(ImageError::InvalidConfiguration)
    }
}

fn verify_labels(
    labels: &EnvironmentLabels,
    approved: &ApprovedEnvironment,
    expected_base_reference: &str,
) -> ImageResult<()> {
    let identity = approved.identity();

    require(
        labels.environment_id == identity.environment_id,
        "Unexpected runtime environment ID.",
    )?;

    require(
        labels.environment_version == identity.version,
        "Unexpected runtime environment version.",
    )?;

    require(
        labels.base_reference == expected_base_reference,
        "Unexpected pinned base image reference.",
    )
}

fn verify_process_configuration(config: &ImageConfig) -> ImageResult<()> {
    require(
        config.user == "65532:65532",
        "The approved non-root UID/GID is required.",
    )?;

    require(
        config.working_directory == WORKSPACE_PATH,
        "Unexpected image working directory.",
    )?;

    require(
        config.entry_point.as_slice() == [PYTHON_EXECUTABLE, "-B", "-u"],
        "Unexpected image entry point.",
    )?;

    require(
        config.command.as_slice() == ["--version"],
        "Unexpected image default command.",
    )
}

fn verify_environment(variables: &[String], approved: &ApprovedEnvironment) -> ImageResult<()> {
    let mut parsed = BTreeMap::new();

    for variable in variables {
        let Some((name, value)) = variable.split_once('=') else {
            return Err(ImageError::InvalidResponse(
                "Malformed image environment variable.",
            ));
        };

        if name.is_empty() || value.contains('\0') {
            return Err(ImageError::InvalidResponse(
                "Invalid image environment entry.",
            ));
        }

        if parsed.insert(name, value).is_some() {
            return Err(ImageError::InvalidResponse(
                "Duplicate image environment variable.",
            ));
        }
    }

    require(
        parsed.len() == FIXED_ENVIRONMENT.len() + EXPECTED_UPSTREAM_VARIABLES,
        "Unexpected image environment variable count.",
    )?;

    for &(name, expected) in FIXED_ENVIRONMENT {
        require(
            parsed.get(name).copied() == Some(expected),
            "A mandatory sandbox environment value differs.",
        )?;
    }

    require(
        matches!(
            parsed.get("PATH").copied(),
            Some(STANDARD_PATH | PYTHON_PATH)
        ),
        "Unexpected image executable search path.",
    )?;

    require(
        parsed.get("LANG").copied() == Some("C.UTF-8"),
        "Unexpected runtime locale.",
    )?;

    require(
        parsed.get("GPG_KEY").copied() == Some(PYTHON_SIGNING_KEY),
        "Unexpected upstream Python signing key.",
    )?;

    require(
        parsed.get("PYTHON_VERSION").copied() == Some(approved.identity().python_version.as_str()),
        "Python version differs from trusted configuration.",
    )?;

    let valid_source_digest = parsed.get("PYTHON_SHA256").is_some_and(|digest| {
        digest.len() == 64
            && digest
                .bytes()
                .all(|byte| byte.is_ascii_digit() || matches!(byte, b'a'..=b'f'))
    });

    require(
        valid_source_digest,
        "Malformed upstream Python source checksum.",
    )
}

fn verify_optional_configuration(config: &ImageConfig) -> ImageResult<()> {
    require(
        config.volumes.as_ref().is_none_or(BTreeMap::is_empty),
        "Image-declared volumes are prohibited.",
    )?;

    require(
        config.exposed_ports.as_ref().is_none_or(BTreeMap::is_empty),
        "Image-declared ports are prohibited.",
    )?;

    require(
        config.health_check.is_none(),
        "Image health-check commands are prohibited.",
    )?;

    require(
        config.on_build.as_ref().is_none_or(Vec::is_empty),
        "Image ONBUILD instructions are prohibited.",
    )?;

    require(
        config.shell.as_ref().is_none_or(Vec::is_empty),
        "Unexpected image shell configuration.",
    )?;

    require(
        matches!(
            config.stop_signal.as_deref(),
            None | Some("" | "SIGTERM" | "15")
        ),
        "Unexpected image stop signal.",
    )?;
    require(
        !config.tty && !config.open_stdin && !config.attach_stdin && !config.stdin_once,
        "Interactive image defaults are prohibited.",
    )
}

fn verify_root_fs(root_fs: &RootFileSystem) -> ImageResult<()> {
    require(
        root_fs.kind == "layers",
        "Unexpected image root filesystem type.",
    )?;

    require(
        !root_fs.layers.is_empty(),
        "Runtime image must contain filesystem layers.",
    )?;

    require(
        root_fs
            .layers
            .iter()
            .all(|layer| is_canonical_sha256(layer)),
        "Invalid image filesystem layer identity.",
    )
}

fn check_deadline(deadline: Instant) -> ImageResult<()> {
    if Instant::now() < deadline {
        Ok(())
    } else {
        Err(ImageError::DeadlineExceeded)
    }
}

fn require(condition: bool, reason: &'static str) -> ImageResult<()> {
    if condition {
        Ok(())
    } else {
        Err(ImageError::PolicyMismatch(reason))
    }
}
