//! M05 trusted Docker source-volume binding.
//!
//! Separates the expected volume configuration,
//! trusted staging receipt and daemon inspection.
//!
//! This module does not allocate or remove volumes,
//! write source files or create execution containers.
//!
//! Docker labels are not cryptographic evidence of
//! volume contents. The trusted provisioner must
//! prevent volume replacement and concurrent writers.

use std::collections::BTreeMap;
use std::error::Error;
use std::fmt;
use std::time::Instant;

use serde::{Deserialize, Serialize};
use serde_json::Value;
use sha2::{Digest, Sha256};

use super::docker_engine::{EngineError, verify_engine};

use super::docker_transport::{DockerTransport, MAX_DOCKER_STDOUT_BYTES, TransportError};

use super::sandbox_lifecycle::AttemptIdentity;

use super::sandbox_specification::{SandboxSpecification, SourceSelection, WORKSPACE_PATH};

use super::validated_workspace::ValidatedWorkspace;

use super::workspace_manifest::validate_identifier;

pub const SOURCE_VOLUME_PURPOSE: &str = "m05-prepared-source";

const VOLUME_PREFIX: &str = "quantdesk-m05-source-";

const HASH_DOMAIN: &[u8] = b"QuantDesk/M05/source-volume/v1\0";

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SourceBindingError {
    Engine(EngineError),
    Transport(TransportError),
    InvalidEngineIdentity,
    InvalidResponse(&'static str),
    PolicyMismatch(&'static str),
    ReceiptMismatch,
    DeadlineExceeded,
}

impl fmt::Display for SourceBindingError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Engine(error) => {
                write!(formatter, "Docker Engine: {error}")
            }

            Self::Transport(error) => {
                write!(formatter, "Docker transport: {error}")
            }

            Self::InvalidEngineIdentity => formatter.write_str("Invalid trusted engine identity."),

            Self::InvalidResponse(reason) => {
                write!(formatter, "Invalid source volume response: {reason}")
            }

            Self::PolicyMismatch(reason) => {
                write!(formatter, "Source volume policy mismatch: {reason}")
            }

            Self::ReceiptMismatch => {
                formatter.write_str("Trusted staging receipt does not match the source plan.")
            }

            Self::DeadlineExceeded => {
                formatter.write_str("Source volume verification deadline exceeded.")
            }
        }
    }
}

impl Error for SourceBindingError {}

impl From<EngineError> for SourceBindingError {
    fn from(error: EngineError) -> Self {
        Self::Engine(error)
    }
}

impl From<TransportError> for SourceBindingError {
    fn from(error: TransportError) -> Self {
        Self::Transport(error)
    }
}

pub type SourceBindingResult<T> = Result<T, SourceBindingError>;

/// Exact ownership and source metadata expected on
/// a dedicated attempt-specific Docker volume.
///
/// Labels are serialized for trusted provisioning
/// and decoded independently during inspection.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct SourceVolumeLabels {
    #[serde(rename = "io.quantdesk.purpose")]
    purpose: String,

    #[serde(rename = "io.quantdesk.engine")]
    engine_id: String,

    #[serde(rename = "io.quantdesk.execution")]
    execution_id: String,

    #[serde(rename = "io.quantdesk.attempt")]
    attempt_id: String,

    #[serde(rename = "io.quantdesk.worker")]
    worker_id: String,

    #[serde(rename = "io.quantdesk.fence")]
    fence_generation: String,

    #[serde(rename = "io.quantdesk.source.digest")]
    archive_digest: String,

    #[serde(rename = "io.quantdesk.source.entry-id")]
    entry_point_file_id: String,

    #[serde(rename = "io.quantdesk.source.entry-path")]
    entry_point_path: String,
}

/// Immutable plan for a dedicated source volume.
///
/// A plan does not establish that a volume exists
/// or that the workspace has been materialized.
#[derive(Debug)]
pub struct SourceVolumePlan {
    attempt: AttemptIdentity,
    name: String,
    subpath: String,
    labels: SourceVolumeLabels,
    native_workspace: bool,
    dataset_digest: Option<String>,
}

