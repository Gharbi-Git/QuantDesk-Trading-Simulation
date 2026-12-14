//! Test-only serializer adapter; not part of runner production execution.
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{env, error::Error, fs};

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct WireCase {
    name: String,
    schema: String,
    payload: String,
}

fn round_trip<T: serde::de::DeserializeOwned + Serialize>(
    payload: &str,
) -> Result<String, serde_json::Error> {
    let value: T = serde_json::from_str(payload)?;
    serde_json::to_string(&value)
}

fn main() -> Result<(), Box<dyn Error>> {
    let args: Vec<String> = env::args().collect();
    if args.len() != 3 {
        return Err("Expected input and output paths".into());
    }
    let mut cases: Vec<WireCase> = serde_json::from_str(&fs::read_to_string(&args[1])?)?;
    for case in &mut cases {
        case.payload = match case.schema.as_str() {
            "artifact-availability" => round_trip::<ArtifactAvailabilityMessage>(&case.payload)?,
            "error" => round_trip::<ErrorMessage>(&case.payload)?,
            "event-page" => round_trip::<EventPageMessage>(&case.payload)?,
            "event" => round_trip::<EventMessage>(&case.payload)?,
            "receipt" => round_trip::<ReceiptMessage>(&case.payload)?,
            "result" => round_trip::<ResultMessage>(&case.payload)?,
            "status" => round_trip::<StatusMessage>(&case.payload)?,
            "submission" => round_trip::<SubmissionMessage>(&case.payload)?,
            "claim-request" => round_trip::<ClaimRequestMessage>(&case.payload)?,
            "claim-response" => round_trip::<ClaimResponseMessage>(&case.payload)?,
            "job" => round_trip::<JobMessage>(&case.payload)?,
            "lease-request" => round_trip::<LeaseRequestMessage>(&case.payload)?,
            "lease-response" => round_trip::<LeaseResponseMessage>(&case.payload)?,
            "recovery-evidence" => round_trip::<RecoveryEvidenceMessage>(&case.payload)?,
            "report-receipt" => round_trip::<ReportReceiptMessage>(&case.payload)?,
            "specification" => round_trip::<SpecificationMessage>(&case.payload)?,
            "stop-ack" => round_trip::<StopAckMessage>(&case.payload)?,
            "user-results" => round_trip::<UserResultsMessage>(&case.payload)?,
            "worker-error" => round_trip::<WorkerErrorMessage>(&case.payload)?,
            "worker-report" => round_trip::<WorkerReportMessage>(&case.payload)?,
            _ => return Err(format!("Unknown QEC message: {}", case.schema).into()),
        };
    }
    fs::write(&args[2], serde_json::to_vec(&cases)?)?;
    Ok(())
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct ArtifactAvailabilityMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "artifactId")]
    artifact_id: String,
    #[serde(rename = "status")]
    status: String,
    #[serde(rename = "reason", skip_serializing_if = "Option::is_none")]
    reason: Option<String>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct ErrorMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "error")]
    error: Value,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct EventPageMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "events")]
    events: Vec<Value>,
    #[serde(rename = "earliestAvailableSequence")]
    earliest_available_sequence: i64,
    #[serde(rename = "latestSequence")]
    latest_sequence: i64,
    #[serde(rename = "nextAfterSequence")]
    next_after_sequence: i64,
    #[serde(rename = "hasMore")]
    has_more: bool,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct EventMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "eventSequence")]
    event_sequence: i64,
    #[serde(rename = "occurredAt")]
    occurred_at: String,
    #[serde(rename = "type")]
    r#type: String,
    #[serde(rename = "payload")]
    payload: Value,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct ReceiptMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "state")]
    state: String,
    #[serde(rename = "submittedAt")]
    submitted_at: String,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct ResultMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "resultId")]
    result_id: String,
    #[serde(rename = "state")]
    state: String,
    #[serde(rename = "submittedAt")]
    submitted_at: String,
    #[serde(rename = "completedAt")]
    completed_at: String,
    #[serde(rename = "process")]
    process: Value,
    #[serde(rename = "output")]
    output: Value,
    #[serde(rename = "diagnostics")]
    diagnostics: Vec<Value>,
    #[serde(rename = "structuredResults")]
    structured_results: Value,
    #[serde(rename = "artifacts")]
    artifacts: Value,
    #[serde(rename = "resourceUsage")]
    resource_usage: Value,
    #[serde(rename = "reproducibility")]
    reproducibility: Value,
    #[serde(rename = "stopReason", skip_serializing_if = "Option::is_none")]
    stop_reason: Option<String>,
    #[serde(rename = "error", skip_serializing_if = "Option::is_none")]
    error: Option<Value>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct StatusMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "state")]
    state: String,
    #[serde(rename = "stateRevision")]
    state_revision: i64,
    #[serde(rename = "submittedAt")]
    submitted_at: String,
    #[serde(rename = "stateChangedAt")]
    state_changed_at: String,
    #[serde(rename = "latestEventSequence")]
    latest_event_sequence: i64,
    #[serde(rename = "startedAt", skip_serializing_if = "Option::is_none")]
    started_at: Option<String>,
    #[serde(rename = "completedAt", skip_serializing_if = "Option::is_none")]
    completed_at: Option<String>,
    #[serde(rename = "stopReason", skip_serializing_if = "Option::is_none")]
    stop_reason: Option<String>,
    #[serde(rename = "stopRequestedAt", skip_serializing_if = "Option::is_none")]
    stop_requested_at: Option<String>,
    #[serde(rename = "resultId", skip_serializing_if = "Option::is_none")]
    result_id: Option<String>,
    #[serde(rename = "error", skip_serializing_if = "Option::is_none")]
    error: Option<Value>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct SubmissionMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "projectId")]
    project_id: String,
    #[serde(rename = "expectedRevision")]
    expected_revision: String,
    #[serde(rename = "entryPointFileId")]
    entry_point_file_id: String,
    #[serde(rename = "mode")]
    mode: String,
    #[serde(
        rename = "environmentProfileId",
        skip_serializing_if = "Option::is_none"
    )]
    environment_profile_id: Option<String>,
    #[serde(rename = "resourceProfileId", skip_serializing_if = "Option::is_none")]
    resource_profile_id: Option<String>,
    #[serde(rename = "parameters", skip_serializing_if = "Option::is_none")]
    parameters: Option<Value>,
    #[serde(rename = "datasets", skip_serializing_if = "Option::is_none")]
    datasets: Option<Vec<Value>>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct ClaimRequestMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "claimId")]
    claim_id: String,
    #[serde(rename = "workerId")]
    worker_id: String,
    #[serde(rename = "capabilities")]
    capabilities: Vec<Value>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct ClaimResponseMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "claimId")]
    claim_id: String,
    #[serde(rename = "serverTime")]
    server_time: String,
    #[serde(rename = "disposition")]
    disposition: String,
    #[serde(rename = "job", skip_serializing_if = "Option::is_none")]
    job: Option<Value>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct JobMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "ownerId")]
    owner_id: String,
    #[serde(rename = "attemptId")]
    attempt_id: String,
    #[serde(rename = "workerId")]
    worker_id: String,
    #[serde(rename = "fenceGeneration")]
    fence_generation: i64,
    #[serde(rename = "dispatchedAt")]
    dispatched_at: String,
    #[serde(rename = "leaseExpiresAt")]
    lease_expires_at: String,
    #[serde(rename = "preparationDeadlineAt")]
    preparation_deadline_at: String,
    #[serde(rename = "executionDeadlineAt")]
    execution_deadline_at: String,
    #[serde(rename = "specification")]
    specification: Value,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct LeaseRequestMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "attemptId")]
    attempt_id: String,
    #[serde(rename = "fenceGeneration")]
    fence_generation: i64,
    #[serde(rename = "renewalId")]
    renewal_id: String,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct LeaseResponseMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "attemptId")]
    attempt_id: String,
    #[serde(rename = "fenceGeneration")]
    fence_generation: i64,
    #[serde(rename = "renewalId")]
    renewal_id: String,
    #[serde(rename = "serverTime")]
    server_time: String,
    #[serde(rename = "leaseExpiresAt")]
    lease_expires_at: String,
    #[serde(rename = "authority")]
    authority: String,
    #[serde(rename = "stopDirective", skip_serializing_if = "Option::is_none")]
    stop_directive: Option<Value>,
    #[serde(
        rename = "finalizationDeadlineAt",
        skip_serializing_if = "Option::is_none"
    )]
    finalization_deadline_at: Option<String>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct RecoveryEvidenceMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "recoveryId")]
    recovery_id: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "originalAttemptId")]
    original_attempt_id: String,
    #[serde(rename = "originalFenceGeneration")]
    original_fence_generation: i64,
    #[serde(rename = "cleanupEvidence")]
    cleanup_evidence: Value,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct ReportReceiptMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "attemptId")]
    attempt_id: String,
    #[serde(rename = "fenceGeneration")]
    fence_generation: i64,
    #[serde(rename = "reportId")]
    report_id: String,
    #[serde(rename = "reportSequence")]
    report_sequence: i64,
    #[serde(rename = "acceptedAt")]
    accepted_at: String,
    #[serde(rename = "disposition")]
    disposition: String,
    #[serde(rename = "resultId", skip_serializing_if = "Option::is_none")]
    result_id: Option<String>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct SpecificationMessage {
    #[serde(rename = "mode")]
    mode: String,
    #[serde(rename = "source")]
    source: Value,
    #[serde(rename = "environment")]
    environment: Value,
    #[serde(rename = "resources")]
    resources: Value,
    #[serde(rename = "parameters")]
    parameters: Value,
    #[serde(rename = "datasets")]
    datasets: Vec<Value>,
    #[serde(rename = "requiredCapabilities")]
    required_capabilities: Vec<Value>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct StopAckMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "attemptId")]
    attempt_id: String,
    #[serde(rename = "fenceGeneration")]
    fence_generation: i64,
    #[serde(rename = "directiveStateRevision")]
    directive_state_revision: i64,
    #[serde(rename = "acknowledgedAt")]
    acknowledged_at: String,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct UserResultsMessage {
    #[serde(rename = "metrics", skip_serializing_if = "Option::is_none")]
    metrics: Option<Vec<Value>>,
    #[serde(rename = "tables", skip_serializing_if = "Option::is_none")]
    tables: Option<Vec<Value>>,
    #[serde(rename = "charts", skip_serializing_if = "Option::is_none")]
    charts: Option<Vec<Value>>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct WorkerErrorMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "error")]
    error: Value,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct WorkerReportMessage {
    #[serde(rename = "contractVersion")]
    contract_version: String,
    #[serde(rename = "executionId")]
    execution_id: String,
    #[serde(rename = "attemptId")]
    attempt_id: String,
    #[serde(rename = "fenceGeneration")]
    fence_generation: i64,
    #[serde(rename = "reportId")]
    report_id: String,
    #[serde(rename = "reportSequence")]
    report_sequence: i64,
    #[serde(rename = "observedAt", skip_serializing_if = "Option::is_none")]
    observed_at: Option<String>,
    #[serde(rename = "type")]
    r#type: String,
    #[serde(rename = "payload")]
    payload: Value,
}
