using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

// Guarded local transport acceptance, not production dispatch. The original
// stop-only path remains the default. Observed run dispatch is separately
// scoped to a trusted worker and approved environment, with either one
// nominated project or explicit all-project Development authority.
public sealed class ResearchAssignmentAcceptance(QuantDeskDbContext db, ISourceArchiveReader archives,
    TimeProvider clock, ResearchAssignmentAcceptanceOptions options,
    IReadOnlyList<ApprovedExecutionEnvironment> environments, IMarketExecutionDatasetResolver? marketDatasets = null) : IResearchAssignmentAcceptance
{
    private static readonly string[] Capabilities = ["cancellation", "process-output", "python-entrypoint"];
    private static readonly string[] ObservedCapabilities = ["cancellation", "observed-process-v1", "process-output", "python-entrypoint"];
    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static readonly string AbsentClaimHash = Hash("qd-assignment-acceptance-v1:abandoned-before-claim");
    private static bool ClaimId(string id)
    {
        if (id.Length > 100) return false;
        var parts = id.Split('-');
        return parts.Length == 4 && parts[2] == "claim" && new[] { parts[0], parts[1], parts[3] }
            .All(p => p.Length > 0 && p.All(char.IsAsciiDigit));
    }
    private string ClaimHash(int slots) => ClaimHash(options, slots);
    private static string ClaimHash(ResearchAssignmentAcceptanceOptions config, int slots)
    {
        // Keep legacy receipt hashes byte-for-byte compatible. The explicit
        // all-project mode uses a distinct authority domain: a prior pilot
        // claim cannot become an all-project lease or recovery grant.
        if (config.EnableAllProjects)
            return Hash(JsonSerializer.Serialize(new { protocol = "qd-all-project-dispatch-v1",
                config.ProjectId, config.EnvironmentDigest, config.RuntimeImageId, slots, caps = ObservedCapabilities }, ExecutionWire.Json));
        return config.EnableObservedRuns
            ? Hash(JsonSerializer.Serialize(new { protocol = config.EnableEnvironmentCoordination ? "qd-environment-coordination-v1" : "qd-observed-run-acceptance-v1", config.ProjectId, config.EnvironmentDigest, config.RuntimeImageId, slots, caps = ObservedCapabilities }, ExecutionWire.Json))
            : Hash(JsonSerializer.Serialize(new { protocol = "qd-assignment-acceptance-v1", config.ProjectId, config.EnvironmentDigest, slots, caps = Capabilities }, ExecutionWire.Json));
    }
    private bool ScopedReceipt(ResearchWorkerClaimReceipt receipt) => MatchesReceipt(options,receipt);
    internal static bool MatchesReceipt(ResearchAssignmentAcceptanceOptions config, ResearchWorkerClaimReceipt receipt) =>
        config.Valid && config.WorkerId == receipt.WorkerId && ClaimId(receipt.RequestId) && Enumerable.Range(1,32).Any(slots => receipt.IntentHash == ClaimHash(config,slots));
    private static ExecutionReply Reject(int status) => new(status, new { accepted = false });
    private static ExecutionReply Ok(object body) => new(200, body);

    private async Task<bool> LocalDatabaseAsync(string workerId, CancellationToken ct)
    {
        if (!options.Valid || workerId != options.WorkerId || !environments.Any(x => x.Digest == options.EnvironmentDigest)) return false;
        var connection = db.Database.GetConnectionString();
        if (string.IsNullOrEmpty(connection)) return false;
        var parsed = new NpgsqlConnectionStringBuilder(connection);
        if (parsed.Database != "quantdesk_m03_test" || parsed.Host is not ("127.0.0.1" or "localhost")) return false;
        return await db.Database.SqlQueryRaw<string>("SELECT current_database() AS \"Value\"").SingleAsync(ct) == "quantdesk_m03_test";
    }

    private async Task<ResearchExecutionWorker?> AuthenticateLockedAsync(string workerId, string token, CancellationToken ct)
    {
        if (token is not { Length: >= 32 and <= 8192 } || !token.All(c => c is >= '!' and <= '~')) return null;
        var worker = await db.ResearchExecutionWorkers.FromSqlInterpolated($"SELECT * FROM research_execution_workers WHERE id = {workerId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (worker is null || !worker.Enabled || !CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(worker.TokenSha256), SHA256.HashData(Encoding.ASCII.GetBytes(token)))) return null;
        return worker;
    }

    public async Task<bool> ReadyAsync(string workerId, string token, CancellationToken ct)
    {
        if (!await LocalDatabaseAsync(workerId, ct)) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ResearchCoordinatorTransaction.LockAsync(db, ct);
        return await AuthenticateLockedAsync(workerId, token, ct) is not null &&
            (options.EnableAllProjects ||
                await db.ResearchProjects.AnyAsync(p => p.Id == options.ProjectId && p.DeletedAtUtc == null, ct));
    }

    public async Task<ExecutionReply> ExchangeAsync(WorkerDeliveryRequest request, string token, CancellationToken ct)
    {
        if (!await LocalDatabaseAsync(request.WorkerId, ct)) return Reject(503);
        WorkerDeliveryRequest r;
        try
        {
            r = WorkerPrivateProtocol.Parse(JsonSerializer.SerializeToUtf8Bytes(new { protocol = "qd-local-worker-v1", operation = request.Operation,
                requestId = request.RequestId, payload = request.Payload }, ExecutionWire.Json));
        }
        catch (JsonException) { return Reject(400); }
        if (r.WorkerId != request.WorkerId || r.Operation is not ("claim" or "resolveClaim" or "progress" or "renew" or "recoverGrant" or "recovered" or "environmentSync")) return Reject(503);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ResearchCoordinatorTransaction.LockAsync(db, ct);
        if (await AuthenticateLockedAsync(r.WorkerId, token, ct) is null) return Reject(401);
        var now = ResearchCoordinatorTransaction.Now(clock);
        var response = r.Operation switch
        {
            "environmentSync" => await EnvironmentSyncAsync(r, now, ct),
            "claim" => await ClaimAsync(r, now, ct),
            "resolveClaim" => await ResolveAsync(r, now, ct),
            "recoverGrant" or "recovered" => await RecoveryAsync(r, now, ct),
            _ => await AttemptExchangeAsync(r, now, ct)
        };
        // A rejected request can still contain an authoritative expiry/fence.
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (response.Body is PendingRecovery recovery)
        {
            var remaining = (long)Math.Floor((recovery.ExpiresAtUtc - ResearchCoordinatorTransaction.Now(clock)).TotalMilliseconds);
            return remaining is > 0 and <= 60000 ? Ok(new { requestId = r.RequestId, job = recovery.Job, remainingMs = remaining, exclusiveAbandonment = true }) : Reject(409);
        }
        if (response.Body is PendingLease lease)
        {
            // Compute remaining validity AFTER the commit. Never replay a full TTL.
            var responseNow = ResearchCoordinatorTransaction.Now(clock);
            var remaining = (long)Math.Floor((lease.ExpiresAtUtc - responseNow).TotalMilliseconds);
            var ownershipRemaining = (long)Math.Floor((lease.OwnershipExpiresAtUtc - responseNow).TotalMilliseconds);
            if (remaining <= 0 || remaining > 120000 || ownershipRemaining < remaining || ownershipRemaining > 120000) return Reject(409);
            if (lease.StopReason is not null && ownershipRemaining != remaining) return Reject(409);
            return lease.StopReason is { } stopReason
                ? Ok(new { requestId = r.RequestId, key = r.Key, remainingMs = remaining, ownershipRemainingMs = ownershipRemaining, directive = "STOP_ONLY",
                    stopDirective = new { reason = stopReason, requestedAt = ExecutionWire.Utc(lease.StopRequestedAtUtc!.Value), stateRevision = lease.StateRevision } })
                : Ok(new { requestId = r.RequestId, key = r.Key, remainingMs = remaining, ownershipRemainingMs = ownershipRemaining, directive = "RUN_ALLOWED" });
        }
        return response;
    }

    private async Task<bool> OtherReceiptAsync(string worker, string request, CancellationToken ct) =>
        await db.ResearchWorkerDeliveries.AnyAsync(x => x.WorkerId == worker && x.RequestId == request, ct) ||
        await db.ResearchWorkerRenewalReceipts.AnyAsync(x => x.WorkerId == worker && x.RequestId == request, ct);

    private async Task<ResearchWorkerAssignment?> BuildAssignmentAsync(ResearchExecution e, ResearchExecutionAttempt a, CancellationToken ct, bool recovery = false)
    {
        // Scope alone is not ownership. Bind the job to its exact persisted
        // execution, researcher and immutable project revision before disclosure.
        if (!options.AllowsProject(e.ProjectId) || a.ExecutionId != e.Id ||
            a.OwnerUserId != e.OwnerUserId || a.WorkerId != options.WorkerId) return null;
        var project = await db.ResearchProjects.FromSqlInterpolated($"SELECT * FROM research_projects WHERE id = {e.ProjectId} AND owner_user_id = {e.OwnerUserId} AND deleted_at_utc IS NULL FOR NO KEY UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (project is null) return null;
        if (!await db.WorkspaceRevisions.AnyAsync(r => r.ProjectId == e.ProjectId && r.Id == e.RevisionId && r.SourceArchiveId == e.ArchiveId && r.RevisionNumber == e.RevisionNumber, ct)) return null;
        var archive = await db.SourceArchives.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == e.ProjectId && x.Id == e.ArchiveId, ct);
        if (archive is null || archive.CompressedSizeBytes is < 1 or > 8 * 1024 * 1024) return null;
        try
        {
            using var document = JsonDocument.Parse(e.SpecificationJson);
            var spec = document.RootElement;
            var source = spec.GetProperty("source"); var environment = spec.GetProperty("environment"); var resources = spec.GetProperty("resources");
            if (source.GetProperty("projectId").GetGuid() != e.ProjectId || source.GetProperty("revisionId").GetGuid() != e.RevisionId ||
                source.GetProperty("snapshotId").GetGuid() != e.RevisionId || source.GetProperty("archiveRef").GetGuid() != archive.Id ||
                source.GetProperty("archiveDigest").GetString() != archive.Digest || source.GetProperty("archiveSizeBytes").GetInt64() != archive.CompressedSizeBytes ||
                source.GetProperty("entryPointFileId").GetString() != e.EntryPointFileId || source.GetProperty("entryPointPath").GetString() != e.EntryPointPath ||
                environment.GetProperty("digest").GetString() != options.EnvironmentDigest ||
                !environments.Any(x => x.Digest == options.EnvironmentDigest && x.ProfileId == environment.GetProperty("profileId").GetString() &&
                    x.EnvironmentId == environment.GetProperty("environmentId").GetString() && x.Version == environment.GetProperty("version").GetString() &&
                    x.PythonVersion == environment.GetProperty("pythonVersion").GetString()) ||
                spec.GetProperty("mode").GetString() != "SCRIPT" || resources.GetProperty("profileId").GetString() != "standard" ||
                (resources.GetProperty("policyVersion").GetString() is not (ResearchExecutionService.PolicyVersion or ResearchExecutionService.NativeWorkspacePolicy or ResearchExecutionService.MarketDatasetPolicy)) || spec.GetProperty("parameters").EnumerateObject().Any() ||
                !spec.GetProperty("requiredCapabilities").EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal).SequenceEqual(Capabilities)) return null;
            var policy = resources.GetProperty("policyVersion").GetString()!;
            // Recovery of an already-admitted native attempt remains possible when
            // the operator disables new native admission.
            if ((policy is ResearchExecutionService.NativeWorkspacePolicy or ResearchExecutionService.MarketDatasetPolicy) && !options.EnableNativeWorkspace && !recovery) return null;
            var isDatasetPolicy=policy==ResearchExecutionService.MarketDatasetPolicy;
            IReadOnlyList<WorkerMarketDataset>? payloads=null;
            if(isDatasetPolicy)
            {
                if(!recovery&&(!options.EnableMarketDatasets||marketDatasets is null))return null;
                var bindings=MarketExecutionDatasetRules.Read(spec);var items=new List<WorkerMarketDataset>();
                foreach(var binding in bindings)
                {
                    // Recovery uses only immutable binding metadata. Never re-disclose data on an abandonment grant.
                    var item=recovery?new WorkerMarketDataset(binding,null,null):await marketDatasets!.ReadAsync(e.OwnerUserId,binding,ct);
                    if(item is null)return null;
                    items.Add(item);
                }
                payloads=items;
            }
            else if(spec.GetProperty("datasets").GetArrayLength()!=0)return null;
            var workspace = archives.Read(archive);
            if (workspace.ResolvePythonEntryPoint(e.EntryPointFileId) != e.EntryPointPath || WorkerPrivateProtocol.Bytes(e.EntryPointPath) > 512) return null;
            var cwd = spec.TryGetProperty("workingDirectory", out var directory) ? directory.GetString() : "";
            if (cwd is null || WorkerPrivateProtocol.Bytes(cwd) > 512 ||
                (cwd.Length != 0 && (policy is not (ResearchExecutionService.NativeWorkspacePolicy or ResearchExecutionService.MarketDatasetPolicy) ||
                !workspace.Nodes.Any(n => n.IsFolder && workspace.GetPath(n.Id) == cwd)))) return null;
            var bytes = archive.GetVerifiedContent();
            var metadata = JsonSerializer.Serialize(new { archive.FormatVersion, archive.Digest, archive.CompressedSizeBytes,
                archive.UncompressedSizeBytes, archive.EntryCount }, ExecutionWire.Json);
            return new(new(e.Id.ToString("D"), a.Id.ToString("D"), a.WorkerId, recovery ? 1 : a.FenceGeneration), e.OwnerUserId.ToString("D"),
                e.RevisionId.ToString("D"), archive.Digest, options.EnvironmentDigest, e.EntryPointFileId, e.EntryPointPath, "SCRIPT", policy, "standard", metadata, Convert.ToHexStringLower(bytes), policy is ResearchExecutionService.NativeWorkspacePolicy or ResearchExecutionService.MarketDatasetPolicy ? cwd : null,payloads);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException or ArgumentException or FormatException) { return null; }
    }

    // Use the same scope for environment demand and actual claims. EF must
    // translate the scope predicate, not call the in-memory AllowsProject method.
    private IQueryable<ResearchExecution> EligibleQueue(DateTime now) => db.ResearchExecutions.Where(e =>
        (options.EnableAllProjects || e.ProjectId == options.ProjectId) &&
        e.State == "QUEUED" && e.QueueDeadlineUtc > now &&
        db.ResearchProjects.Any(p => p.Id == e.ProjectId && p.OwnerUserId == e.OwnerUserId && p.DeletedAtUtc == null) &&
        !db.ResearchExecutionAttempts.Any(a => a.OwnerUserId == e.OwnerUserId && a.ReleasedAtUtc == null));

    private async Task<ExecutionReply> ClaimAsync(WorkerDeliveryRequest r, DateTime now, CancellationToken ct)
    {
        var slots = r.Payload.GetProperty("freeSlots").GetInt32();
        var caps = r.Payload.GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal).ToArray();
        if (!ClaimId(r.RequestId) || !caps.SequenceEqual(options.EnableObservedRuns ? ObservedCapabilities : Capabilities)) return Reject(400);
        if (await OtherReceiptAsync(r.WorkerId, r.RequestId, ct)) return Reject(409);
        var hash = ClaimHash(slots);
        var old = await db.ResearchWorkerClaimReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId, ct);
        if (old is not null)
        {
            if (old.IntentHash != hash) return Reject(409);
            if (old.AttemptId is not { } oldId) return Ok(new { requestId = r.RequestId, job = (ResearchWorkerAssignment?)null });
            var a = await db.ResearchExecutionAttempts.SingleAsync(x => x.Id == oldId, ct);
            var e = await db.ResearchExecutions.SingleAsync(x => x.Id == a.ExecutionId, ct);
            if (!options.AllowsProject(e.ProjectId) || !ScopedReceipt(old) || (options.EnableObservedRuns &&
                await db.ResearchWorkerRenewalReceipts.AnyAsync(x => x.AttemptId == a.Id && x.Directive == "RUN_ALLOWED",ct))) return Reject(409);
            ResearchCoordinatorTransaction.Advance(db, e, a, now, true);
            if (!CanExchange(e, a, now)) return Reject(409);
            var replay = await BuildAssignmentAsync(e, a, ct);
            var afterRead = ResearchCoordinatorTransaction.Now(clock);
            ResearchCoordinatorTransaction.Advance(db, e, a, afterRead, true);
            return replay is null || !CanExchange(e, a, afterRead) ? Reject(409) : Ok(new { requestId = r.RequestId, job = replay });
        }
        if (options.EnableEnvironmentCoordination && !await HasFreshEnvironmentAsync(r.WorkerId,r.RequestId,now,ct)) return Reject(409);
        ResearchWorkerAssignment? job = null;
        // Keep a single active attempt per worker in either scope, regardless
        // of the number of advertised slots or number of eligible projects.
        if (slots > 0 && !await db.ResearchExecutionAttempts.AnyAsync(x => x.WorkerId == r.WorkerId && x.ReleasedAtUtc == null, ct) &&
            await db.ResearchExecutionAttempts.CountAsync(x => x.ReleasedAtUtc == null, ct) < 32)
        {
            // The global admission queue is bounded to 32. In all-project
            // mode scan that bound so an incompatible older run cannot block
            // otherwise eligible projects. Preserve the old pilot scan bound.
            var queued = await EligibleQueue(now)
                .OrderBy(e => e.SubmittedAtUtc).ThenBy(e => e.Id)
                .Take(options.EnableAllProjects ? 32 : 2).ToListAsync(ct);
            foreach (var e in queued)
            {
                var a = ResearchExecutionAttempt.Claim(e, r.WorkerId, now);
                job = await BuildAssignmentAsync(e, a, ct);
                if (job is null) continue;
                var afterRead = ResearchCoordinatorTransaction.Now(clock);
                if (afterRead >= a.LeaseExpiresAtUtc || afterRead >= e.QueueDeadlineUtc ||
                    (options.EnableEnvironmentCoordination && !await HasFreshEnvironmentAsync(r.WorkerId,r.RequestId,afterRead,ct))) { job = null; break; }
                e.MarkClaimed(now); ResearchCoordinatorTransaction.StateEvent(db, e);
                if (!options.EnableObservedRuns)
                {
                    if (!e.RequestClaimedStop("POLICY_REVOKED", now)) throw new InvalidOperationException("Assignment acceptance must be stop-only.");
                    a.BeginStopping(now); ResearchCoordinatorTransaction.StateEvent(db, e);
                }
                db.ResearchExecutionAttempts.Add(a);
                break;
            }
        }
        db.ResearchWorkerClaimReceipts.Add(ResearchWorkerClaimReceipt.Record(r.WorkerId, r.RequestId, hash,
            job is null ? null : Guid.ParseExact(job.Key.AttemptId, "D"), now));
        return Ok(new { requestId = r.RequestId, job });
    }

    private async Task<ExecutionReply> ResolveAsync(WorkerDeliveryRequest r, DateTime now, CancellationToken ct)
    {
        var claimId = r.Payload.GetProperty("claimId").GetString()!;
        if (!ClaimId(claimId) || r.RequestId != claimId + "-resolve" || await OtherReceiptAsync(r.WorkerId, claimId, ct) || await OtherReceiptAsync(r.WorkerId, r.RequestId, ct) ||
            await db.ResearchWorkerClaimReceipts.AnyAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId, ct)) return Reject(409);
        var old = await db.ResearchWorkerClaimReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == r.WorkerId && x.RequestId == claimId, ct);
        bool resolved;
        if (old is null)
        {
            // Tombstone the original ID in the same namespace as claims. A late
            // request can no longer allocate an attempt after the worker clears its intent.
            db.ResearchWorkerClaimReceipts.Add(ResearchWorkerClaimReceipt.Record(r.WorkerId, claimId, AbsentClaimHash, null, now));
            resolved = true;
        }
        else if (old.AttemptId is not { } attemptId) resolved = true;
        else
        {
            var a = await db.ResearchExecutionAttempts.SingleAsync(x => x.Id == attemptId, ct);
            var e = await db.ResearchExecutions.SingleAsync(x => x.Id == a.ExecutionId, ct);
            if (!options.AllowsProject(e.ProjectId) || a.OwnerUserId != e.OwnerUserId ||
                !ScopedReceipt(old)) return Reject(409);
            ResearchCoordinatorTransaction.Advance(db, e, a, now, true);
            resolved = e.IsTerminal && a.ReleasedAtUtc is not null;
            // A lost claim response can be reconstructed for cleanup only, never
            // as fresh launch authority. Keep the original identity/fence.
            if (!resolved && options.EnableRecovery && a.Quarantined && now >= a.LeaseExpiresAtUtc)
            {
                var job = await BuildAssignmentAsync(e,a,ct,recovery:true);
                if (job is not null) return Ok(new { requestId = r.RequestId, workerId = r.WorkerId, claimId, resolved = false, job });
            }
        }
        return Ok(new { requestId = r.RequestId, workerId = r.WorkerId, claimId, resolved });
    }

    private bool CanExchange(ResearchExecution e, ResearchExecutionAttempt a, DateTime now) =>
        options.AllowsProject(e.ProjectId) && a.ExecutionId == e.Id && a.OwnerUserId == e.OwnerUserId &&
        a.WorkerId == options.WorkerId && !a.Quarantined && a.ReleasedAtUtc is null && a.FenceGeneration == 1 && now < a.LeaseExpiresAtUtc &&
        (options.EnableObservedRuns ? e.State is ("PREPARING" or "RUNNING" or "STOPPING") : e.State == "STOPPING" && e.StopReason == "POLICY_REVOKED");

    private sealed record PendingLease(DateTime ExpiresAtUtc, DateTime OwnershipExpiresAtUtc, string? StopReason, DateTime? StopRequestedAtUtc, long StateRevision);

    private async Task<ExecutionReply> AttemptExchangeAsync(WorkerDeliveryRequest r, DateTime now, CancellationToken ct)
    {
        if (r.Key is not { } key || !Guid.TryParseExact(key.ExecutionId, "D", out var execution) || execution.ToString("D") != key.ExecutionId ||
            !Guid.TryParseExact(key.AttemptId, "D", out var attempt) || attempt.ToString("D") != key.AttemptId || key.FenceGeneration != 1) return Reject(409);
        var a = await db.ResearchExecutionAttempts.SingleOrDefaultAsync(x => x.Id == attempt && x.ExecutionId == execution && x.WorkerId == r.WorkerId, ct);
        if (a is null) return Reject(409);
        var e = await db.ResearchExecutions.SingleAsync(x => x.Id == execution, ct);
        var claim = await db.ResearchWorkerClaimReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == r.WorkerId && x.AttemptId == a.Id, ct);
        if (!options.AllowsProject(e.ProjectId) || a.OwnerUserId != e.OwnerUserId ||
            claim is null || !ScopedReceipt(claim)) return Reject(409);
        if (r.Operation == "progress")
        {
            if (r.RequestId != claim.RequestId + "-preparing" || r.Payload.GetProperty("phase").GetString() != "Preparing") return Reject(409);
        }
        else
        {
            var prefix = claim.RequestId + "-lease-";
            if (!r.RequestId.StartsWith(prefix,StringComparison.Ordinal) || !long.TryParse(r.RequestId.AsSpan(prefix.Length),out var sequence) ||
                sequence < 0 || sequence > 2000 || r.RequestId != prefix + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                (!options.EnableObservedRuns && sequence != 0)) return Reject(409);
        }
        ResearchCoordinatorTransaction.Advance(db, e, a, now, true);
        if (!CanExchange(e, a, now) ||
            await db.ResearchWorkerClaimReceipts.AnyAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId, ct) ||
            await db.ResearchWorkerDeliveries.AnyAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId, ct)) return Reject(409);
        var old = await db.ResearchWorkerRenewalReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId, ct);
        // Progress is a read-only readiness echo: no state change, no permission to launch.
        if (r.Operation == "progress") return old is not null ? Reject(409) : Ok(new { requestId = r.RequestId, key, accepted = true });
        var directive = e.StopReason is null ? "RUN_ALLOWED" : "STOP_ONLY";
        DateTime cap, ownershipCap;
        if (old is not null)
        {
            if (old.AttemptId != a.Id || old.FenceGeneration != key.FenceGeneration || old.Directive != directive) return Reject(409);
            cap = old.LeaseExpiresAtUtc < a.LeaseExpiresAtUtc ? old.LeaseExpiresAtUtc : a.LeaseExpiresAtUtc;
            // Replaying an old receipt may never borrow a newer ownership lease.
            var recordedOwnership = old.OwnershipExpiresAtUtc ?? old.LeaseExpiresAtUtc;
            ownershipCap = recordedOwnership < a.LeaseExpiresAtUtc ? recordedOwnership : a.LeaseExpiresAtUtc;
        }
        else
        {
            if (options.EnableObservedRuns)
            {
                var expectedSequence = await db.ResearchWorkerRenewalReceipts.CountAsync(x => x.AttemptId == a.Id,ct);
                if (r.RequestId != claim.RequestId + "-lease-" + expectedSequence.ToString(System.Globalization.CultureInfo.InvariantCulture)) return Reject(409);
            }
            var stage = a.StageDeadline(e);
            var renewed = options.EnableObservedRuns
                ? a.RenewObservedOwnership(now, stage)
                : a.Renew(now, stage);
            if (!renewed) return Reject(409);
            // The execution grant retains its original stage cap. Ownership is
            // independently recorded, including on receipts used for exact replay.
            cap = a.LeaseExpiresAtUtc < stage ? a.LeaseExpiresAtUtc : stage;
            ownershipCap = a.LeaseExpiresAtUtc;
            db.ResearchWorkerRenewalReceipts.Add(ResearchWorkerRenewalReceipt.Record(a, r.RequestId, directive, cap, ownershipCap));
        }
        // A replay is bounded by both the immutable original grant and the
        // current stage (which may have shortened after an accepted stop).
        var currentStage = a.StageDeadline(e);
        if (currentStage < cap) cap = currentStage;
        if (e.StopReason is not null && currentStage < ownershipCap) ownershipCap = currentStage;
        if (ownershipCap < cap) cap = ownershipCap;
        return cap <= now || ownershipCap <= now ? Reject(409) : Ok(new PendingLease(cap, ownershipCap, e.StopReason, e.StopRequestedAtUtc, e.StateRevision));
    }

    private const int RecoverySeconds = 60;
    private sealed record PendingRecovery(ResearchWorkerAssignment Job, DateTime ExpiresAtUtc);
    private static QecObservationTime At(DateTime value) => QecObservationTime.Parse(ExecutionWire.Utc(value));

    private async Task<ExecutionReply> RecoveryAsync(WorkerDeliveryRequest r, DateTime now, CancellationToken ct)
    {
        if (!options.EnableRecovery || r.Record is not { } record || r.Key is not { FenceGeneration: 1 } key ||
            !Guid.TryParseExact(key.AttemptId,"D",out var attempt) || !Guid.TryParseExact(key.ExecutionId,"D",out var execution) ||
            key.AttemptId != attempt.ToString("D") || key.ExecutionId != execution.ToString("D")) return Reject(409);
        var a = await db.ResearchExecutionAttempts.SingleOrDefaultAsync(x => x.Id == attempt && x.ExecutionId == execution && x.WorkerId == r.WorkerId,ct);
        if (a is null) return Reject(409);
        var e = await db.ResearchExecutions.SingleAsync(x => x.Id == execution,ct);
        var claim = await db.ResearchWorkerClaimReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.AttemptId == a.Id && x.WorkerId == a.WorkerId,ct);
        if (claim is null || !ScopedReceipt(claim) || !options.AllowsProject(e.ProjectId) ||
            a.OwnerUserId != e.OwnerUserId) return Reject(409);
        using var spec = JsonDocument.Parse(e.SpecificationJson);
        var source = spec.RootElement.GetProperty("source");
        if (record.ResearcherId != e.OwnerUserId.ToString("D") || record.RevisionId != e.RevisionId.ToString("D") ||
            record.SourceDigest != source.GetProperty("archiveDigest").GetString() || record.EnvironmentDigest != options.EnvironmentDigest ||
            record.EnvironmentDigest != spec.RootElement.GetProperty("environment").GetProperty("digest").GetString() ||
            record.EntryId != e.EntryPointFileId || record.EntryPath != e.EntryPointPath) return Reject(409);
        var payload = Encoding.UTF8.GetBytes(r.Payload.GetRawText()); var hash = Hash(r.Payload.GetRawText());
        var old = await db.ResearchWorkerDeliveries.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId,ct);
        if (old is not null && (old.AttemptId != a.Id || old.FenceGeneration != 1 || old.Operation != r.Operation || old.PayloadSha256 != hash || !old.Payload.AsSpan().SequenceEqual(payload))) return Reject(409);
        if (r.Operation == "recovered" && old is not null)
            return old.Acknowledged ? Ok(new { requestId = r.RequestId, key, accepted = true }) : Reject(503);
        if (await db.ResearchWorkerClaimReceipts.AnyAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId,ct) ||
            await db.ResearchWorkerRenewalReceipts.AnyAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId,ct)) return Reject(409);
        ResearchCoordinatorTransaction.Advance(db,e,a,now,true);
        // A fence alone is not a native stop. Wait until the old execution
        // lease has elapsed, and require trusted exclusive-host recovery.
        if (!a.Quarantined || a.FenceGeneration != 2 || a.ReleasedAtUtc is not null || e.State != "RECONCILING" || now < a.LeaseExpiresAtUtc) return Reject(409);
        if (r.Operation == "recoverGrant")
        {
            if (!ValidRecoveryId(r.RequestId)) return Reject(400);
            var grants = db.ResearchWorkerDeliveries.Where(x => x.AttemptId == a.Id && x.Operation == "recoverGrant");
            var latest = await grants.OrderByDescending(x => x.ReceivedAtUtc).FirstOrDefaultAsync(ct);
            if (old is not null && (latest is null || latest.RequestId != old.RequestId || now >= old.ReceivedAtUtc.AddSeconds(RecoverySeconds))) return Reject(409);
            if (old is null && ((latest is not null && now < latest.ReceivedAtUtc.AddSeconds(RecoverySeconds)) || await grants.CountAsync(ct) >= 128)) return Reject(409);
            var job = await BuildAssignmentAsync(e,a,ct,recovery:true);
            if (job is null) return Reject(409);
            if (old is null) db.ResearchWorkerDeliveries.Add(ResearchWorkerDelivery.Record(r.WorkerId,r.RequestId,a.Id,1,"recoverGrant",hash,payload,now,null,0,true));
            return Ok(new PendingRecovery(job,(old?.ReceivedAtUtc ?? now).AddSeconds(RecoverySeconds)));
        }
        const string suffix = "-evidence";
        if (!r.RequestId.EndsWith(suffix,StringComparison.Ordinal)) return Reject(409);
        var grantId = r.RequestId[..^suffix.Length];
        if (!ValidRecoveryId(grantId)) return Reject(409);
        var grant = await db.ResearchWorkerDeliveries.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == r.WorkerId && x.RequestId == grantId && x.AttemptId == a.Id && x.Operation == "recoverGrant",ct);
        if (grant is null || now >= grant.ReceivedAtUtc.AddSeconds(RecoverySeconds) || now < grant.ReceivedAtUtc) return Reject(409);
        var evidence = WorkerNativeEvidence.Parse(r.Payload);
        if (!ValidRecoveredEvidence(evidence,grant.ReceivedAtUtc,now)) return Reject(409);
        // A durable accepted start establishes launch; no RUN_ALLOWED receipt
        // establishes nonlaunch for the guarded worker. An authority grant alone
        // does not prove that Python ran. After verified exclusive-host cleanup,
        // represent unknown launch explicitly in the public result. Never turn
        // an absence proof into a claim about historical process execution.
        var startRow = await db.ResearchWorkerDeliveries.AsNoTracking().SingleOrDefaultAsync(x => x.AttemptId == a.Id && x.Operation == "progress" && x.Acknowledged,ct);
        string? startedAt = null;
        if (startRow is not null)
        {
            using var startDoc = JsonDocument.Parse(startRow.Payload);
            startedAt = WorkerProcessObservation.Parse(startDoc.RootElement.GetProperty("observation"),"PINNED_SCRIPT_ARGV").Timestamp;
        }
        var mayHaveLaunched = await db.ResearchWorkerRenewalReceipts.AnyAsync(x => x.AttemptId == a.Id && x.Directive == "RUN_ALLOWED",ct);
        var launchUnknown = startedAt is null && mayHaveLaunched;
        SettleRecovery(e,a,startedAt,launchUnknown,now);
        db.ResearchWorkerDeliveries.Add(ResearchWorkerDelivery.Record(r.WorkerId,r.RequestId,a.Id,1,"recovered",hash,payload,now,null,0,true));
        return Ok(new { requestId = r.RequestId, key, accepted = true });
    }

    private static bool ValidRecoveryId(string id)
    {
        var parts = id.Split('-');
        return id.Length <= 100 && parts.Length == 4 && parts[2] == "recovery" &&
            new[] { parts[0], parts[1], parts[3] }.All(p => p.Length > 0 && p.All(char.IsAsciiDigit));
    }

    private static bool ValidRecoveredEvidence(WorkerNativeEvidence e, DateTime grant, DateTime now) =>
        e.Outcome == "RecoveredAfterWorkerLoss" && !e.RequiresReconciliation && e.NeverAllocated is null && !e.GateReleased &&
        e.SandboxRemoved && e.SourceDisposed && e.CaptureStatus == "Unavailable" && e.ObservedBytes == 0 && e.CapturedBytes == 0 &&
        e.Stdout.Length == 0 && e.Stderr.Length == 0 && e.ProcessExitCode is null && e.OomKilled is null && e.StopReason is null &&
        e.ControlSignal is null && e.StopDirective is null && e.CpuUsageUsec is null && e.MemoryLastBytes is null && e.CaptureIssue is null &&
        e.RuntimeImageId is null && e.ProcessStartObservation is null && e.ProcessExitObservation is null &&
        e.CleanupObservation is { Method: "RECOVERY_INVENTORY_ABSENT" } cleanup &&
        QecObservationTime.Parse(cleanup.Timestamp).CompareTo(At(grant)) >= 0 && QecObservationTime.Parse(cleanup.Timestamp).CompareTo(At(now)) <= 0;

    private void SettleRecovery(ResearchExecution e, ResearchExecutionAttempt a, string? startedAt, bool launchUnknown, DateTime now)
    {
        var state = e.StopReason switch { "USER_CANCELLED" => "CANCELLED", "DEADLINE_EXCEEDED" => "TIMED_OUT", _ => "FAILED" };
        var resultId = Guid.NewGuid();
        using var doc = JsonDocument.Parse(e.SpecificationJson); var spec = doc.RootElement;
        var source = spec.GetProperty("source").EnumerateObject().Where(p => p.Name is not ("archiveRef" or "archiveSizeBytes")).ToDictionary(p => p.Name,p => p.Value.Clone());
        // Null is reserved for the public recovered-result variant. The private
        // worker contracts retain their existing boolean launch semantics.
        var process = new Dictionary<string,object?> { ["launched"] = launchUnknown ? (object?)null : startedAt is not null };
        if (launchUnknown) process["launchStatus"] = "UNKNOWN";
        if (startedAt is not null) process["startedAt"] = startedAt;
        var unavailable = launchUnknown || startedAt is not null;
        var output = new Dictionary<string,object> { ["status"] = unavailable ? "UNAVAILABLE" : "NOT_APPLICABLE", ["stdout"] = new { capturedBytes = 0 }, ["stderr"] = new { capturedBytes = 0 } };
        if (unavailable) output["reason"] = "COLLECTION_FAILED";
        var result = new Dictionary<string,object> {
            ["contractVersion"] = "1.0", ["executionId"] = e.Id, ["resultId"] = resultId, ["state"] = state,
            ["submittedAt"] = ExecutionWire.Utc(e.SubmittedAtUtc), ["completedAt"] = ExecutionWire.Utc(now), ["process"] = process, ["output"] = output,
            ["diagnostics"] = Array.Empty<object>(), ["structuredResults"] = new { status = "DISABLED", metrics = Array.Empty<object>(), tables = Array.Empty<object>(), charts = Array.Empty<object>() },
            ["artifacts"] = new { status = "DISABLED", entries = Array.Empty<object>() }, ["resourceUsage"] = new Dictionary<string,long>(),
            ["reproducibility"] = ResearchExecutionService.Reproducibility(spec, source)
        };
        if (e.StopReason is { } reason) result["stopReason"] = reason;
        if (state == "FAILED") result["error"] = new { code = "INFRASTRUCTURE_FAILURE", message = launchUnknown
            ? "Execution authority was lost; verified recovery removed its native resources. Python launch history could not be established."
            : "Execution authority was lost; verified recovery removed its native resources.", retryable = false };
        e.SettleRecovered(now,state,resultId,JsonSerializer.Serialize(result,ExecutionWire.Json));
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e,e.LatestEventSequence-1,now,"RESULT_AVAILABLE",JsonSerializer.Serialize(new { resultId },ExecutionWire.Json)));
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e,e.LatestEventSequence,now,"EXECUTION_COMPLETED",JsonSerializer.Serialize(new { state, stateRevision = e.StateRevision, resultId, completedAt = ExecutionWire.Utc(now) },ExecutionWire.Json)));
        a.ReleaseRecovered(now);
    }

    private const int InventorySeconds = 30;
    private const string EnvironmentSuffix = "-environment";

    private async Task<bool> HasFreshEnvironmentAsync(string worker, string claimId, DateTime now, CancellationToken ct)
    {
        var ticket = await db.ResearchEnvironmentPreflights.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == worker && x.ClaimId == claimId,ct);
        if (ticket is null || !ticket.Current || ticket.Decision != "READY" || ticket.Digest != options.EnvironmentDigest ||
            now < ticket.RecordedAtUtc || now >= ticket.RecordedAtUtc.AddSeconds(InventorySeconds)) return false;
        var matching = environments.Where(x => x.Digest == ticket.Digest).ToArray();
        if (matching.Length != 1) return false;
        var env = matching[0];
        return await db.ResearchEnvironmentIdentities.AnyAsync(x => x.Digest == ticket.Digest && x.RuntimeImageId == options.RuntimeImageId &&
            x.EnvironmentId == env.EnvironmentId && x.Version == env.Version && x.ProfileId == env.ProfileId && x.PythonVersion == env.PythonVersion,ct);
    }

    // Called under the same transaction/advisory lock as claim and settlement.
    // The local host must be exclusively owned by this authenticated worker.
    private async Task<ExecutionReply> EnvironmentSyncAsync(WorkerDeliveryRequest r, DateTime now, CancellationToken ct)
    {
        if (!options.EnableEnvironmentCoordination || !options.EnableObservedRuns || !r.RequestId.EndsWith(EnvironmentSuffix,StringComparison.Ordinal)) return Reject(503);
        var claimId = r.RequestId[..^EnvironmentSuffix.Length];
        if (!ClaimId(claimId) || await OtherReceiptAsync(r.WorkerId,r.RequestId,ct) || await OtherReceiptAsync(r.WorkerId,claimId,ct) ||
            await db.ResearchWorkerClaimReceipts.AnyAsync(x => x.WorkerId == r.WorkerId && (x.RequestId == claimId || x.RequestId == r.RequestId),ct)) return Reject(409);
        var digest = r.Payload.GetProperty("environmentDigest").GetString()!;
        var image = r.Payload.GetProperty("runtimeImageId").GetString()!;
        if (digest != options.EnvironmentDigest || image != options.RuntimeImageId) return Reject(409);
        // Unreleased attempts, including quarantined attempts, prohibit all cache maintenance.
        if (await db.ResearchExecutionAttempts.AnyAsync(x => x.WorkerId == r.WorkerId && x.ReleasedAtUtc == null,ct)) return Reject(409);
        var matching = environments.Where(x => x.Digest == digest).ToArray();
        if (matching.Length != 1) return Reject(409);
        var env = matching[0];
        var identity = await db.ResearchEnvironmentIdentities.SingleOrDefaultAsync(x => x.Digest == digest,ct);
        if (identity is not null && (identity.EnvironmentId != env.EnvironmentId || identity.Version != env.Version ||
            identity.ProfileId != env.ProfileId || identity.PythonVersion != env.PythonVersion || identity.RuntimeImageId != image)) return Reject(409);
        if (identity is null && await db.ResearchEnvironmentIdentities.AnyAsync(x => x.EnvironmentId == env.EnvironmentId && x.Version == env.Version,ct)) return Reject(409);
        var hash = Hash(r.Payload.GetRawText());
        var old = await db.ResearchEnvironmentPreflights.SingleOrDefaultAsync(x => x.WorkerId == r.WorkerId && x.ClaimId == claimId,ct);
        if (old is not null)
        {
            if (!old.Current || old.Digest != digest || old.PayloadHash != hash || now < old.RecordedAtUtc || now >= old.RecordedAtUtc.AddSeconds(InventorySeconds)) return Reject(409);
            return SyncReply(r,old.Decision,digest);
        }
        // Check demand without allocating an attempt. Immutable specification is
        // verified again by BuildAssignmentAsync before any source disclosure.
        var queued = await EligibleQueue(now).AsNoTracking()
            .OrderBy(e => e.SubmittedAtUtc).ThenBy(e => e.Id)
            .Select(e => e.SpecificationJson).Take(32).ToListAsync(ct);
        var demand = queued.Any(spec => MatchesEnvironment(spec,env));
        var ready = r.Payload.GetProperty("state").GetString() == "READY";
        var decision = !demand ? "WAIT" : ready ? "READY" : r.Payload.GetProperty("canPrepare").GetBoolean() ? "PREPARE" : "WAIT";
        // A fresh idle observation supersedes any previous ticket before issuing
        // a new one. Save the invalidation before INSERT to respect the unique
        // partial index, but commit both writes in the enclosing transaction.
        var previous = await db.ResearchEnvironmentPreflights.Where(x => x.WorkerId == r.WorkerId && x.Current).ToListAsync(ct);
        foreach (var ticket in previous) ticket.Supersede();
        if (previous.Count != 0) await db.SaveChangesAsync(ct);
        if (identity is null) db.ResearchEnvironmentIdentities.Add(ResearchEnvironmentIdentity.Record(digest,env.EnvironmentId,env.Version,env.ProfileId,env.PythonVersion,image,now));
        // No durable WAIT receipt is needed for an idle poll with no demand;
        // no claim or maintenance authority is created in that response.
        if (demand) db.ResearchEnvironmentPreflights.Add(ResearchEnvironmentPreflight.Record(r.WorkerId,claimId,digest,hash,decision,now));
        return SyncReply(r,decision,digest);
    }

    private static bool MatchesEnvironment(string specification, ApprovedExecutionEnvironment env)
    {
        try
        {
            using var doc = JsonDocument.Parse(specification);
            var value = doc.RootElement.GetProperty("environment");
            return value.GetProperty("digest").GetString() == env.Digest && value.GetProperty("profileId").GetString() == env.ProfileId &&
                value.GetProperty("environmentId").GetString() == env.EnvironmentId && value.GetProperty("version").GetString() == env.Version && value.GetProperty("pythonVersion").GetString() == env.PythonVersion;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return false; }
    }

    private static ExecutionReply SyncReply(WorkerDeliveryRequest r,string decision,string digest) =>
        Ok(new { requestId = r.RequestId, workerId = r.WorkerId, claimAllowed = decision == "READY", prepareDigest = decision == "PREPARE" ? digest : null });
}
