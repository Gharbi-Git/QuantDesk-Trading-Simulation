using System.Text.Json;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

// Restricted first terminal path: an authenticated trusted worker has proved
// that no native resource was allocated. Never use it for a released gate,
// ambiguous Docker response, stale lease, or post-crash inventory observation.
internal static class ResearchNeverAllocatedSettlement
{
    internal static string? TrySettle(QuantDeskDbContext db, ResearchExecution e,
        ResearchExecutionAttempt a, WorkerNativeEvidence evidence, string payloadHash, DateTime now)
    {
        if (a.Quarantined || a.ReleasedAtUtc is not null || now >= a.LeaseExpiresAtUtc ||
            e.State is not ("PREPARING" or "STOPPING") || evidence.CleanupObservation is not { Method: "NEVER_ALLOCATED" } observation ||
            evidence.RequiresReconciliation || evidence.NeverAllocated != true || evidence.GateReleased ||
            evidence.SandboxRemoved || evidence.SourceDisposed || evidence.ProcessExitCode is not null || evidence.OomKilled is not null ||
            evidence.ObservedBytes != 0 || evidence.CapturedBytes != 0 || evidence.Stdout.Length != 0 || evidence.Stderr.Length != 0 ||
            evidence.CaptureStatus != "NotApplicable" || evidence.CaptureIssue is not null || evidence.CpuUsageUsec is not null || evidence.MemoryLastBytes is not null ||
            evidence.RuntimeImageId is not null || evidence.StopReason is not null || evidence.ControlSignal == "CoordinationAuthorityLost" ||
            evidence.Outcome is not ("StoppedBeforePreparation" or "EnvironmentNotReady" or "PreparationUnavailable" or "InvalidAssignment" or "InfrastructureFailure" or "PreparationFailed")) return null;

        // Exact worker observation time. Fail closed on clock skew; never
        // substitute a coordinator timestamp for the native observation.
        var observed = QecObservationTime.Parse(observation.Timestamp);
        if (observed.CompareTo(QecObservationTime.Parse(ExecutionWire.Utc(a.ClaimedAtUtc))) < 0 ||
            observed.CompareTo(QecObservationTime.Parse(ExecutionWire.Utc(now))) > 0) return null;
        if (evidence.StopDirective is { } directive && (e.StopReason is null ||
            directive.GetProperty("reason").GetString() != e.StopReason ||
            directive.GetProperty("stateRevision").GetInt64() != e.StateRevision ||
            QecObservationTime.Parse(directive.GetProperty("requestedAt").GetString()!).CompareTo(
                QecObservationTime.Parse(ExecutionWire.Utc(e.StopRequestedAtUtc!.Value))) != 0)) return null;
        // Stop may win after the worker observed no allocation. The authoritative
        // stop is the already durable coordinator state, not a worker assertion.
        var facts = new QecResolvedFacts(evidence.Record.Key, ExecutionWire.Utc(now),
            new("NEVER_CREATED", observation.Timestamp, "cleanup-" + payloadHash), new(false),
            FirstStopReason: e.StopReason,
            StopEvidenceRef: e.StopReason is null ? null : $"stop-{e.Id:D}-{e.StateRevision}");
        IReadOnlyList<JsonElement> reports;
        try { reports = QecTerminalMapper.Build(evidence, facts); }
        catch (JsonException) { return null; }
        // The proposal is built before mutating any entity. No partial finalization.
        var proposal = reports[^1].GetProperty("payload");
        var state = proposal.GetProperty("proposedState").GetString()!;
        var resultId = Guid.NewGuid();
        using var doc = JsonDocument.Parse(e.SpecificationJson);
        var spec = doc.RootElement;
        var source = spec.GetProperty("source").EnumerateObject().Where(p => p.Name is not ("archiveRef" or "archiveSizeBytes"))
            .ToDictionary(p => p.Name, p => p.Value.Clone());
        var result = new Dictionary<string,object>
        {
            ["contractVersion"] = "1.0", ["executionId"] = e.Id, ["resultId"] = resultId,
            ["state"] = state, ["submittedAt"] = ExecutionWire.Utc(e.SubmittedAtUtc), ["completedAt"] = ExecutionWire.Utc(now),
            ["process"] = proposal.GetProperty("process"), ["output"] = proposal.GetProperty("output"),
            ["diagnostics"] = proposal.GetProperty("diagnostics"),
            ["structuredResults"] = new { status = "DISABLED", metrics = Array.Empty<object>(), tables = Array.Empty<object>(), charts = Array.Empty<object>() },
            ["artifacts"] = proposal.GetProperty("artifacts"), ["resourceUsage"] = proposal.GetProperty("resourceUsage"),
            ["reproducibility"] = new { mode = "SCRIPT", source, environment = spec.GetProperty("environment"), resources = spec.GetProperty("resources"), parameters = new Dictionary<string,object>(), datasets = Array.Empty<object>() }
        };
        if (proposal.TryGetProperty("error", out var error)) result["error"] = error;
        if (e.StopReason is { } reason) result["stopReason"] = reason;
        var resultJson = JsonSerializer.Serialize(result, ExecutionWire.Json);
        var batch = JsonSerializer.Serialize(reports, ExecutionWire.Json);
        e.BeginVerifiedFinalization(now);
        ResearchCoordinatorTransaction.StateEvent(db,e);
        e.SettleVerifiedNeverAllocated(now,state,resultId,resultJson);
        var terminalSequence = e.LatestEventSequence - 2;
        object statePayload = e.StopReason is null ? new { state = e.State, stateRevision = e.StateRevision } :
            new { state = e.State, stateRevision = e.StateRevision, stopReason = e.StopReason };
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e,terminalSequence,now,"STATE_CHANGED",JsonSerializer.Serialize(statePayload,ExecutionWire.Json)));
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e,terminalSequence+1,now,"RESULT_AVAILABLE",JsonSerializer.Serialize(new { resultId },ExecutionWire.Json)));
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e,terminalSequence+2,now,"EXECUTION_COMPLETED",JsonSerializer.Serialize(new { state, stateRevision = e.StateRevision, resultId, completedAt = ExecutionWire.Utc(now) },ExecutionWire.Json)));
        a.ReleaseNeverAllocated(now);
        return batch;
    }
}
