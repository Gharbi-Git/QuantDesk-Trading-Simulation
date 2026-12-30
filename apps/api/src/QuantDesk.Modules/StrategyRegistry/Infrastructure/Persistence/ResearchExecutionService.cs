using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchExecutionService(QuantDeskDbContext db, ISourceArchiveReader archives,
    TimeProvider clock, IReadOnlyList<ApprovedExecutionEnvironment> environments,
    ResearchAssignmentAcceptanceOptions? assignment = null, IMarketExecutionDatasetResolver? marketDatasets = null) : IResearchExecutionService
{
    internal const string PolicyVersion = "mvp-002";
    internal const string NativeWorkspacePolicy = "mvp-003";
    internal const string MarketDatasetPolicy = "mvp-004";

    // Single database-wide admission lock; all writes in this baseline share it.
    // Do not enable a second claiming writer without the same transactional invariant.
    private DateTime Now() => ResearchCoordinatorTransaction.Now(clock);
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private Task LockAsync(CancellationToken ct) => ResearchCoordinatorTransaction.LockAsync(db, ct);
    private static ExecutionReply Missing() => ExecutionWire.Error(404, "RESOURCE_NOT_FOUND", "Execution or project not found.");
    private static ExecutionReply Ok(object body) => new(200, body);
    private IQueryable<ResearchExecution> Owned(Guid owner) => db.ResearchExecutions.Where(e => e.OwnerUserId == owner &&
        db.ResearchProjects.Any(p => p.Id == e.ProjectId && p.OwnerUserId == owner && p.DeletedAtUtc == null));
    private static object Receipt(ResearchExecution e) => new { contractVersion = "1.0", executionId = e.Id,
        state = "QUEUED", submittedAt = ExecutionWire.Utc(e.SubmittedAtUtc) };
private async Task<object> StatusAsync(
    ResearchExecution e,
    CancellationToken ct)
{
    var result = new Dictionary<string, object>
    {
        ["contractVersion"] = "1.0",
        ["executionId"] = e.Id,
        ["state"] = e.State,
        ["stateRevision"] = e.StateRevision,
        ["submittedAt"] = ExecutionWire.Utc(e.SubmittedAtUtc),
        ["stateChangedAt"] = ExecutionWire.Utc(e.StateChangedAtUtc),
        ["latestEventSequence"] = e.LatestEventSequence
    };

    if (e.CompletedAtUtc is { } completed)
    {
        result["completedAt"] = ExecutionWire.Utc(completed);
        result["resultId"] = e.ResultId!.Value;
    }

    if (e.StopReason is { } reason &&
        e.StopRequestedAtUtc is { } requested)
    {
        result["stopReason"] = reason;
        result["stopRequestedAt"] = ExecutionWire.Utc(requested);
    }

    if (e.ResultJson is { } resultJson)
    {
        using var document = JsonDocument.Parse(resultJson);

        var terminal = document.RootElement;

        if (terminal.TryGetProperty("process", out var process) &&
            process.TryGetProperty("startedAt", out var startedAt))
        {
            result["startedAt"] = startedAt.GetString()!;
        }

        if (terminal.TryGetProperty("error", out var error))
        {
            result["error"] = error.Clone();
        }
    }
    else if (e.State is "RUNNING" or "STOPPING"
             or "FINALIZING" or "RECONCILING")
    {
        var payload = await (
            from delivery in db.ResearchWorkerDeliveries.AsNoTracking()
            join attempt in db.ResearchExecutionAttempts.AsNoTracking()
                on delivery.AttemptId equals attempt.Id
            where attempt.ExecutionId == e.Id
                && delivery.WorkerId == attempt.WorkerId
                && delivery.Operation == "progress"
                && delivery.Acknowledged
            select delivery.Payload
        ).SingleOrDefaultAsync(ct);

        if (payload is not null)
        {
            using var document = JsonDocument.Parse(payload);

            var observation = WorkerProcessObservation.Parse(
                document.RootElement.GetProperty("observation"),
                "PINNED_SCRIPT_ARGV");

            result["startedAt"] = observation.Timestamp;
        }
    }

    if ((e.State is "RUNNING" or "SUCCEEDED") &&
        !result.ContainsKey("startedAt"))
    {
        throw new InvalidOperationException(
            "Execution has no verified process-start evidence.");
    }

    if (e.State == "FAILED" && !result.ContainsKey("error"))
    {
        throw new InvalidOperationException(
            "Failed execution has no authoritative error.");
    }

    return result;
}
    private static object Limits(bool datasets = false) => new
    {
        cpuMillicores = 4000,
        memoryBytes = 4294967296L,
        wallTimeMs = 60000,
        maxProcesses = 32,
        writableBytes = 268435456,
        maxWritableFiles = 1024,
        maxOutputBytes = 1048576,
        maxDatasetBytes = datasets ? MarketExecutionDatasetRules.MaxBytes : 0,
        maxDatasetCount = datasets ? MarketExecutionDatasetRules.MaxCount : 0,
        maxArtifactBytes = 0,
        maxArtifactFileBytes = 0,
        maxArtifactCount = 0
    };
    internal static object Reproducibility(JsonElement spec, object source)
    {
        var result = new Dictionary<string, object> {
            ["mode"] = "SCRIPT", ["source"] = source,
            ["environment"] = spec.GetProperty("environment"), ["resources"] = spec.GetProperty("resources"),
            ["parameters"] = new Dictionary<string, object>(), ["datasets"] = (spec.TryGetProperty("datasets", out var datasets) ? datasets.EnumerateArray().ToArray() : Array.Empty<JsonElement>())
                .Select(x=>x.EnumerateObject().Where(p=>p.Name is not ("contentRef" or "sizeBytes")).ToDictionary(p=>p.Name,p=>p.Value.Clone())).ToArray()
        };
        if (spec.GetProperty("resources").GetProperty("policyVersion").GetString() is NativeWorkspacePolicy or MarketDatasetPolicy)
            result["workingDirectory"] = spec.GetProperty("workingDirectory").GetString() ?? "";
        return result;
    }

    private static string Result(ResearchExecution e, Guid resultId, string state, DateTime completed)
    {
        using var doc = JsonDocument.Parse(e.SpecificationJson);
        var spec = doc.RootElement;
        var source = spec.GetProperty("source").EnumerateObject().Where(p => p.Name is not ("archiveRef" or "archiveSizeBytes"))
            .ToDictionary(p => p.Name, p => p.Value.Clone());
        var stream = new { capturedBytes = 0 };
        return JsonSerializer.Serialize(new { contractVersion = "1.0", executionId = e.Id, resultId, state,
            submittedAt = ExecutionWire.Utc(e.SubmittedAtUtc), completedAt = ExecutionWire.Utc(completed),
            process = new { launched = false }, output = new { status = "NOT_APPLICABLE", stdout = stream, stderr = stream },
            diagnostics = Array.Empty<object>(), structuredResults = new { status = "DISABLED", metrics = Array.Empty<object>(), tables = Array.Empty<object>(), charts = Array.Empty<object>() },
            artifacts = new { status = "DISABLED", entries = Array.Empty<object>() }, resourceUsage = new Dictionary<string, object>(),
            reproducibility = Reproducibility(spec, source),
            stopReason = state == "TIMED_OUT" ? "DEADLINE_EXCEEDED" : "USER_CANCELLED" }, ExecutionWire.Json);
    }
    private bool Settle(ResearchExecution e, DateTime now, bool cancel)
    {
        if (!e.SettleUnclaimed(now, cancel, (id, state, when) => Result(e, id, state, when))) return false;
        ResearchCoordinatorTransaction.UnclaimedTerminalEvents(db, e);
        return true;
    }

    public async Task<ExecutionReply> WorkspaceCandidateAsync(Guid owner, Guid id, CancellationToken ct)
    {
        var execution = await Owned(owner).AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct);
        if (execution is null) return Missing();
        try
        {
            var candidate = await ResearchNativeWorkspacePublication.ConflictCandidateAsync(db, execution, Now(), ct);
            return candidate is null
                ? ExecutionWire.Error(404, "CONTENT_UNAVAILABLE", "No unexpired conflicting workspace candidate.")
                : Ok(candidate);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or FormatException or JsonException)
        { return ExecutionWire.Error(422, "SOURCE_INVALID", "The captured candidate cannot be exported."); }
    }

    public async Task<ExecutionReply> SubmitAsync(Guid owner, ExecutionIntent intent, string idempotencyKey, CancellationToken ct)
    {
        if (owner == Guid.Empty || intent.ProjectId == Guid.Empty || intent.RevisionId == Guid.Empty ||
            !ExecutionWire.Identifier(intent.EntryPointFileId) || !ExecutionWire.Identifier(idempotencyKey))
            return ExecutionWire.Error(400, "INVALID_REQUEST", "Invalid execution intent or idempotency key.");
        // Empty parameters/datasets are the only supported form. Stable ordered tuple
        // preserves omitted vs explicit profile selections; no general JSON canonicalization claimed.
        var fingerprintFields = new List<object?> { "1.0", intent.ProjectId, intent.RevisionId,
            intent.EntryPointFileId, "SCRIPT", intent.EnvironmentProfileId, intent.ResourceProfileId };
        // Preserve the exact legacy fingerprint when the directory is omitted.
        if (intent.WorkingDirectory is not null) fingerprintFields.Add(intent.WorkingDirectory);
        var selections=intent.MarketDatasets?.OrderBy(x=>x?.Alias,StringComparer.Ordinal).ToArray() ?? [];
        if(selections.Length>0)
        {
            if(selections.Length>MarketExecutionDatasetRules.MaxCount||selections.Any(x=>!MarketExecutionDatasetRules.Valid(x))||
                selections.Select(x=>x.Alias).Distinct(StringComparer.Ordinal).Count()!=selections.Length)
                return ExecutionWire.Error(400,"INVALID_REQUEST","Invalid market dataset selection.");
            fingerprintFields.Add(selections);
        }
        var fingerprint = Hash(JsonSerializer.Serialize(fingerprintFields, ExecutionWire.Json));
        var keyHash = Hash(idempotencyKey);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(ct);
        // Row lock also serializes against M03 head updates/deletion.
        var project = await db.ResearchProjects.FromSqlInterpolated($"SELECT * FROM research_projects WHERE id = {intent.ProjectId} AND owner_user_id = {owner} AND deleted_at_utc IS NULL FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(ct);
        if (project is null) return Missing();
        var previous = await db.ResearchExecutions.AsNoTracking().SingleOrDefaultAsync(e => e.OwnerUserId == owner && e.IdempotencyKeyHash == keyHash, ct);
        if (previous is not null)
            return previous.ProjectId == intent.ProjectId && previous.IntentHash == fingerprint ? Ok(Receipt(previous)) :
                ExecutionWire.Error(409, "IDEMPOTENCY_CONFLICT", "The key belongs to a different execution intent.");
        // Return an existing receipt before checking present dispatch authority:
        // a scope change cannot invalidate or duplicate an admitted intent.
        // Preserve admission-only contract tests when assignment is disabled.
        if (assignment is { Enabled: true } && !assignment.AllowsProject(intent.ProjectId))
            return ExecutionWire.Error(503, "CAPACITY_UNAVAILABLE", "This project is outside the configured execution scope.");
        if (project.CurrentRevisionId != intent.RevisionId) return ExecutionWire.Error(409, "REVISION_CONFLICT", "Save the current workspace before submitting.");
        if (intent.ResourceProfileId is not (null or "standard")) return ExecutionWire.Error(422, "RESOURCE_PROFILE_UNAVAILABLE", "Only standard is available.");
        var env = environments.SingleOrDefault(x => x.ProfileId == (intent.EnvironmentProfileId ?? "python-default"));
        if (env is null) return ExecutionWire.Error(422, "ENVIRONMENT_UNAVAILABLE", "No approved environment matches the request.");
        if (assignment is { Enabled: true } && env.Digest != assignment.EnvironmentDigest)
            return ExecutionWire.Error(422, "ENVIRONMENT_UNAVAILABLE", "The configured worker cannot execute the selected environment.");
        var now = Now();
        var expired = await db.ResearchExecutions.Where(e => e.State == "QUEUED" && e.QueueDeadlineUtc <= now).ToListAsync(ct);
        foreach (var e in expired) Settle(e, now, false);
        await db.SaveChangesAsync(ct);
        if (await db.ResearchExecutions.CountAsync(e => e.State == "QUEUED", ct) >= 32)
            return ExecutionWire.Error(503, "CAPACITY_UNAVAILABLE", "Global execution queue is full.", true);
        if (await db.ResearchExecutions.CountAsync(e => e.OwnerUserId == owner && e.State == "QUEUED", ct) >= 2 ||
            await db.ResearchExecutions.CountAsync(e => e.OwnerUserId == owner && e.SubmittedAtUtc > now.AddMinutes(-1), ct) >= 10)
            return ExecutionWire.Error(429, "QUOTA_EXCEEDED", "Execution queue or submission quota reached.", true);
        var revision = await db.WorkspaceRevisions.AsNoTracking().SingleOrDefaultAsync(r => r.Id == intent.RevisionId && r.ProjectId == intent.ProjectId, ct);
        if (revision is null) return ExecutionWire.Error(409, "REVISION_CONFLICT", "Revision unavailable.");
        var archive = await db.SourceArchives.AsNoTracking().SingleOrDefaultAsync(a => a.Id == revision.SourceArchiveId && a.ProjectId == project.Id, ct);
        if (archive is null || !archive.VerifyIntegrity()) return ExecutionWire.Error(422, "SOURCE_INVALID", "Saved source integrity verification failed.");
        var native = assignment is { EnableNativeWorkspace: true };
        var cwd = intent.WorkingDirectory ?? "";
        if (cwd.Length != 0 && !native)
            return ExecutionWire.Error(422, "CAPABILITY_UNAVAILABLE", "Custom working directories require the native workspace policy.");
        string path;
        try
        {
            var workspace = archives.Read(archive);
            path = workspace.ResolvePythonEntryPoint(intent.EntryPointFileId);
            if (cwd.Length != 0 && (Encoding.UTF8.GetByteCount(cwd) > 512 ||
                !workspace.Nodes.Any(n => n.IsFolder && workspace.GetPath(n.Id) == cwd)))
                return ExecutionWire.Error(422, "ENTRY_POINT_INVALID", "Working directory must be an existing project folder in the admitted revision.");
        }
        catch (KeyNotFoundException) { return ExecutionWire.Error(422, "ENTRY_POINT_INVALID", "Selected Python file not found."); }
        catch (InvalidOperationException) { return ExecutionWire.Error(422, "ENTRY_POINT_INVALID", "Selected entry point is not a Python file."); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return ExecutionWire.Error(422, "SOURCE_INVALID", "Saved source cannot be validated."); }
        var resolved=new List<MarketResolvedDataset>();
        if(selections.Length>0)
        {
            if(assignment is not {EnableMarketDatasets:true,EnableNativeWorkspace:true}||marketDatasets is null||!assignment.AllowsProject(project.Id))
                return ExecutionWire.Error(422,"CAPABILITY_UNAVAILABLE","Native market dataset execution is disabled.");
            foreach(var selected in selections)
            {
                var binding=await marketDatasets.ResolveAsync(owner,project.Id,selected,ct);
                if(binding is null)return ExecutionWire.Error(422,"DATASET_UNAVAILABLE","An exact attached dataset version is not authorized.");
                resolved.Add(binding);
            }
            if(!MarketExecutionDatasetRules.Valid(resolved))return ExecutionWire.Error(422,"DATASET_LIMIT","The native dataset transfer limit is 2 MiB total.");
        }
        var withDatasets=resolved.Count>0;
        var specification = JsonSerializer.Serialize(new { mode = "SCRIPT", source = new { projectId = project.Id,
            revisionId = revision.Id, snapshotId = revision.Id, archiveRef = archive.Id, entryPointFileId = intent.EntryPointFileId,
            archiveDigest = archive.Digest, archiveSizeBytes = archive.CompressedSizeBytes, entryPointPath = path },
            environment = env, resources = new { profileId = "standard", policyVersion = withDatasets ? MarketDatasetPolicy : native ? NativeWorkspacePolicy : PolicyVersion, limits = Limits(withDatasets) },
            workingDirectory = cwd, parameters = new Dictionary<string, object>(), datasets = resolved.ToArray(), requiredCapabilities = new[] { "python-entrypoint", "process-output", "cancellation" } }, ExecutionWire.Json);
        var execution = ResearchExecution.Admit(owner, project.Id, revision.Id, revision.RevisionNumber, archive.Id,
            intent.EntryPointFileId, path, keyHash, fingerprint, specification, now);
        db.ResearchExecutions.Add(execution);
        ResearchCoordinatorTransaction.StateEvent(db, execution);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(202, Receipt(execution));
    }

    public async Task ExpireAsync(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct); await LockAsync(ct);
        var now = Now();
        var expired = await db.ResearchExecutions.Where(e => e.State == "QUEUED" && e.QueueDeadlineUtc <= now).ToListAsync(ct);
        foreach (var e in expired) Settle(e, now, false);
        var active = await db.ResearchExecutionAttempts.Where(a => !a.Quarantined && a.ReleasedAtUtc == null).ToListAsync(ct);
        foreach (var a in active)
        {
            var e = await db.ResearchExecutions.SingleAsync(x => x.Id == a.ExecutionId, ct);
            var worker = await db.ResearchExecutionWorkers.SingleAsync(x => x.Id == a.WorkerId, ct);
            ResearchCoordinatorTransaction.Advance(db, e, a, now, worker.Enabled);
        }
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task<ExecutionReply> CancelAsync(Guid owner, Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct); await LockAsync(ct);
        var e = await Owned(owner).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return Missing();
        if (!e.IsTerminal)
        {
            var now = Now();
            if (e.State == "QUEUED") Settle(e, now, true);
            else
            {
                var attempt = await db.ResearchExecutionAttempts.SingleAsync(a => a.ExecutionId == e.Id, ct);
                var worker = await db.ResearchExecutionWorkers.SingleAsync(w => w.Id == attempt.WorkerId, ct);
                ResearchCoordinatorTransaction.Advance(db, e, attempt, now, worker.Enabled);
                if (e.RequestClaimedStop("USER_CANCELLED", now))
                {
                    attempt.BeginStopping(now);
                    ResearchCoordinatorTransaction.StateEvent(db, e);
                }
            }
            await db.SaveChangesAsync(ct);
        }
        var status = await StatusAsync(e, ct);

await tx.CommitAsync(ct);

return Ok(status);
    }
    public async Task<ExecutionReply> GetAsync(Guid owner, Guid id, CancellationToken ct)
    {
        var e = await Owned(owner).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return e is null
    ? Missing()
    : Ok(await StatusAsync(e, ct));
    }
    public async Task<ExecutionReply> ResultAsync(Guid owner, Guid id, CancellationToken ct)
    {
        var e = await Owned(owner).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return Missing();
        if (e.ResultJson is null) return ExecutionWire.Error(409, "RESULT_NOT_READY", "Result not available yet.", true);
        using var doc = JsonDocument.Parse(e.ResultJson); return Ok(doc.RootElement.Clone());
    }
    public async Task<ExecutionReply> ActiveAsync(
        Guid owner,
        Guid project,
        CancellationToken ct)
    {
        const int maxActiveExecutions = 200;

        await using var tx = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, ct);

        if (!await db.ResearchProjects.AnyAsync(
                p => p.Id == project
                    && p.OwnerUserId == owner
                    && p.DeletedAtUtc == null,
                ct))
        {
            return Missing();
        }

        var entries = await Owned(owner)
            .AsNoTracking()
            .Where(e => e.ProjectId == project && e.CompletedAtUtc == null)
            .OrderByDescending(e => e.SubmittedAtUtc)
            .ThenBy(e => e.Id)
            .Take(maxActiveExecutions + 1)
            .ToListAsync(ct);

        if (entries.Count > maxActiveExecutions)
        {
            return ExecutionWire.Error(
                503,
                "CAPACITY_UNAVAILABLE",
                "The complete active execution set exceeds the discovery limit.",
                true);
        }

        var active = new List<object>(entries.Count);

        foreach (var execution in entries)
        {
            active.Add(new
            {
                status = await StatusAsync(execution, ct),
                revisionId = execution.RevisionId,
                entryPointFileId = execution.EntryPointFileId,
                entryPointPath = execution.EntryPointPath
            });
        }

        await tx.CommitAsync(ct);

        return Ok(active.ToArray());
    }

    public async Task<ExecutionReply> HistoryAsync(Guid owner, Guid project, int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 200) return ExecutionWire.Error(400, "INVALID_REQUEST", "Limit must be 1 to 200.");
        if (!await db.ResearchProjects.AnyAsync(p => p.Id == project && p.OwnerUserId == owner && p.DeletedAtUtc == null, ct)) return Missing();
        var entries = await Owned(owner).AsNoTracking().Where(e => e.ProjectId == project).OrderByDescending(e => e.SubmittedAtUtc).ThenBy(e => e.Id).Take(limit).ToListAsync(ct);
        var history = new List<object>(entries.Count);

