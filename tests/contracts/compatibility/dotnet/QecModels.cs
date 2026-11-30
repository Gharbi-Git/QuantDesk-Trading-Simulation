// Test-only QEC envelope projections. Nested payloads remain JSON values.
using System.Text.Json;
using System.Text.Json.Serialization;

internal static class QecModels
{
    internal static string RoundTrip(string kind, string payload, JsonSerializerOptions options) => kind switch
    {
        "artifact-availability" => Serialize<ArtifactAvailabilityMessage>(payload, options),
        "error" => Serialize<ErrorMessage>(payload, options),
        "event-page" => Serialize<EventPageMessage>(payload, options),
        "event" => Serialize<EventMessage>(payload, options),
        "receipt" => Serialize<ReceiptMessage>(payload, options),
        "result" => Serialize<ResultMessage>(payload, options),
        "status" => Serialize<StatusMessage>(payload, options),
        "submission" => Serialize<SubmissionMessage>(payload, options),
        "claim-request" => Serialize<ClaimRequestMessage>(payload, options),
        "claim-response" => Serialize<ClaimResponseMessage>(payload, options),
        "job" => Serialize<JobMessage>(payload, options),
        "lease-request" => Serialize<LeaseRequestMessage>(payload, options),
        "lease-response" => Serialize<LeaseResponseMessage>(payload, options),
        "recovery-evidence" => Serialize<RecoveryEvidenceMessage>(payload, options),
        "report-receipt" => Serialize<ReportReceiptMessage>(payload, options),
        "specification" => Serialize<SpecificationMessage>(payload, options),
        "stop-ack" => Serialize<StopAckMessage>(payload, options),
        "user-results" => Serialize<UserResultsMessage>(payload, options),
        "worker-error" => Serialize<WorkerErrorMessage>(payload, options),
        "worker-report" => Serialize<WorkerReportMessage>(payload, options),
        _ => throw new InvalidDataException($"Unknown QEC message: {kind}")
    };
    private static string Serialize<T>(string payload, JsonSerializerOptions options) where T : class
    {
        var value = JsonSerializer.Deserialize<T>(payload, options) ?? throw new InvalidDataException("Null envelope");
        return JsonSerializer.Serialize(value, options);
    }
}

internal sealed class ArtifactAvailabilityMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("artifactId")]
    public required string ArtifactId { get; init; }
    [JsonPropertyName("status")]
    public required string Status { get; init; }
    [JsonPropertyName("reason")]
    public string? Reason { get; init; }
}

internal sealed class ErrorMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("error")]
    public required JsonElement Error { get; init; }
}

internal sealed class EventPageMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("events")]
    public required JsonElement Events { get; init; }
    [JsonPropertyName("earliestAvailableSequence")]
    public required long EarliestAvailableSequence { get; init; }
    [JsonPropertyName("latestSequence")]
    public required long LatestSequence { get; init; }
    [JsonPropertyName("nextAfterSequence")]
    public required long NextAfterSequence { get; init; }
    [JsonPropertyName("hasMore")]
    public required bool HasMore { get; init; }
}

internal sealed class EventMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("eventSequence")]
    public required long EventSequence { get; init; }
    [JsonPropertyName("occurredAt")]
    public required string OccurredAt { get; init; }
    [JsonPropertyName("type")]
    public required string Type { get; init; }
    [JsonPropertyName("payload")]
    public required JsonElement Payload { get; init; }
}

internal sealed class ReceiptMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("state")]
    public required string State { get; init; }
    [JsonPropertyName("submittedAt")]
    public required string SubmittedAt { get; init; }
}

