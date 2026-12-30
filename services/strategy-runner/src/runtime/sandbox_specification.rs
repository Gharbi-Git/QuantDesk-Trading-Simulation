//! M05 immutable sandbox launch specification.
//!
//! Defines the mandatory configuration for the initial
//! SCRIPT execution mode and standard resource policy.
//!
//! This module performs no external side effects.
//! It does not launch processes, create containers,
//! authenticate jobs or enforce operating-system limits.
//!
//! The runtime backend must enforce and independently
//! verify every required isolation control.

use std::error::Error;
use std::fmt;

use serde_json::Value;

use super::dependency_environment::DependencyBinding;
use super::sandbox_lifecycle::AttemptIdentity;
use super::validated_workspace::ValidatedWorkspace;

pub const POLICY_VERSION: &str = "mvp-002";
pub const NATIVE_WORKSPACE_POLICY: &str = "mvp-003";
pub const MARKET_DATASET_POLICY: &str = "mvp-004";
pub const RESOURCE_PROFILE_ID: &str = "standard";

pub const ENVIRONMENT_PROFILE_ID: &str = "python-default";
pub const ENVIRONMENT_ID: &str = "python-core";
pub const ENVIRONMENT_VERSION: &str = "0.1.0";

pub const SANDBOX_UID: u32 = 65532;
pub const SANDBOX_GID: u32 = 65532;

pub const PYTHON_EXECUTABLE: &str = "/usr/local/bin/python3";

pub const WORKSPACE_PATH: &str = "/workspace";
pub const INPUTS_PATH: &str = "/inputs";
pub const DATASETS_PATH: &str = "/datasets";
pub const OUTPUTS_PATH: &str = "/outputs";
pub const SCRATCH_PATH: &str = "/scratch";

pub const REQUIRED_CAPABILITIES: [&str; 3] =
    ["python-entrypoint", "process-output", "cancellation"];
pub(super) const FIXED_ENVIRONMENT: &[(&str, &str)] = &[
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
];

/// Full resolved QEC resource limits.
///
/// These values represent the authorized policy.
/// Their actual enforcement is a runtime responsibility.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ResourceLimits {
    pub cpu_millicores: u32,
    pub memory_bytes: u64,
    pub wall_time_ms: u64,
    pub max_processes: u32,
    pub writable_bytes: u64,
    pub max_writable_files: u32,
    pub max_output_bytes: u64,
    pub max_dataset_bytes: u64,
    pub max_dataset_count: u32,
    pub max_artifact_bytes: u64,
    pub max_artifact_file_bytes: u64,
    pub max_artifact_count: u32,
}

pub const STANDARD_SCRIPT_LIMITS: ResourceLimits = ResourceLimits {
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

pub const MARKET_SCRIPT_LIMITS: ResourceLimits = ResourceLimits { max_dataset_bytes: super::market_datasets::MAX_BYTES as u64, max_dataset_count: super::market_datasets::MAX_COUNT as u32, ..STANDARD_SCRIPT_LIMITS };

/// Required isolation controls.
///
/// Returning this value from a specification does
/// not establish that a runtime has enforced it.
///
/// The runtime adapter must verify actual controls
/// before any researcher-authored code is launched.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct IsolationPolicy {
    pub uid: u32,
    pub gid: u32,

    pub network_disabled: bool,

    pub read_only_root: bool,
    pub read_only_workspace: bool,
    pub read_only_inputs: bool,
    pub read_only_datasets: bool,

    pub drop_all_capabilities: bool,
    pub no_new_privileges: bool,
    pub seccomp_required: bool,

    pub private_pid_namespace: bool,
    pub private_ipc_namespace: bool,
    pub private_cgroup_namespace: bool,

    pub swap_disabled: bool,
    pub restart_disabled: bool,

    pub privileged: bool,
    pub arbitrary_host_mounts: bool,
    pub host_credentials: bool,
    pub host_device_access: bool,
    pub runtime_socket_access: bool,
    pub inherited_host_environment: bool,
    pub gpu_access: bool,
}

pub const REQUIRED_ISOLATION: IsolationPolicy = IsolationPolicy {
    uid: SANDBOX_UID,
    gid: SANDBOX_GID,

    network_disabled: true,

    read_only_root: true,
    read_only_workspace: true,
    read_only_inputs: true,
    read_only_datasets: true,

    drop_all_capabilities: true,
    no_new_privileges: true,
    seccomp_required: true,

    private_pid_namespace: true,
    private_ipc_namespace: true,
    private_cgroup_namespace: true,

    swap_disabled: true,
    restart_disabled: true,

    privileged: false,
    arbitrary_host_mounts: false,
    host_credentials: false,
    host_device_access: false,
    runtime_socket_access: false,
    inherited_host_environment: false,
    gpu_access: false,
};

