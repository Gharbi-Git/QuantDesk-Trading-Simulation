//! E6.4a/c — Scoped local discovery and recovery.
//!
//! The coordinator supplies the original validated specification and an
//! explicit fenced grant. Never discover ownership from labels alone.
//! No creation, launch, gate release, force removal, or pruning occurs.
//! A failed operation is not retried. The caller must retain the original
//! attempt identity and reconcile again only with renewed exclusive authority.

use std::collections::BTreeSet;
use std::error::Error;
use std::fmt;
use std::time::{Duration, Instant};

use serde_json::{Value, json};

use super::DockerTransport;
use super::owned_source_preparation::{
    ApprovedHelperImage, HelperMode, call, dispose_verified_prepared_volume, helper_labels,
    helper_name, inspect_helper, verify_helper_image, verify_helper_static_configuration,
};
use crate::runtime::cgroup_observer::AttemptParent;
use crate::runtime::docker_container::{ContainerLaunchMode, DockerContainerPlan};
use crate::runtime::docker_engine::verify_engine;
use crate::runtime::docker_image::verify_image;
use crate::runtime::docker_inspection::{
    InspectionExpectation, ProcessObservation, exact, optional_empty, verify_container_observation,
    verify_container_removal_response,
};
use crate::runtime::docker_source::{SourceVolumePlan, verify_source_volume_metadata};
use crate::runtime::reconciliation::{
    InventoryState, ParentState, ProcessState, RecoveryAuthority, RecoveryDecision, decide,
};
use crate::runtime::sandbox_lifecycle::SandboxIdentity;
use crate::runtime::sandbox_specification::{ApprovedEnvironment, SandboxSpecification};

const POLL_INTERVAL: Duration = Duration::from_millis(50);
const MAX_LIST_IDS: usize = 128;
const ZERO_TIMESTAMP: &str = "0001-01-01T00:00:00Z";

#[derive(Debug)]
pub enum RecoveryError {
    Rejected(&'static str),
    Evidence(Box<dyn Error + Send + Sync>),
}
impl fmt::Display for RecoveryError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "Local recovery failed: {self:?}")
    }
}
impl Error for RecoveryError {}
pub type RecoveryResult<T> = Result<T, RecoveryError>;

fn evidence<T, E: Error + Send + Sync + 'static>(result: Result<T, E>) -> RecoveryResult<T> {
    result.map_err(|error| RecoveryError::Evidence(Box::new(error)))
}
fn require(condition: bool, reason: &'static str) -> RecoveryResult<()> {
    if condition {
        Ok(())
    } else {
        Err(RecoveryError::Rejected(reason))
    }
}
fn check_deadline(deadline: Instant) -> RecoveryResult<()> {
    require(Instant::now() < deadline, "Recovery deadline elapsed")
}