internal sealed class ResultMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("resultId")]
    public required string ResultId { get; init; }
    [JsonPropertyName("state")]
    public required string State { get; init; }
    [JsonPropertyName("submittedAt")]
    public required string SubmittedAt { get; init; }
    [JsonPropertyName("completedAt")]
    public required string CompletedAt { get; init; }
    [JsonPropertyName("process")]
    public required JsonElement Process { get; init; }
    [JsonPropertyName("output")]
    public required JsonElement Output { get; init; }
    [JsonPropertyName("diagnostics")]
    public required JsonElement Diagnostics { get; init; }
    [JsonPropertyName("structuredResults")]
    public required JsonElement StructuredResults { get; init; }
    [JsonPropertyName("artifacts")]
    public required JsonElement Artifacts { get; init; }
    [JsonPropertyName("resourceUsage")]
    public required JsonElement ResourceUsage { get; init; }
    [JsonPropertyName("reproducibility")]
    public required JsonElement Reproducibility { get; init; }
    [JsonPropertyName("stopReason")]
    public string? StopReason { get; init; }
    [JsonPropertyName("error")]
    public JsonElement? Error { get; init; }
}

internal sealed class StatusMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("state")]
    public required string State { get; init; }
    [JsonPropertyName("stateRevision")]
    public required long StateRevision { get; init; }
    [JsonPropertyName("submittedAt")]
    public required string SubmittedAt { get; init; }
    [JsonPropertyName("stateChangedAt")]
    public required string StateChangedAt { get; init; }
    [JsonPropertyName("latestEventSequence")]
    public required long LatestEventSequence { get; init; }
    [JsonPropertyName("startedAt")]
    public string? StartedAt { get; init; }
    [JsonPropertyName("completedAt")]
    public string? CompletedAt { get; init; }
    [JsonPropertyName("stopReason")]
    public string? StopReason { get; init; }
    [JsonPropertyName("stopRequestedAt")]
    public string? StopRequestedAt { get; init; }
    [JsonPropertyName("resultId")]
    public string? ResultId { get; init; }
    [JsonPropertyName("error")]
    public JsonElement? Error { get; init; }
}

internal sealed class SubmissionMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("projectId")]
    public required string ProjectId { get; init; }
    [JsonPropertyName("expectedRevision")]
    public required string ExpectedRevision { get; init; }
    [JsonPropertyName("entryPointFileId")]
    public required string EntryPointFileId { get; init; }
    [JsonPropertyName("mode")]
    public required string Mode { get; init; }
    [JsonPropertyName("environmentProfileId")]
    public string? EnvironmentProfileId { get; init; }
    [JsonPropertyName("resourceProfileId")]
    public string? ResourceProfileId { get; init; }
    [JsonPropertyName("parameters")]
    public JsonElement? Parameters { get; init; }
    [JsonPropertyName("datasets")]
    public JsonElement? Datasets { get; init; }
}

internal sealed class ClaimRequestMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("claimId")]
    public required string ClaimId { get; init; }
    [JsonPropertyName("workerId")]
    public required string WorkerId { get; init; }
    [JsonPropertyName("capabilities")]
    public required JsonElement Capabilities { get; init; }
}

internal sealed class ClaimResponseMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("claimId")]
    public required string ClaimId { get; init; }
    [JsonPropertyName("serverTime")]
    public required string ServerTime { get; init; }
    [JsonPropertyName("disposition")]
    public required string Disposition { get; init; }
    [JsonPropertyName("job")]
    public JsonElement? Job { get; init; }
}

internal sealed class JobMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("ownerId")]
    public required string OwnerId { get; init; }
    [JsonPropertyName("attemptId")]
    public required string AttemptId { get; init; }
    [JsonPropertyName("workerId")]
    public required string WorkerId { get; init; }
    [JsonPropertyName("fenceGeneration")]
    public required long FenceGeneration { get; init; }
    [JsonPropertyName("dispatchedAt")]
    public required string DispatchedAt { get; init; }
    [JsonPropertyName("leaseExpiresAt")]
    public required string LeaseExpiresAt { get; init; }
    [JsonPropertyName("preparationDeadlineAt")]
    public required string PreparationDeadlineAt { get; init; }
    [JsonPropertyName("executionDeadlineAt")]
    public required string ExecutionDeadlineAt { get; init; }
    [JsonPropertyName("specification")]
    public required JsonElement Specification { get; init; }
}

internal sealed class LeaseRequestMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("attemptId")]
    public required string AttemptId { get; init; }
    [JsonPropertyName("fenceGeneration")]
    public required long FenceGeneration { get; init; }
    [JsonPropertyName("renewalId")]
    public required string RenewalId { get; init; }
}