/// Logical environment identity corresponding to
/// the resolved QEC environment fields.
///
/// This is input data, not an approval decision.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct EnvironmentIdentity {
    pub profile_id: String,
    pub environment_id: String,
    pub version: String,
    pub digest: String,
    pub python_version: String,
}

/// Local trusted environment configuration.
///
/// The logical environment digest and local OCI
/// image ID are distinct fields. Their association
/// must come from trusted worker configuration.
///
/// Creating this value validates its structure,
/// not the authenticity or contents of an OCI image.
/// Actual image inspection is required separately.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ApprovedEnvironment {
    identity: EnvironmentIdentity,
    image_id: String,
    dependencies: Option<DependencyBinding>,
}

impl ApprovedEnvironment {
    pub fn new(identity: EnvironmentIdentity, image_id: &str) -> SpecificationResult<Self> {
        if identity.profile_id != ENVIRONMENT_PROFILE_ID
            || identity.environment_id != ENVIRONMENT_ID
            || identity.version != ENVIRONMENT_VERSION
        {
            return Err(SpecificationError::UnsupportedEnvironment);
        }

        if !is_canonical_sha256(&identity.digest) {
            return Err(SpecificationError::InvalidEnvironmentDigest);
        }

        if !is_canonical_sha256(image_id) {
            return Err(SpecificationError::InvalidImageIdentity);
        }

        if !is_supported_python_version(&identity.python_version) {
            return Err(SpecificationError::UnsupportedPythonVersion);
        }

        Ok(Self {
            identity,
            image_id: image_id.to_owned(),
            dependencies: None,
        })
    }

    /// Trusted administrator approval of a prepared, immutable dependency lock.
    pub fn with_dependencies(mut self, binding: DependencyBinding) -> SpecificationResult<Self> {
        if self.identity.digest != binding.digest()
            || self.image_id != binding.image_id()
            || self.identity.python_version != binding.python_version()
        {
            return Err(SpecificationError::EnvironmentMismatch);
        }
        self.dependencies = Some(binding);
        Ok(self)
    }

    pub fn dependencies(&self) -> Option<&DependencyBinding> {
        self.dependencies.as_ref()
    }

    pub fn identity(&self) -> &EnvironmentIdentity {
        &self.identity
    }

    pub fn image_id(&self) -> &str {
        &self.image_id
    }
}

/// Authorized source selection from a resolved job.
///
/// The caller must independently authorize the project,
/// revision, snapshot and archive reference before
/// supplying the validated workspace.
///
/// Archive byte size and integrity are verified during
/// the preceding source archive validation pipeline.
#[derive(Debug, Clone, Copy)]
pub struct SourceSelection<'a> {
    pub archive_digest: &'a str,
    pub entry_point_file_id: &'a str,
    pub entry_point_path: &'a str,
}

/// Internal projection of a resolved execution job.
///
/// This is not the complete QEC wire schema.
/// Wire parsing, authentication, entitlement checks
/// and lease authority are handled separately.
///
/// There are deliberately no fields for arbitrary
/// executable paths, command arguments, environment
/// variables, host mounts or container image selectors.
#[derive(Debug)]
pub struct LaunchRequest<'a> {
    pub attempt: AttemptIdentity,

    pub mode: &'a str,

    pub source: SourceSelection<'a>,

    pub environment: &'a EnvironmentIdentity,

    pub resource_profile_id: &'a str,
    pub policy_version: &'a str,
    pub limits: ResourceLimits,

    pub parameters: &'a Value,
    pub datasets: &'a [Value],
    pub required_capabilities: &'a [&'a str],
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SpecificationError {
    UnsupportedMode,
    UnsupportedEnvironment,
    InvalidEnvironmentDigest,
    InvalidImageIdentity,
    UnsupportedPythonVersion,
    EnvironmentMismatch,
    UnsupportedResourceProfile,
    UnsupportedPolicyVersion,
    ResourceLimitsMismatch,
    ParametersDisabled,
    DatasetsDisabled,
    CapabilityMismatch,
    SourceDigestMismatch,
    EntryPointMismatch,
}

impl fmt::Display for SpecificationError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        let message = match self {
            Self::UnsupportedMode => "Only SCRIPT execution is supported.",

            Self::UnsupportedEnvironment => "Unsupported execution environment.",

            Self::InvalidEnvironmentDigest => "Invalid immutable environment digest.",

            Self::InvalidImageIdentity => "A canonical immutable image ID is required.",

            Self::UnsupportedPythonVersion => "An exact supported Python 3.12 version is required.",

            Self::EnvironmentMismatch => {
                "Requested environment does not match trusted configuration."
            }

            Self::UnsupportedResourceProfile => "Unsupported resource profile.",

            Self::UnsupportedPolicyVersion => "Unsupported resource policy version.",

