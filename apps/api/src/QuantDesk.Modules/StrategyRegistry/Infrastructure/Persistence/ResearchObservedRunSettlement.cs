using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

// Local observed-run acceptance only. All calls are inside the delivery authority
// transaction. Missing or contradictory proof cannot release capacity. The
// worker is trusted; this is not remote attestation or a user-supplied timestamp.
internal static class ResearchObservedRunSettlement
{
    private static QecObservationTime Time(string value) => QecObservationTime.Parse(value);
    private static QecObservationTime Time(DateTime value) => Time(ExecutionWire.Utc(value));

    private static async Task<ResearchWorkerClaimReceipt?> BoundClaimAsync(QuantDeskDbContext db, ResearchExecution e,
        ResearchExecutionAttempt a, ResearchAssignmentAcceptanceOptions? options, CancellationToken ct)
    {
        if (options is not { Valid: true, EnableObservedRuns: true } || options.WorkerId != a.WorkerId ||
            !options.AllowsProject(e.ProjectId) || a.ExecutionId != e.Id || a.OwnerUserId != e.OwnerUserId) return null;
        var connection = db.Database.GetConnectionString();
        if (string.IsNullOrEmpty(connection)) return null;
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        if (parsed.Database != "quantdesk_m03_test" || parsed.Host is not ("127.0.0.1" or "localhost") ||
            await db.Database.SqlQueryRaw<string>("SELECT current_database() AS \"Value\"").SingleAsync(ct) != "quantdesk_m03_test") return null;
        using var spec = JsonDocument.Parse(e.SpecificationJson);
        if (spec.RootElement.GetProperty("environment").GetProperty("digest").GetString() != options.EnvironmentDigest) return null;
        var claim = await db.ResearchWorkerClaimReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.AttemptId == a.Id && x.WorkerId == a.WorkerId,ct);
        return claim is not null && ResearchAssignmentAcceptance.MatchesReceipt(options,claim) ? claim : null;
    }

    internal static async Task<bool> AcceptStartAsync(QuantDeskDbContext db, ResearchExecution e, ResearchExecutionAttempt a,
        WorkerDeliveryRequest r, ResearchAssignmentAcceptanceOptions? options, DateTime now, CancellationToken ct)
    {
        var claim = await BoundClaimAsync(db,e,a,options,ct);
        if (claim is null || r.RequestId != claim.RequestId + "-running" || e.State is not ("PREPARING" or "STOPPING")) return false;
        var observed = WorkerProcessObservation.Parse(r.Payload.GetProperty("observation"),"PINNED_SCRIPT_ARGV");
        var at = Time(observed.Timestamp);
        if (at.CompareTo(Time(a.ClaimedAtUtc)) < 0 || at.CompareTo(Time(now)) > 0 ||
            at.CompareTo(Time(a.PreparationDeadlineUtc)) >= 0 ||
            (e.StopRequestedAtUtc is { } stop && at.CompareTo(Time(stop)) > 0)) return false;
        var grants = await db.ResearchWorkerRenewalReceipts.AsNoTracking().Where(x => x.AttemptId == a.Id && x.WorkerId == a.WorkerId && x.Directive == "RUN_ALLOWED" && x.FenceGeneration == a.FenceGeneration)
            .Select(x => x.LeaseExpiresAtUtc).ToListAsync(ct);
        if (!grants.Any(expiry => at.CompareTo(Time(expiry)) < 0)) return false;
        if (await db.ResearchWorkerDeliveries.AnyAsync(x => x.AttemptId == a.Id && x.Operation == "progress",ct)) return false;
        if (e.State == "PREPARING") { e.MarkObservedRunning(now); ResearchCoordinatorTransaction.StateEvent(db,e); }
        // STOPPING stays STOPPING: an already accepted stop cannot be undone.
        return true;
    }

    internal static async Task<string?> TrySettleAsync(QuantDeskDbContext db, ResearchExecution e, ResearchExecutionAttempt a,
        WorkerNativeEvidence evidence, string payloadHash, ResearchAssignmentAcceptanceOptions? options, DateTime now, CancellationToken ct)
    {
        if (a.Quarantined || a.ReleasedAtUtc is not null || now >= a.LeaseExpiresAtUtc || e.State is not ("RUNNING" or "STOPPING") ||
            evidence.RequiresReconciliation || !evidence.GateReleased || evidence.NeverAllocated == true || !evidence.SandboxRemoved || !evidence.SourceDisposed ||
            evidence.ControlSignal == "CoordinationAuthorityLost" || evidence.OomKilled is null || evidence.ProcessExitCode is null ||
            evidence.CleanupObservation is not { Method: "OWNED_RESOURCES_REMOVED" } cleanup ||
            evidence.ProcessStartObservation is not { } started || evidence.ProcessExitObservation is not { } exited ||
            evidence.RuntimeImageId != options?.RuntimeImageId || !ExecutionWire.Digest(evidence.RuntimeImageId)) return null;
        var claim = await BoundClaimAsync(db,e,a,options,ct);
        if (claim is null) return null;
        var startRow = await db.ResearchWorkerDeliveries.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == a.WorkerId && x.RequestId == claim.RequestId + "-running" && x.AttemptId == a.Id && x.Operation == "progress" && x.Acknowledged,ct);
        if (startRow is null || startRow.FenceGeneration != a.FenceGeneration) return null;
        using var startDocument = JsonDocument.Parse(startRow.Payload);
        if (WorkerProcessObservation.Parse(startDocument.RootElement.GetProperty("observation"),"PINNED_SCRIPT_ARGV") != started) return null;
        if (Time(started.Timestamp).CompareTo(Time(a.ClaimedAtUtc)) < 0 || Time(started.Timestamp).CompareTo(Time(startRow.ReceivedAtUtc)) > 0 ||
            Time(started.Timestamp).CompareTo(Time(exited.Timestamp)) > 0 || Time(exited.Timestamp).CompareTo(Time(cleanup.Timestamp)) > 0 ||
            Time(cleanup.Timestamp).CompareTo(Time(now)) > 0) return null;
        // Native local stop and public cancellation are distinct authorities.
        // The already committed coordinator stop wins. Unexplained local cancellation
        // (e.g. worker shutdown) is not a researcher cancellation.
        // A renewal transport failure is not a researcher cancellation.
        // Only classify it after the existing ownership, process identity,
        // runtime image and native cleanup checks have passed.
        var renewalInfrastructureStop =
            e.StopReason is null &&
            evidence.StopDirective is null &&
            evidence.ControlSignal == "ExecutionRenewalUnavailable" &&
            evidence.Outcome == "StoppedByControl" &&
            evidence.StopReason is (null or "UserCancelled" or "InfrastructureFailure") &&
            evidence.ProcessExitCode is not (null or 0) &&
            evidence.OomKilled == false;

        var nativeStop = renewalInfrastructureStop
            ? "INFRASTRUCTURE_FAILURE"
            : evidence.StopReason switch
            {
                "DeadlineExceeded" => "DEADLINE_EXCEEDED",
                "ResourceLimit" => "RESOURCE_LIMIT",
                "InfrastructureFailure" => "INFRASTRUCTURE_FAILURE",
                "PolicyRevoked" => "POLICY_REVOKED",
                _ => null
            };

        if (evidence.StopReason is "UserCancelled" &&
            e.StopReason is null &&
            !renewalInfrastructureStop)
        {
            return null;
        }
        if (evidence.StopDirective is { } directive && (e.StopReason is null || directive.GetProperty("reason").GetString() != e.StopReason ||
            directive.GetProperty("stateRevision").GetInt64() != e.StateRevision ||
            Time(directive.GetProperty("requestedAt").GetString()!).CompareTo(Time(e.StopRequestedAtUtc!.Value)) != 0)) return null;
        // Control signals are transport observations, never public stop authority.
        // Accept coordinator-directed stops only with an existing durable stop;
        // lease expiry is not itself a user cancel or a wall-clock deadline.
        if (evidence.ControlSignal switch
            {
                null => false,
                "CoordinatorOrServiceStop" or "CoordinatorStopOrFinalize" => e.StopReason is null,
                "ExecutionRenewalUnavailable" =>
                    !renewalInfrastructureStop && e.StopReason != "DEADLINE_EXCEEDED" && nativeStop != "DEADLINE_EXCEEDED",
                "ExecutionAuthorityExpired" =>
                    e.StopReason != "DEADLINE_EXCEEDED" && nativeStop != "DEADLINE_EXCEEDED",
                _ => true
            }) return null;
        var stopReason = e.StopReason ?? nativeStop ?? (evidence.OomKilled == true || evidence.Outcome == "OutputLimit" ? "RESOURCE_LIMIT" : null);
        if (evidence.Outcome is not ("Succeeded" or "Failed" or "Cancelled" or "TimedOut" or "ResourceLimit" or "OutputLimit" or "PolicyRevoked" or "InfrastructureFailure" or "StoppedByControl") ||
            (evidence.Outcome == "Succeeded" && (evidence.ProcessExitCode != 0 || evidence.StopReason is not null || evidence.OomKilled != false || evidence.CaptureStatus != "Complete")) ||
            (evidence.Outcome == "Failed" && evidence.ProcessExitCode == 0) ||
            (evidence.Outcome is ("Cancelled" or "TimedOut" or "ResourceLimit" or "PolicyRevoked" or "StoppedByControl") && stopReason is null)) return null;
        var stopRevision = e.StateRevision + (e.StopReason is null && stopReason is not null ? 1 : 0);
        var facts = new QecResolvedFacts(evidence.Record.Key, ExecutionWire.Utc(now),
            new("REMOVED",cleanup.Timestamp,"cleanup-"+payloadHash),new(true,started.Timestamp,exited.Timestamp,evidence.ProcessExitCode),
            "start-"+startRow.PayloadSha256,"exit-"+payloadHash,stopReason,stopReason is null ? null : $"stop-{e.Id:D}-{stopRevision}");
        IReadOnlyList<JsonElement> reports;
        try { reports = QecTerminalMapper.Build(evidence,facts); }
        catch (JsonException) { return null; }
        var proposal = reports[^1].GetProperty("payload"); var state = proposal.GetProperty("proposedState").GetString()!;
        var resultId = Guid.NewGuid();
        using var doc = JsonDocument.Parse(e.SpecificationJson); var spec = doc.RootElement;
        var source = spec.GetProperty("source").EnumerateObject().Where(p => p.Name is not ("archiveRef" or "archiveSizeBytes")).ToDictionary(p => p.Name,p => p.Value.Clone());
        var result = new Dictionary<string,object>
        {
            ["contractVersion"] = "1.0", ["executionId"] = e.Id, ["resultId"] = resultId, ["state"] = state,
            ["submittedAt"] = ExecutionWire.Utc(e.SubmittedAtUtc), ["completedAt"] = ExecutionWire.Utc(now),
            ["process"] = proposal.GetProperty("process"), ["output"] = proposal.GetProperty("output"), ["diagnostics"] = proposal.GetProperty("diagnostics"),
            ["structuredResults"] = new { status = "DISABLED", metrics = Array.Empty<object>(), tables = Array.Empty<object>(), charts = Array.Empty<object>() },
            ["artifacts"] = proposal.GetProperty("artifacts"), ["resourceUsage"] = proposal.GetProperty("resourceUsage"),
            ["reproducibility"] = ResearchExecutionService.Reproducibility(spec, source)
        };
        if (spec.GetProperty("resources").GetProperty("policyVersion").GetString() is ResearchExecutionService.NativeWorkspacePolicy or ResearchExecutionService.MarketDatasetPolicy)
        {
            var cwd = spec.GetProperty("workingDirectory").GetString() ?? "";
            result["workspacePublication"] = state == "SUCCEEDED" && stopReason is null && evidence.Outcome == "Succeeded"
                ? await ResearchNativeWorkspacePublication.PublishAsync(db, e, evidence, cwd, now, ct)
                : new ResearchNativeWorkspacePublication.Receipt("NOT_APPLICABLE", cwd);
        }
        if (proposal.TryGetProperty("error",out var error)) result["error"] = error;
        if (stopReason is not null) result["stopReason"] = stopReason;
        var resultJson = JsonSerializer.Serialize(result,ExecutionWire.Json);
        var batch = JsonSerializer.Serialize(reports,ExecutionWire.Json);
        // Only now mutate authoritative state. All effects and the private result
        // acknowledgement commit together in ResearchWorkerDeliveryIntake.
        if (stopReason is not null && e.StopReason is null)
        {
            if (!e.RequestClaimedStop(stopReason,now)) throw new InvalidOperationException("Unable to latch native stop.");
            a.BeginStopping(now); ResearchCoordinatorTransaction.StateEvent(db,e);
        }
        e.BeginVerifiedFinalization(now); ResearchCoordinatorTransaction.StateEvent(db,e);
        foreach (var report in reports)
        {
            var type = report.GetProperty("type").GetString()!;
            if (type is not ("STDOUT" or "STDERR" or "OUTPUT_TRUNCATED")) continue;
            db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e,e.AppendVerifiedOutputEvent(),now,type,report.GetProperty("payload").GetRawText()));
        }
        e.SettleObservedRun(now,state,resultId,resultJson);
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e,e.LatestEventSequence-1,now,"RESULT_AVAILABLE",JsonSerializer.Serialize(new { resultId },ExecutionWire.Json)));
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e,e.LatestEventSequence,now,"EXECUTION_COMPLETED",JsonSerializer.Serialize(new { state, stateRevision = e.StateRevision, resultId, completedAt = ExecutionWire.Utc(now) },ExecutionWire.Json)));
        a.ReleaseObservedRun(now);
        return batch;
    }
}