internal sealed class LeaseResponseMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("attemptId")]
    public required string AttemptId { get; init; }
    [JsonPropertyName("fenceGeneration")]
    public required long FenceGeneration { get; init; }
    [JsonPropertyName("renewalId")]
    public required string RenewalId { get; init; }
    [JsonPropertyName("serverTime")]
    public required string ServerTime { get; init; }
    [JsonPropertyName("leaseExpiresAt")]
    public required string LeaseExpiresAt { get; init; }
    [JsonPropertyName("authority")]
    public required string Authority { get; init; }
    [JsonPropertyName("stopDirective")]
    public JsonElement? StopDirective { get; init; }
    [JsonPropertyName("finalizationDeadlineAt")]
    public string? FinalizationDeadlineAt { get; init; }
}

internal sealed class RecoveryEvidenceMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("recoveryId")]
    public required string RecoveryId { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("originalAttemptId")]
    public required string OriginalAttemptId { get; init; }
    [JsonPropertyName("originalFenceGeneration")]
    public required long OriginalFenceGeneration { get; init; }
    [JsonPropertyName("cleanupEvidence")]
    public required JsonElement CleanupEvidence { get; init; }
}

internal sealed class ReportReceiptMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("attemptId")]
    public required string AttemptId { get; init; }
    [JsonPropertyName("fenceGeneration")]
    public required long FenceGeneration { get; init; }
    [JsonPropertyName("reportId")]
    public required string ReportId { get; init; }
    [JsonPropertyName("reportSequence")]
    public required long ReportSequence { get; init; }
    [JsonPropertyName("acceptedAt")]
    public required string AcceptedAt { get; init; }
    [JsonPropertyName("disposition")]
    public required string Disposition { get; init; }
    [JsonPropertyName("resultId")]
    public string? ResultId { get; init; }
}

internal sealed class SpecificationMessage
{
    [JsonPropertyName("mode")]
    public required string Mode { get; init; }
    [JsonPropertyName("source")]
    public required JsonElement Source { get; init; }
    [JsonPropertyName("environment")]
    public required JsonElement Environment { get; init; }
    [JsonPropertyName("resources")]
    public required JsonElement Resources { get; init; }
    [JsonPropertyName("parameters")]
    public required JsonElement Parameters { get; init; }
    [JsonPropertyName("datasets")]
    public required JsonElement Datasets { get; init; }
    [JsonPropertyName("requiredCapabilities")]
    public required JsonElement RequiredCapabilities { get; init; }
}

internal sealed class StopAckMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("attemptId")]
    public required string AttemptId { get; init; }
    [JsonPropertyName("fenceGeneration")]
    public required long FenceGeneration { get; init; }
    [JsonPropertyName("directiveStateRevision")]
    public required long DirectiveStateRevision { get; init; }
    [JsonPropertyName("acknowledgedAt")]
    public required string AcknowledgedAt { get; init; }
}

internal sealed class UserResultsMessage
{
    [JsonPropertyName("metrics")]
    public JsonElement? Metrics { get; init; }
    [JsonPropertyName("tables")]
    public JsonElement? Tables { get; init; }
    [JsonPropertyName("charts")]
    public JsonElement? Charts { get; init; }
}

internal sealed class WorkerErrorMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("error")]
    public required JsonElement Error { get; init; }
}

internal sealed class WorkerReportMessage
{
    [JsonPropertyName("contractVersion")]
    public required string ContractVersion { get; init; }
    [JsonPropertyName("executionId")]
    public required string ExecutionId { get; init; }
    [JsonPropertyName("attemptId")]
    public required string AttemptId { get; init; }
    [JsonPropertyName("fenceGeneration")]
    public required long FenceGeneration { get; init; }
    [JsonPropertyName("reportId")]
    public required string ReportId { get; init; }
    [JsonPropertyName("reportSequence")]
    public required long ReportSequence { get; init; }
    [JsonPropertyName("observedAt")]
    public string? ObservedAt { get; init; }
    [JsonPropertyName("type")]
    public required string Type { get; init; }
    [JsonPropertyName("payload")]
    public required JsonElement Payload { get; init; }
}