foreach (var e in entries)
{
    history.Add(new
    {
        status = await StatusAsync(e, ct),
        revisionId = e.RevisionId,
        entryPointFileId = e.EntryPointFileId,
        entryPointPath = e.EntryPointPath
    });
}

return Ok(history.ToArray());
    }
    public async Task<ExecutionReply> EventsAsync(Guid owner, Guid id, long after, int limit, CancellationToken ct)
    {
        var e = await Owned(owner).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return Missing();
        if (after < 0 || after > e.LatestEventSequence || limit is < 1 or > 200) return ExecutionWire.Error(400, "EVENT_CURSOR_INVALID", "Invalid event cursor or limit.");
        var rows = await db.ResearchExecutionEvents.AsNoTracking().Where(x => x.ExecutionId == id && x.Sequence > after && x.Sequence <= e.LatestEventSequence)
            .OrderBy(x => x.Sequence).Take(limit).ToListAsync(ct);
        var events = rows.Select(row =>
        {
            using var payload = JsonDocument.Parse(row.PayloadJson);
            return Event(e, row.Sequence, row.OccurredAtUtc, row.Type, payload.RootElement.Clone());
        }).ToArray();
        var next = after + events.Length;
        if (events.Length != Math.Min(limit, e.LatestEventSequence - after) || rows.Where((row, i) => row.Sequence != after + i + 1).Any())
            return ExecutionWire.Error(503, "INFRASTRUCTURE_FAILURE", "Execution event history is incomplete.", true);
        return Ok(new { contractVersion = "1.0", executionId = id, events, earliestAvailableSequence = 1, latestSequence = e.LatestEventSequence, nextAfterSequence = next, hasMore = next < e.LatestEventSequence });
    }
    private static object Event(ResearchExecution e, long seq, DateTime occurred, string type, object payload) => new
    { contractVersion = "1.0", executionId = e.Id, eventSequence = seq, occurredAt = ExecutionWire.Utc(occurred), type, payload };
}