            Self::ResourceLimitsMismatch => {
                "Resource limits do not match the effective SCRIPT policy."
            }

            Self::ParametersDisabled => "Structured execution parameters are disabled.",

            Self::DatasetsDisabled => "Dataset inputs are disabled.",

            Self::CapabilityMismatch => "Required capabilities do not match the SCRIPT policy.",

            Self::SourceDigestMismatch => "Authorized source digest does not match the workspace.",

            Self::EntryPointMismatch => {
                "Authorized Python entry point does not match the workspace."
            }
        };

        formatter.write_str(message)
    }
}

impl Error for SpecificationError {}

pub type SpecificationResult<T> = Result<T, SpecificationError>;

/// Immutable launch specification.
///
/// All fields are private. A valid instance can only
/// be obtained through the checked constructor.
///
/// This type does not prove that a sandbox exists,
/// that a staged workspace is mounted, that a lease
/// remains valid or that runtime isolation is active.
#[derive(Debug)]
pub struct SandboxSpecification {
    attempt: AttemptIdentity,

    source_digest: String,
    entry_point_file_id: String,
    entry_point_path: String,
    absolute_entry_point: String,
    native_workspace: bool,
    dataset_digest: Option<String>,
    working_directory: String,

    environment: ApprovedEnvironment,

    limits: ResourceLimits,
    isolation: IsolationPolicy,
}

impl SandboxSpecification {
    pub fn new(
        request: LaunchRequest<'_>,
        approved_environment: &ApprovedEnvironment,
        workspace: &ValidatedWorkspace<'_>,
    ) -> SpecificationResult<Self> {
        if request.mode != "SCRIPT" {
            return Err(SpecificationError::UnsupportedMode);
        }

        if request.environment != approved_environment.identity() {
            return Err(SpecificationError::EnvironmentMismatch);
        }

        if request.resource_profile_id != RESOURCE_PROFILE_ID {
            return Err(SpecificationError::UnsupportedResourceProfile);
        }

        if !matches!(request.policy_version, POLICY_VERSION | NATIVE_WORKSPACE_POLICY | MARKET_DATASET_POLICY) {
            return Err(SpecificationError::UnsupportedPolicyVersion);
        }

        // Initially only the exact resolved standard
        // SCRIPT policy is available.
        //
        // Neither elevated limits nor incomplete
        // policies are accepted.
        let dataset_policy=request.policy_version==MARKET_DATASET_POLICY;
        let expected_limits=if dataset_policy {MARKET_SCRIPT_LIMITS}else{STANDARD_SCRIPT_LIMITS};
        if request.limits != expected_limits {
            return Err(SpecificationError::ResourceLimitsMismatch);
        }

        // Only an empty JSON object is accepted.
        // Null, arrays, scalars and nonempty objects
        // are not equivalent to empty parameters.
        if !request
            .parameters
            .as_object()
            .is_some_and(|object| object.is_empty())
        {
            return Err(SpecificationError::ParametersDisabled);
        }

        let dataset_digest=if dataset_policy {
            let bindings:Vec<super::market_datasets::Binding>=request.datasets.iter().map(|v|serde_json::from_value(v.clone()))
                .collect::<Result<_,_>>().map_err(|_|SpecificationError::DatasetsDisabled)?;
            Some(super::market_datasets::identity(&bindings).map_err(|_|SpecificationError::DatasetsDisabled)?)
        }else{
            if !request.datasets.is_empty(){return Err(SpecificationError::DatasetsDisabled);}
            None
        };
        let native=matches!(request.policy_version,NATIVE_WORKSPACE_POLICY|MARKET_DATASET_POLICY);

        verify_capabilities(request.required_capabilities)?;

        if request.source.archive_digest != workspace.digest() {
            return Err(SpecificationError::SourceDigestMismatch);
        }

        let entry_point = workspace
            .verify_python_entry_point(
                request.source.entry_point_file_id,
                request.source.entry_point_path,
            )
            .map_err(|_| SpecificationError::EntryPointMismatch)?;

        // Use an absolute in-sandbox path.
        //
        // The workspace path has already been
        // validated. An absolute path also prevents
        // a filename beginning with '-' from being
        // interpreted as a Python command-line flag.
        let absolute_entry_point = format!("{WORKSPACE_PATH}/{entry_point}");

        Ok(Self {
            attempt: request.attempt,

            source_digest: workspace.digest().to_owned(),

            entry_point_file_id: request.source.entry_point_file_id.to_owned(),

            entry_point_path: entry_point.to_owned(),

            absolute_entry_point,
            native_workspace: native,
            dataset_digest,
            working_directory: WORKSPACE_PATH.to_owned(),

            environment: approved_environment.clone(),

            limits: expected_limits,

            isolation: IsolationPolicy { read_only_workspace: !native, ..REQUIRED_ISOLATION },
        })
    }