impl SourceVolumePlan {
    pub fn new(specification: &SandboxSpecification, engine_id: &str) -> SourceBindingResult<Self> {
        let mut plan = Self::from_validated_selection(
            specification.attempt().clone(),
            engine_id,
            SourceSelection {
                archive_digest: specification.source_digest(),

                entry_point_file_id: specification.entry_point_file_id(),

                entry_point_path: specification.entry_point_path(),
            },
        )?;
        plan.native_workspace = specification.native_workspace();
        plan.dataset_digest=specification.dataset_digest().map(str::to_owned);
        Ok(plan)
    }

    /// Constructs the expected source volume plan from
    /// independently validated source material.
    ///
    /// The attempt identity, engine identity and source
    /// selection must originate from trusted infrastructure.
    ///
    /// This function does not authorize execution, allocate
    /// Docker resources or issue a staging receipt.
    pub fn from_workspace(
        attempt: AttemptIdentity,
        engine_id: &str,
        workspace: &ValidatedWorkspace<'_>,
        selection: SourceSelection<'_>,
    ) -> SourceBindingResult<Self> {
        if workspace.digest() != selection.archive_digest {
            return Err(SourceBindingError::PolicyMismatch(
                "Source archive digest differs.",
            ));
        }

        workspace
            .verify_python_entry_point(selection.entry_point_file_id, selection.entry_point_path)
            .map_err(|_| {
                SourceBindingError::PolicyMismatch("Selected Python entry point differs.")
            })?;

        Self::from_validated_selection(attempt, engine_id, selection)
    }

    /// Shared construction for already validated source
    /// selections.
    ///
    /// Both construction paths must produce identical
    /// volume identities, labels and workspace subpaths.
    fn from_validated_selection(
        attempt: AttemptIdentity,
        engine_id: &str,
        selection: SourceSelection<'_>,
    ) -> SourceBindingResult<Self> {
        validate_identifier(engine_id).map_err(|_| SourceBindingError::InvalidEngineIdentity)?;

        let name = derive_volume_name(engine_id, &attempt);

        let subpath = format!("attempt-{}/workspace", attempt.attempt_id(),);

        let labels = SourceVolumeLabels {
            purpose: SOURCE_VOLUME_PURPOSE.to_owned(),

            engine_id: engine_id.to_owned(),

            execution_id: attempt.execution_id().to_owned(),

            attempt_id: attempt.attempt_id().to_owned(),

            worker_id: attempt.worker_id().to_owned(),

            fence_generation: attempt.fence_generation().to_string(),

            archive_digest: selection.archive_digest.to_owned(),

            entry_point_file_id: selection.entry_point_file_id.to_owned(),

            entry_point_path: selection.entry_point_path.to_owned(),
        };

        Ok(Self {
            attempt,
            name,
            subpath,
            labels,
            native_workspace: false,
            dataset_digest: None,
        })
    }

    pub fn native_workspace(&self) -> bool { self.native_workspace }
    pub fn dataset_digest(&self)->Option<&str>{self.dataset_digest.as_deref()}
    pub(super) fn dataset_mount_argument(&self)->Option<String>{
        self.dataset_digest().map(|_|format!("type=volume,source={},target=/datasets,volume-subpath=attempt-{}/datasets,readonly,volume-nocopy",self.name(),self.attempt().attempt_id()))
    }

    pub(super) fn volume_options(&self) -> BTreeMap<String, Value> {
        if !self.native_workspace { return BTreeMap::new(); }
        BTreeMap::from([
            ("type".into(), Value::String("tmpfs".into())),
            ("device".into(), Value::String("tmpfs".into())),
            ("o".into(), Value::String("size=64m,nr_inodes=576,uid=65532,gid=65532,mode=0700,nosuid,nodev,noexec".into())),
        ])
    }

    pub fn attempt(&self) -> &AttemptIdentity {
        &self.attempt
    }

    pub fn name(&self) -> &str {
        &self.name
    }