/// Original immutable inputs, reconstructed by trusted infrastructure.
/// This request is not supplied by researcher code or inferred from Docker.
#[derive(Clone, Copy)]
pub struct RecoveryRequest<'a> {
    pub specification: &'a SandboxSpecification,
    pub approved_environment: &'a ApprovedEnvironment,
    pub expected_base_reference: &'a str,
    pub provisioner_image_id: &'a str,
    pub engine_id: &'a str,
    pub owner_uid: u32,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ContainerEvidence {
    pub id: String,
    pub observation: ProcessObservation,
}
impl ContainerEvidence {
    fn state(&self) -> ProcessState {
        match self.observation {
            ProcessObservation::NeverStarted => ProcessState::Created,
            ProcessObservation::Running { .. } => ProcessState::Running,
            ProcessObservation::Exited { .. } => ProcessState::Exited,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RecoveryInventory {
    pub state: InventoryState,
    pub execution: Option<ContainerEvidence>,
    pub stage: Option<ContainerEvidence>,
    pub verify: Option<ContainerEvidence>,
    pub keeper: Option<ContainerEvidence>,
    pub source_volume: String,
    pub parent_path: String,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RecoveryReport {
    pub decision: RecoveryDecision,
    pub before: RecoveryInventory,
    pub after: RecoveryInventory,
    pub native_kill_acknowledged: bool,
    pub removed_containers: Vec<String>,
    pub source_disposed: bool,
}

struct Expected<'a> {
    request: RecoveryRequest<'a>,
    source: SourceVolumePlan,
    plan: DockerContainerPlan,
}
impl<'a> Expected<'a> {
    fn new(request: RecoveryRequest<'a>) -> RecoveryResult<Self> {
        require(
            request.specification.approved_environment() == request.approved_environment,
            "Approved environment mismatch",
        )?;
        require(request.owner_uid != 65532, "Untrusted cgroup owner")?;
        require(
            request
                .provisioner_image_id
                .strip_prefix("sha256:")
                .is_some_and(valid_id),
            "Invalid provisioner image",
        )?;
        let source = evidence(SourceVolumePlan::new(
            request.specification,
            request.engine_id,
        ))?;
        let plan = evidence(DockerContainerPlan::from_expected_source(
            request.specification,
            &source,
            ContainerLaunchMode::GatedReference,
        ))?;
        Ok(Self {
            request,
            source,
            plan,
        })
    }
    async fn engine(&self, transport: &DockerTransport, deadline: Instant) -> RecoveryResult<()> {
        check_deadline(deadline)?;
        let engine = evidence(verify_engine(transport, self.request.engine_id, deadline).await)?;
        require(
            engine.cgroup_driver() == self.plan.cgroup_plan().driver().as_str(),
            "Cgroup driver changed",
        )
    }
}

fn valid_id(id: &str) -> bool {
    id.len() == 64
        && id
            .bytes()
            .all(|b| b.is_ascii_digit() || matches!(b, b'a'..=b'f'))
}
fn ids(bytes: &[u8]) -> RecoveryResult<BTreeSet<String>> {
    let text = evidence(std::str::from_utf8(bytes))?;
    let mut result = BTreeSet::new();
    for id in text.lines() {
        require(valid_id(id), "Malformed container listing")?;
        require(result.insert(id.to_owned()), "Duplicate container ID")?;
        require(result.len() <= MAX_LIST_IDS, "Oversized recovery inventory")?;
    }
    Ok(result)
}
fn strings(arguments: &[&str]) -> Vec<String> {
    arguments.iter().map(|s| (*s).to_owned()).collect()
}
async fn list(
    transport: &DockerTransport,
    filters: &[String],
    deadline: Instant,
) -> RecoveryResult<BTreeSet<String>> {
    let mut args = strings(&["container", "ls", "--all", "--no-trunc", "--quiet"]);
    for filter in filters {
        args.push("--filter".to_owned());
        args.push(filter.clone());
    }
    let output = evidence(call(transport, &args, None, deadline).await)?;
    ids(output.stdout())
}
async fn single_identity(
    transport: &DockerTransport,
    name: &str,
    labels: &std::collections::BTreeMap<String, String>,
    deadline: Instant,
) -> RecoveryResult<Option<String>> {
    let by_name = list(transport, &[format!("name={name}")], deadline).await?;
    let filters = labels
        .iter()
        .map(|(k, v)| format!("label={k}={v}"))
        .collect::<Vec<_>>();
    let by_labels = list(transport, &filters, deadline).await?;
    require(
        by_name == by_labels && by_name.len() <= 1,
        "Contradictory container name and labels",
    )?;
    Ok(by_name.into_iter().next())
}
async fn source_present(
    transport: &DockerTransport,
    plan: &SourceVolumePlan,
    deadline: Instant,
) -> RecoveryResult<bool> {
    let filter = format!("name={}", plan.name());
    let output = evidence(
        call(
            transport,
            &strings(&["volume", "ls", "--filter", &filter, "--format", "{{.Name}}"]),
            None,
            deadline,
        )
        .await,
    )?;
    let text = evidence(std::str::from_utf8(output.stdout()))?;
    // Independently enumerate volumes claiming this fenced identity. The
    // deterministic name is not the only discovery dimension.
    let attempt = plan.attempt();
    let fence = attempt.fence_generation().to_string();
    let mut label_args = strings(&["volume", "ls", "--format", "{{.Name}}"]);
    for (key, value) in [
        ("io.quantdesk.engine", plan.engine_id()),
        ("io.quantdesk.execution", attempt.execution_id()),
        ("io.quantdesk.attempt", attempt.attempt_id()),
        ("io.quantdesk.worker", attempt.worker_id()),
        ("io.quantdesk.fence", fence.as_str()),
    ] {
        label_args.push("--filter".to_owned());
        label_args.push(format!("label={key}={value}"));
    }
    let label_output = evidence(call(transport, &label_args, None, deadline).await)?;
    let labelled = evidence(std::str::from_utf8(label_output.stdout()))?;
    require(
        text.lines().eq(labelled.lines()),
        "Contradictory volume name and ownership listing",
    )?;
    if text.is_empty() {
        return Ok(false);
    }
    require(
        text.lines().eq([plan.name()]),
        "Conflicting source volume names",
    )?;
    let output = evidence(transport.inspect_source_volume(plan, deadline).await)?;
    require(output.stderr().is_empty(), "Source inspection diagnostics")?;
    evidence(verify_source_volume_metadata(output.stdout(), plan))?;
    Ok(true)
}

async fn inspect_execution(
    transport: &DockerTransport,
    expected: &Expected<'_>,
    id: String,
    deadline: Instant,
) -> RecoveryResult<ContainerEvidence> {
    let image = evidence(
        verify_image(
            transport,
            expected.request.engine_id,
            expected.request.approved_environment,
            expected.request.expected_base_reference,
            deadline,
        )
        .await,
    )?;
    let identity = evidence(SandboxIdentity::new(
        expected.request.specification.attempt().clone(),
        &id,
    ))?;
    let output = evidence(
        call(
            transport,
            &strings(&["container", "inspect", "--format", "{{json .}}", &id]),
            None,
            deadline,
        )
        .await,
    )?;
    let inspect = |plan: &DockerContainerPlan| {
        verify_container_observation(
            output.stdout(),
            InspectionExpectation {
                plan,
                identity: &identity,
                image_environment: image.environment_variables(),
                image_labels: image.image_labels(),
            },
        )
    };
    // Recovery can recognize exactly the preceding approved local layout.
    // No legacy plan is accepted on the normal create/start/release path.
    let observation = match inspect(&expected.plan) {
        Ok(observation) => observation,
        Err(_) => {
            let legacy = evidence(DockerContainerPlan::legacy_recovery_plan(
                expected.request.specification,
                &expected.source,
            ))?;
            evidence(inspect(&legacy))?
        }
    };
    Ok(ContainerEvidence { id, observation })
}

// Helper completion success is not required during recovery. Its original
// immutable configuration, full identity and coherent process state are.
fn helper_observation(document: &Value) -> RecoveryResult<ProcessObservation> {
    for path in ["/State/Paused", "/State/Restarting", "/State/Dead"] {
        evidence(exact(document, path, json!(false)))?;
    }
    evidence(exact(document, "/State/Error", json!("")))?;
    evidence(optional_empty(document, "/State/Health"))?;
    let status = document.pointer("/State/Status").and_then(Value::as_str);
    let started_at = document
        .pointer("/State/StartedAt")
        .and_then(Value::as_str)
        .ok_or(RecoveryError::Rejected("Missing helper start time"))?;
    let finished_at = document
        .pointer("/State/FinishedAt")
        .and_then(Value::as_str)
        .ok_or(RecoveryError::Rejected("Missing helper finish time"))?;
    let oom = document
        .pointer("/State/OOMKilled")
        .and_then(Value::as_bool)
        .ok_or(RecoveryError::Rejected("Missing helper OOM state"))?;
    let code = document
        .pointer("/State/ExitCode")
        .and_then(Value::as_i64)
        .filter(|n| (0..=255).contains(n))
        .ok_or(RecoveryError::Rejected("Invalid helper exit code"))?;
    let pid = document
        .pointer("/State/Pid")
        .and_then(Value::as_u64)
        .filter(|n| *n <= i32::MAX as u64)
        .ok_or(RecoveryError::Rejected("Invalid helper PID"))?;
    let running = document
        .pointer("/State/Running")
        .and_then(Value::as_bool)
        .ok_or(RecoveryError::Rejected("Missing helper running state"))?;
    let timestamp =
        |s: &str| s != ZERO_TIMESTAMP && crate::runtime::docker_inspection::valid_utc_timestamp(s);
    match status {
        Some("created")
            if !running
                && !oom
                && pid == 0
                && code == 0
                && started_at == ZERO_TIMESTAMP
                && finished_at == ZERO_TIMESTAMP =>
        {
            Ok(ProcessObservation::NeverStarted)
        }
        Some("running")
            if running
                && pid > 0
                && code == 0
                && timestamp(started_at)
                && finished_at == ZERO_TIMESTAMP =>
        {
            Ok(ProcessObservation::Running {
                pid: pid as u32,
                started_at: started_at.to_owned(),
                oom_killed: oom,
            })
        }
        Some("exited")
            if !running && pid == 0 && timestamp(started_at) && timestamp(finished_at) =>
        {
            Ok(ProcessObservation::Exited {
                exit_code: code as i32,
                oom_killed: oom,
                started_at: started_at.to_owned(),
            })
        }
        _ => Err(RecoveryError::Rejected(
            "Contradictory helper process state",
        )),
    }
}
async fn inspect_source_helper(
    transport: &DockerTransport,
    expected: &Expected<'_>,
    image: &ApprovedHelperImage,
    mode: HelperMode,
    id: String,
    deadline: Instant,
) -> RecoveryResult<ContainerEvidence> {
    let document = evidence(inspect_helper(transport, &id, deadline).await)?;
    evidence(verify_helper_static_configuration(
        &document,
        &expected.source,
        image,
        mode,
        &id,
    ))?;
    Ok(ContainerEvidence {
        id,
        observation: helper_observation(&document)?,
    })
}

async fn scan(
    transport: &DockerTransport,
    expected: &Expected<'_>,
    deadline: Instant,
) -> RecoveryResult<(RecoveryInventory, Option<AttemptParent>)> {
    expected.engine(transport, deadline).await?;
    let source_present = source_present(transport, &expected.source, deadline).await?;
    let execution_id = single_identity(
        transport,
        expected.plan.name(),
        expected.plan.labels(),
        deadline,
    )
    .await?;
    let stage_labels = evidence(helper_labels(&expected.source, HelperMode::Stage))?;
    let verify_labels = evidence(helper_labels(&expected.source, HelperMode::Verify))?;
    let stage_id = single_identity(
        transport,
        &helper_name(&expected.source, HelperMode::Stage),
        &stage_labels,
        deadline,
    )
    .await?;
    let verify_id = single_identity(
        transport,
        &helper_name(&expected.source, HelperMode::Verify),
        &verify_labels,
        deadline,
    )
    .await?;
    let keeper_id = if expected.source.native_workspace() {
        let labels = evidence(helper_labels(&expected.source, HelperMode::Keeper))?;
        single_identity(transport, &helper_name(&expected.source, HelperMode::Keeper), &labels, deadline).await?
    } else { None };
    let known_ids: BTreeSet<String> = [&execution_id, &stage_id, &verify_id, &keeper_id]
        .into_iter()
        .filter_map(|id| id.clone())
        .collect();
    let identity_filters = [
        "io.quantdesk.engine",
        "io.quantdesk.execution",
        "io.quantdesk.attempt",
        "io.quantdesk.worker",
        "io.quantdesk.fence",
    ]
    .into_iter()
    .map(|key| format!("label={key}={}", expected.plan.labels()[key]))
    .collect::<Vec<_>>();
    require(
        list(transport, &identity_filters, deadline).await? == known_ids,
        "Unexpected fenced-attempt container",
    )?;
    require(
        list(
            transport,
            &[format!("volume={}", expected.source.name())],
            deadline,
        )
        .await?
            == known_ids,
        "Unexpected source volume consumer",
    )?;
    require(
        known_ids.is_empty() || source_present,
        "Container has no verified source volume",
    )?;
    let execution = match execution_id {
        Some(id) => Some(inspect_execution(transport, expected, id, deadline).await?),
        None => None,
    };
    let (stage, verify, keeper) = if stage_id.is_some() || verify_id.is_some() || keeper_id.is_some() {
        let image = evidence(
            verify_helper_image(
                transport,
                &expected.source,
                expected.request.provisioner_image_id,
                deadline,
            )
            .await,
        )?;
        let stage = match stage_id {
            Some(id) => Some(
                inspect_source_helper(transport, expected, &image, HelperMode::Stage, id, deadline)
                    .await?,
            ),
            None => None,
        };
        let verify = match verify_id {
            Some(id) => Some(
                inspect_source_helper(
                    transport,
                    expected,
                    &image,
                    HelperMode::Verify,
                    id,
                    deadline,
                )
                .await?,
            ),
            None => None,
        };
        let keeper = match keeper_id {
            Some(id) => Some(inspect_source_helper(transport, expected, &image, HelperMode::Keeper, id, deadline).await?),
            None => None,
        };
        (stage, verify, keeper)
    } else {
        (None, None, None)
    };
    let parent = evidence(AttemptParent::pin_for_recovery(
        expected.plan.cgroup_plan(),
        expected.request.owner_uid,
    ))?;
    let parent_state = match &parent {
        None => ParentState::Absent,
        Some(parent) => {
            let events = evidence(parent.observe())?;
            if events.frozen() {
                ParentState::Frozen
            } else if events.populated() {
                ParentState::Populated
            } else {
                ParentState::Empty
            }
        }
    };
    expected.engine(transport, deadline).await?;
    let inventory = RecoveryInventory {
        state: InventoryState {
            execution: execution
                .as_ref()
                .map_or(ProcessState::Absent, ContainerEvidence::state),
            stage: stage
                .as_ref()
                .map_or(ProcessState::Absent, ContainerEvidence::state),
            verify: verify
                .as_ref()
                .map_or(ProcessState::Absent, ContainerEvidence::state),
            parent: parent_state,
            source_present,
        },
        execution,
        stage,
        verify,
        keeper,
        source_volume: expected.source.name().to_owned(),
        parent_path: expected
            .plan
            .cgroup_plan()
            .kernel_parent()
            .as_str()
            .to_owned(),
    };
    check_deadline(deadline)?;
    Ok((inventory, parent))
}

/// E6.4a: bounded read-only discovery of a known attempt, not host-wide pruning.
/// Any contradictory identity or inaccessible evidence is an error, never absence.
pub async fn discover_attempt(
    transport: &DockerTransport,
    request: RecoveryRequest<'_>,
    deadline: Instant,
) -> RecoveryResult<RecoveryInventory> {
    let expected = Expected::new(request)?;
    Ok(scan(transport, &expected, deadline).await?.0)
}

fn same_launch(original: &ContainerEvidence, current: &ContainerEvidence) -> bool {
    if original.id != current.id {
        return false;
    }
    match (&original.observation, &current.observation) {
        (ProcessObservation::NeverStarted, ProcessObservation::NeverStarted) => true,
        (
            ProcessObservation::Running {
                pid: a,
                started_at: first,
                ..
            },
            ProcessObservation::Running {
                pid: b,
                started_at: second,
                ..
            },
        ) => a == b && first == second,
        (
            ProcessObservation::Running {
                started_at: first, ..
            },
            ProcessObservation::Exited {
                started_at: second, ..
            },
        ) => first == second,
        (ProcessObservation::Exited { .. }, ProcessObservation::Exited { .. }) => {
            original.observation == current.observation
        }
        _ => false,
    }
}
async fn pause(deadline: Instant) -> RecoveryResult<()> {
    check_deadline(deadline)?;
    tokio::time::sleep(POLL_INTERVAL.min(deadline.saturating_duration_since(Instant::now()))).await;
    check_deadline(deadline)
}
fn empty(parent: Option<&AttemptParent>) -> RecoveryResult<bool> {
    match parent {
        None => Ok(true),
        Some(parent) => {
            let events = evidence(parent.observe())?;
            Ok(!events.populated() && !events.frozen())
        }
    }
}
async fn verify_absence(
    transport: &DockerTransport,
    id: &str,
    deadline: Instant,
) -> RecoveryResult<()> {
    require(
        list(transport, &[format!("id={id}")], deadline)
            .await?
            .is_empty(),
        "Container still present",
    )
}
async fn remove(transport: &DockerTransport, id: &str, deadline: Instant) -> RecoveryResult<()> {
    check_deadline(deadline)?;
    let output = evidence(
        call(
            transport,
            &strings(&["container", "rm", id]),
            None,
            deadline,
        )
        .await,
    )?;
    evidence(verify_container_removal_response(output.stdout(), id))?;
    verify_absence(transport, id, deadline).await
}

async fn recover_execution(
    transport: &DockerTransport,
    expected: &Expected<'_>,
    original: Option<&ContainerEvidence>,
    parent: Option<&mut AttemptParent>,
    deadline: Instant,
) -> RecoveryResult<bool> {
    let mut killed = false;
    let mut parent = parent;
    expected.engine(transport, deadline).await?;
    // An abandoned populated subtree may remain even after Docker has lost
    // the container record. Only the explicit grant authorizes this action.
    if let Some(parent) = parent.as_deref_mut() {
        let events = evidence(parent.observe())?;
        require(
            !events.frozen(),
            "Frozen parent requires manual reconciliation",
        )?;
        if events.populated() {
            if let Some(original) = original {
                let current =
                    inspect_execution(transport, expected, original.id.clone(), deadline).await?;
                require(
                    same_launch(original, &current),
                    "Execution launch identity changed",
                )?;
                if let ProcessObservation::Running { pid, .. } = current.observation {
                    let process =
                        evidence(crate::runtime::reference_binding::PinnedProcess::open(pid))?;
                    let membership = evidence(process.membership())?;
                    evidence(
                        expected
                            .plan
                            .cgroup_plan()
                            .verify_membership_path(&current.id, &membership),
                    )?;
                    let again =
                        inspect_execution(transport, expected, current.id.clone(), deadline)
                            .await?;
                    require(
                        same_launch(&current, &again),
                        "Execution launch identity changed",
                    )?;
                    evidence(
                        expected
                            .plan
                            .cgroup_plan()
                            .verify_membership_path(&current.id, &evidence(process.membership())?),
                    )?;
                }
            }
            check_deadline(deadline)?;
            evidence(parent.request_tree_kill(deadline))?;
            killed = true;
        }
    }
    loop {
        check_deadline(deadline)?;
        let first = match original {
            Some(original) => {
                let observed =
                    inspect_execution(transport, expected, original.id.clone(), deadline).await?;
                require(
                    same_launch(original, &observed),
                    "Execution launch identity changed",
                )?;
                Some(observed)
            }
            None => None,
        };
        if first
            .as_ref()
            .is_none_or(|c| c.state() != ProcessState::Running)
            && empty(parent.as_deref())?
        {
            pause(deadline).await?;
            let second = match &first {
                Some(first) => {
                    Some(inspect_execution(transport, expected, first.id.clone(), deadline).await?)
                }
                None => None,
            };
            require(first == second, "Terminal execution evidence changed")?;
            if empty(parent.as_deref())? {
                if let Some(first) = first {
                    expected.engine(transport, deadline).await?;
                    remove(transport, &first.id, deadline).await?;
                }
                return Ok(killed);
            }
        }
        pause(deadline).await?;
    }
}

async fn recover_helper(
    transport: &DockerTransport,
    expected: &Expected<'_>,
    original: &ContainerEvidence,
    mode: HelperMode,
    deadline: Instant,
) -> RecoveryResult<()> {
    let image = evidence(
        verify_helper_image(
            transport,
            &expected.source,
            expected.request.provisioner_image_id,
            deadline,
        )
        .await,
    )?;
    let current = inspect_source_helper(
        transport,
        expected,
        &image,
        mode,
        original.id.clone(),
        deadline,
    )
    .await?;
    require(same_launch(original, &current), "Helper launch changed")?;
    if current.state() == ProcessState::Running {
        // Trusted helper has no arbitrary researcher code or custom parent.
        // One bounded daemon stop, never --force removal. An uncertain stop
        // returns immediately and preserves the volume for another grant.
        let output = evidence(
            call(
                transport,
                &strings(&[
                    "container",
                    "stop",
                    "--signal=SIGTERM",
                    "--timeout=2",
                    &current.id,
                ]),
                None,
                deadline,
            )
            .await,
        )?;
        evidence(verify_container_removal_response(
            output.stdout(),
            &current.id,
        ))?;
    }
    let first = inspect_source_helper(
        transport,
        expected,
        &image,
        mode,
        original.id.clone(),
        deadline,
    )
    .await?;
    require(
        same_launch(original, &first) && first.state() != ProcessState::Running,
        "Helper not terminal",
    )?;
    pause(deadline).await?;
    let second = inspect_source_helper(
        transport,
        expected,
        &image,
        mode,
        original.id.clone(),
        deadline,
    )
    .await?;
    require(first == second, "Helper terminal evidence changed")?;
    expected.engine(transport, deadline).await?;
    remove(transport, &original.id, deadline).await
}

/// E6.4c: recover one known fenced attempt. Every error leaves the operation
/// unresolved; no successful report is fabricated from partial evidence.
/// The grant is consumed; retry requires fresh authoritative exclusivity.
pub async fn reconcile_attempt(
    transport: &DockerTransport,
    request: RecoveryRequest<'_>,
    authority: RecoveryAuthority,
    deadline: Instant,
) -> RecoveryResult<RecoveryReport> {
    let expected = Expected::new(request)?;
    let deadline = match &authority {
        RecoveryAuthority::Abandoned(grant) => {
            require(
                grant.permits(
                    request.specification.attempt(),
                    request.engine_id,
                    Instant::now(),
                ),
                "Stale, mismatched or expired recovery grant",
            )?;
            deadline.min(grant.expires_at())
        }
        _ => deadline,
    };
    let (before, mut parent) = scan(transport, &expected, deadline).await?;
    let decision = decide(
        before.state,
        &authority,
        request.specification.attempt(),
        request.engine_id,
        Instant::now(),
    );
    if decision != RecoveryDecision::Recover {
        return Ok(RecoveryReport {
            decision,
            after: before.clone(),
            before,
            native_kill_acknowledged: false,
            removed_containers: Vec::new(),
            source_disposed: false,
        });
    }
    let RecoveryAuthority::Abandoned(grant) = authority else {
        return Err(RecoveryError::Rejected("Recovery authority missing"));
    };
    let mut removed_containers = Vec::new();
    let native_kill_acknowledged = recover_execution(
        transport,
        &expected,
        before.execution.as_ref(),
        parent.as_mut(),
        deadline,
    )
    .await?;
    if let Some(execution) = &before.execution {
        removed_containers.push(execution.id.clone());
    }
    for (helper, mode) in [
        (before.stage.as_ref(), HelperMode::Stage),
        (before.verify.as_ref(), HelperMode::Verify),
        (before.keeper.as_ref(), HelperMode::Keeper),
    ] {
        if let Some(helper) = helper {
            recover_helper(transport, &expected, helper, mode, deadline).await?;
            removed_containers.push(helper.id.clone());
        }
    }
    let (intermediate, _) = scan(transport, &expected, deadline).await?;
    require(
        intermediate.execution.is_none()
            && intermediate.stage.is_none()
            && intermediate.verify.is_none()
            && intermediate.keeper.is_none(),
        "Containers remain after cleanup",
    )?;
    require(
        intermediate.state.source_present == before.state.source_present,
        "Source presence changed unexpectedly",
    )?;
    if let Some(parent) = parent.as_mut() {
        require(
            intermediate.state.parent == ParentState::Empty && empty(Some(parent))?,
            "Parent not quiescent",
        )?;
        pause(deadline).await?;
        require(empty(Some(parent))?, "Parent repopulated")?;
        check_deadline(deadline)?;
        evidence(parent.remove_empty())?;
    } else {
        require(
            intermediate.state.parent == ParentState::Absent,
            "Unexpected parent appeared",
        )?;
    }
    let source_disposed = grant.dispose_source() && before.state.source_present;
    if source_disposed {
        evidence(dispose_verified_prepared_volume(transport, &expected.source, deadline).await)?;
    }
    let (after, _) = scan(transport, &expected, deadline).await?;
    pause(deadline).await?;
    let (confirmed, _) = scan(transport, &expected, deadline).await?;
    require(
        after == confirmed
            && after.execution.is_none()
            && after.stage.is_none()
            && after.verify.is_none()
            && after.keeper.is_none()
            && after.state.parent == ParentState::Absent
            && after.state.source_present == (before.state.source_present && !source_disposed),
        "Final recovery evidence incomplete",
    )?;
    Ok(RecoveryReport {
        decision,
        before,
        after,
        native_kill_acknowledged,
        removed_containers,
        source_disposed,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rejects_malformed_or_duplicate_ids() {
        let id = "a".repeat(64);
        assert_eq!(ids(format!("{id}\n").as_bytes()).unwrap().len(), 1);
        assert!(ids(format!("{id}\n{id}\n").as_bytes()).is_err());
        assert!(ids(b"123\n").is_err());
        assert!(ids(b"\n").is_err());
    }
    #[test]
    fn changed_launch_is_not_terminal_evidence() {
        let first = ContainerEvidence {
            id: "a".repeat(64),
            observation: ProcessObservation::Running {
                pid: 1,
                started_at: "one".to_owned(),
                oom_killed: false,
            },
        };
        let mut second = ContainerEvidence {
            id: first.id.clone(),
            observation: ProcessObservation::Exited {
                exit_code: 137,
                oom_killed: false,
                started_at: "two".to_owned(),
            },
        };
        assert!(!same_launch(&first, &second));
        second.observation = ProcessObservation::Exited {
            exit_code: 137,
            oom_killed: false,
            started_at: "one".to_owned(),
        };
        assert!(same_launch(&first, &second));
        assert!(!same_launch(&second, &first));
    }
    #[test]
    fn helper_running_oom_does_not_establish_exit() {
        let mut doc = json!({"State":{"Paused":false,"Restarting":false,"Dead":false,"Error":"", "Status":"running", "Pid":12,"ExitCode":0,"OOMKilled":true,"Running":true,"StartedAt":"2026-12-09T00:00:00Z","FinishedAt":ZERO_TIMESTAMP}});
        assert!(matches!(
            helper_observation(&doc),
            Ok(ProcessObservation::Running {
                pid: 12,
                oom_killed: true,
                ..
            })
        ));
        doc["State"]["Pid"] = json!(0);
        assert!(helper_observation(&doc).is_err());
    }

    #[test]
    fn helper_state_rejects_false_exit_and_accepts_nonzero() {
        let mut doc = json!({"State":{"Paused":false,"Restarting":false,"Dead":false,"Error":"", "Status":"exited", "Pid":0,"ExitCode":137,"OOMKilled":false,"Running":false,"StartedAt":"2026-12-09T00:00:00Z","FinishedAt":"2026-12-09T00:00:01Z"}});
        assert!(matches!(
            helper_observation(&doc),
            Ok(ProcessObservation::Exited { exit_code: 137, .. })
        ));
        doc["State"]["Pid"] = json!(12);
        assert!(helper_observation(&doc).is_err());
    }
}