    pub fn attempt(&self) -> &AttemptIdentity {
        &self.attempt
    }

    pub fn mode(&self) -> &'static str {
        "SCRIPT"
    }

    pub fn source_digest(&self) -> &str {
        &self.source_digest
    }

    pub fn entry_point_file_id(&self) -> &str {
        &self.entry_point_file_id
    }

    pub fn entry_point_path(&self) -> &str {
        &self.entry_point_path
    }

    pub fn absolute_entry_point(&self) -> &str {
        &self.absolute_entry_point
    }

    pub fn approved_environment(&self) -> &ApprovedEnvironment {
        &self.environment
    }

    pub fn dependencies(&self) -> Option<&DependencyBinding> {
        self.environment.dependencies()
    }

    pub fn environment(&self) -> &EnvironmentIdentity {
        self.environment.identity()
    }

    pub fn image_id(&self) -> &str {
        self.environment.image_id()
    }

    pub fn resource_profile_id(&self) -> &'static str {
        RESOURCE_PROFILE_ID
    }

    pub fn policy_version(&self) -> &'static str {
        if self.dataset_digest.is_some(){MARKET_DATASET_POLICY}else if self.native_workspace { NATIVE_WORKSPACE_POLICY } else { POLICY_VERSION }
    }

    pub fn limits(&self) -> ResourceLimits {
        self.limits
    }

    pub fn isolation(&self) -> IsolationPolicy {
        self.isolation
    }

    pub fn working_directory(&self) -> &str {
        &self.working_directory
    }

    pub fn native_workspace(&self) -> bool { self.native_workspace }
    pub fn dataset_digest(&self)->Option<&str>{self.dataset_digest.as_deref()}

    pub fn bind_working_directory(&mut self, workspace: &ValidatedWorkspace<'_>, relative: &str) -> SpecificationResult<()> {
        if workspace.digest() != self.source_digest ||
            (!relative.is_empty() && (!self.native_workspace ||
             !workspace.entries().any(|entry| entry.is_folder() && entry.relative_path() == relative))) {
            return Err(SpecificationError::EntryPointMismatch);
        }
        self.working_directory = if relative.is_empty() { WORKSPACE_PATH.to_owned() }
            else { format!("{WORKSPACE_PATH}/{relative}") };
        Ok(())
    }

    pub fn capabilities(&self) -> &'static [&'static str] {
        &REQUIRED_CAPABILITIES
    }

    /// The complete trusted process argument vector.
    ///
    /// A backend must invoke this directly, never
    /// convert it into a shell command.
    ///
    /// If a container image defines an entry point,
    /// the backend must account for it rather than
    /// accidentally prepend another interpreter.
    pub fn argv(&self) -> [&str; 4] {
        [PYTHON_EXECUTABLE, "-B", "-u", &self.absolute_entry_point]
    }

    /// Fixed policy-controlled environment variables.
    ///
    /// The backend must not merge these with arbitrary
    /// inherited host environment variables or secrets.
    ///
    /// Approved image defaults must also be inspected.
    pub fn environment_variables(&self) -> &'static [(&'static str, &'static str)] {
        FIXED_ENVIRONMENT
    }

    pub fn read_only_paths(&self) -> Vec<&'static str> {
        if self.native_workspace { vec![INPUTS_PATH, DATASETS_PATH] } else { vec![WORKSPACE_PATH, INPUTS_PATH, DATASETS_PATH] }
    }

    pub fn writable_paths(&self) -> Vec<&'static str> {
        if self.native_workspace { vec![WORKSPACE_PATH, OUTPUTS_PATH, SCRATCH_PATH] } else { vec![OUTPUTS_PATH, SCRATCH_PATH] }
    }
}

fn verify_capabilities(capabilities: &[&str]) -> SpecificationResult<()> {
    // Length plus membership validation rejects
    // missing, duplicate and additional capabilities.
    let valid = capabilities.len() == REQUIRED_CAPABILITIES.len()
        && REQUIRED_CAPABILITIES
            .iter()
            .all(|required| capabilities.contains(required));

    if valid {
        Ok(())
    } else {
        Err(SpecificationError::CapabilityMismatch)
    }
}

pub(super) fn is_canonical_sha256(value: &str) -> bool {
    let Some(hex) = value.strip_prefix("sha256:") else {
        return false;
    };

    hex.len() == 64
        && hex
            .bytes()
            .all(|byte| byte.is_ascii_digit() || matches!(byte, b'a'..=b'f'))
}

fn is_supported_python_version(value: &str) -> bool {
    let Some(patch) = value.strip_prefix("3.12.") else {
        return false;
    };

    // Require an exact canonical patch version.
    // Tags, ranges and pre-release names are
    // not accepted by the initial Python Core policy.
    patch
        .parse::<u32>()
        .is_ok_and(|number| number.to_string() == patch)
}