    pub fn subpath(&self) -> &str {
        &self.subpath
    }

    pub fn engine_id(&self) -> &str {
        &self.labels.engine_id
    }

    pub fn labels(&self) -> &SourceVolumeLabels {
        &self.labels
    }

    pub fn archive_digest(&self) -> &str {
        &self.labels.archive_digest
    }

    pub fn entry_point_file_id(&self) -> &str {
        &self.labels.entry_point_file_id
    }

    pub fn entry_point_path(&self) -> &str {
        &self.labels.entry_point_path
    }

    /// Deterministic mount expectation; not evidence of a prepared volume.
    pub(super) fn expected_mount_argument(&self) -> String {
        format!(
            "type=volume,source={},target={},volume-subpath={},{}volume-nocopy",
            self.name(),
            WORKSPACE_PATH,
            self.subpath(),
            if self.native_workspace { "" } else { "readonly," }
        )
    }

    pub fn matches_specification(&self, specification: &SandboxSpecification) -> bool {
        self.native_workspace == specification.native_workspace()
            && self.dataset_digest()==specification.dataset_digest()
            && self.attempt() == specification.attempt()
            && self.archive_digest() == specification.source_digest()
            && self.entry_point_file_id() == specification.entry_point_file_id()
            && self.entry_point_path() == specification.entry_point_path()
    }

    fn matches_receipt(&self, receipt: &TrustedStagingReceipt) -> bool {
        self.attempt() == &receipt.attempt
            && self.engine_id() == receipt.engine_id
            && self.name() == receipt.volume_name
            && self.subpath() == receipt.workspace_subpath
            && self.archive_digest() == receipt.archive_digest
            && self.entry_point_file_id() == receipt.entry_point_file_id
            && self.entry_point_path() == receipt.entry_point_path
    }
}

/// Evidence supplied by the trusted source provisioner.
///
/// This is deliberately distinct from a job request.
///
/// The trusted provisioner must construct it only
/// after successful Linux materialization into the
/// expected volume, verifying source identity and
/// exclusive access.
///
/// This structure is not a signed receipt. Creating
/// it does not independently prove those facts.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TrustedStagingReceipt {
    pub attempt: AttemptIdentity,
    pub engine_id: String,
    pub volume_name: String,
    pub workspace_subpath: String,
    pub archive_digest: String,
    pub entry_point_file_id: String,
    pub entry_point_path: String,
}

/// A source volume whose expected metadata matches
/// a separately supplied trusted staging receipt.
///
/// This is an in-memory checked binding, not durable
/// ownership authority or proof of current contents.
///
/// Reinspection and exclusive control are required
/// at container creation and startup.
#[derive(Debug)]
pub struct PreparedSourceBinding {
    plan: SourceVolumePlan,
}

impl PreparedSourceBinding {
    pub fn plan(&self) -> &SourceVolumePlan {
        &self.plan
    }

    pub fn matches_specification(&self, specification: &SandboxSpecification) -> bool {
        self.plan.matches_specification(specification)
    }

    /// Generates a fixed Docker mount specification.
    ///
    /// Mount only the prepared workspace subdirectory,
    /// never the root of the source volume.
    pub fn mount_argument(&self) -> String {
        self.plan.expected_mount_argument()
    }
}

#[derive(Deserialize)]
struct VolumeDocument {
    #[serde(rename = "Name")]
    name: String,

    #[serde(rename = "Driver")]
    driver: String,

    #[serde(rename = "Scope")]
    scope: String,

    #[serde(rename = "Labels")]
    labels: SourceVolumeLabels,

    #[serde(rename = "Options")]
    options: Option<BTreeMap<String, Value>>,
}

/// Checks the configured daemon and inspects the
/// exact planned source volume.
///
/// All operations share one absolute deadline.
///
/// No automatic volume creation or retry occurs.
pub async fn verify_prepared_source(
    transport: &DockerTransport,
    plan: SourceVolumePlan,
    receipt: &TrustedStagingReceipt,
    deadline: Instant,
) -> SourceBindingResult<PreparedSourceBinding> {
    if !plan.matches_receipt(receipt) {
        return Err(SourceBindingError::ReceiptMismatch);
    }

    check_deadline(deadline)?;

    verify_engine(transport, plan.engine_id(), deadline).await?;

    let output = transport.inspect_source_volume(&plan, deadline).await?;

    let binding = verify_source_volume_document(output.stdout(), plan, receipt)?;

    check_deadline(deadline)?;

    Ok(binding)
}

/// Pure validation of a bounded Docker volume
/// inspection document and trusted staging receipt.
pub fn verify_source_volume_document(
    bytes: &[u8],
    plan: SourceVolumePlan,
    receipt: &TrustedStagingReceipt,
) -> SourceBindingResult<PreparedSourceBinding> {
    if !plan.matches_receipt(receipt) {
        return Err(SourceBindingError::ReceiptMismatch);
    }
    verify_source_volume_metadata(bytes, &plan)?;

    Ok(PreparedSourceBinding { plan })
}

/// Verifies the planned Docker volume metadata
/// without requiring an already issued staging
/// receipt.
///
/// This establishes metadata agreement only.
/// It does not prove source content integrity
/// or authorize execution.
pub(super) fn verify_source_volume_metadata(
    bytes: &[u8],
    plan: &SourceVolumePlan,
) -> SourceBindingResult<()> {
    if bytes.is_empty() || bytes.len() > MAX_DOCKER_STDOUT_BYTES {
        return Err(SourceBindingError::InvalidResponse(
            "Volume inspection response size is invalid.",
        ));
    }

    let shape: Value = serde_json::from_slice(bytes)
        .map_err(|_| SourceBindingError::InvalidResponse("Malformed volume inspection JSON."))?;

    if !shape.is_object() || !shape.get("Labels").is_some_and(Value::is_object) {
        return Err(SourceBindingError::InvalidResponse(
            "Expected volume and Labels objects.",
        ));
    }

    // Decode original bytes so duplicate consumed
    // properties, including ownership labels,
    // cannot silently overwrite each other.
    let document: VolumeDocument = serde_json::from_slice(bytes)
        .map_err(|_| SourceBindingError::InvalidResponse("Invalid volume inspection fields."))?;

    require(
        document.name == plan.name(),
        "Unexpected source volume name.",
    )?;

    require(
        document.driver == "local",
        "Only the local volume driver is permitted.",
    )?;

    require(
        document.scope == "local",
        "Only local volume scope is permitted.",
    )?;

    // Custom local-driver options can request host
    // directories, remote filesystems or devices.
    // None are permitted for this initial policy.
    require(
        document.options.unwrap_or_default() == plan.volume_options(),
        "Source volume options differ from the admitted policy.",
    )?;

    require(
        document.labels == plan.labels,
        "Volume ownership or source labels differ.",
    )?;

    Ok(())
}

fn derive_volume_name(engine_id: &str, attempt: &AttemptIdentity) -> String {
    let mut hasher = Sha256::new();

    hasher.update(HASH_DOMAIN);

    // Length-prefixed fields avoid ambiguous identity
    // concatenations. Source digest is deliberately
    // excluded from the volume name: changing source
    // must not silently allocate a second volume for
    // the same fenced attempt.
    for field in [
        engine_id,
        attempt.execution_id(),
        attempt.attempt_id(),
        attempt.worker_id(),
    ] {
        hasher.update((field.len() as u64).to_be_bytes());

        hasher.update(field.as_bytes());
    }

    hasher.update(attempt.fence_generation().to_be_bytes());

    format!("{VOLUME_PREFIX}{:x}", hasher.finalize())
}

fn check_deadline(deadline: Instant) -> SourceBindingResult<()> {
    if Instant::now() < deadline {
        Ok(())
    } else {
        Err(SourceBindingError::DeadlineExceeded)
    }
}

fn require(condition: bool, reason: &'static str) -> SourceBindingResult<()> {
    if condition {
        Ok(())
    } else {
        Err(SourceBindingError::PolicyMismatch(reason))
    }
}
