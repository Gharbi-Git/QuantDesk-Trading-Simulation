using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

internal static class ResearchCoordinatorTransaction
{
    // All admission, cancellation, expiry and coordinator writes serialize on
    // the existing database-scoped transaction lock, including across API instances.
    internal const long LockId = 516054092006L;
    internal static Task LockAsync(QuantDeskDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({LockId})", ct);
    internal static DateTime Now(TimeProvider clock) => new(clock.GetUtcNow().UtcTicks / 10 * 10, DateTimeKind.Utc);
    internal static void StateEvent(QuantDeskDbContext db, ResearchExecution e)
    {
        object payload = e.StopReason is null ? new { state = e.State, stateRevision = e.StateRevision } :
            new { state = e.State, stateRevision = e.StateRevision, stopReason = e.StopReason };
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e, e.LatestEventSequence,
            e.StateChangedAtUtc, "STATE_CHANGED", JsonSerializer.Serialize(payload, ExecutionWire.Json)));
    }
    internal static void UnclaimedTerminalEvents(QuantDeskDbContext db, ResearchExecution e)
    {
        var when = e.CompletedAtUtc ?? throw new InvalidOperationException("Missing completion timestamp.");
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e, 2, when, "RESULT_AVAILABLE",
            JsonSerializer.Serialize(new { resultId = e.ResultId }, ExecutionWire.Json)));
        db.ResearchExecutionEvents.Add(ResearchExecutionEvent.Record(e, 3, when, "EXECUTION_COMPLETED",
            JsonSerializer.Serialize(new { state = e.State, stateRevision = e.StateRevision, resultId = e.ResultId, completedAt = ExecutionWire.Utc(when) }, ExecutionWire.Json)));
    }
    internal static void Advance(QuantDeskDbContext db, ResearchExecution e, ResearchExecutionAttempt a, DateTime now, bool workerEnabled)
    {
        if (a.Quarantined || a.ReleasedAtUtc is not null || e.IsTerminal) return;
        if (now < e.StateChangedAtUtc) throw new InvalidOperationException("Coordinator clock moved backwards.");
        // An already expired lease cannot be revived by a late renewal. If the
        // stage deadline came first, latch its stop reason before fencing.
        var stage = a.CleanupDeadlineUtc ?? a.PreparationDeadlineUtc;
        if (a.CleanupDeadlineUtc is null && a.AbsoluteDeadlineUtc < stage) stage = a.AbsoluteDeadlineUtc;
        if (e.State == "PREPARING" && now >= stage && stage <= a.LeaseExpiresAtUtc &&
            e.RequestClaimedStop("DEADLINE_EXCEEDED", now))
        {
            a.BeginStopping(now);
            StateEvent(db, e);
        }
        if (!workerEnabled || now >= a.LeaseExpiresAtUtc || (a.CleanupDeadlineUtc is { } cleanup && now >= cleanup))
        {
            a.Fence(now);
            e.MarkReconciling(now);
            StateEvent(db, e);
        }
    }
}

// Transactional prelaunch authority store. Deliberately NOT registered in the
// API DI container and NOT reachable from the worker transport. It neither
// returns archive/job payloads nor authorizes Docker operations. Dedicated
// PostgreSQL acceptance tests exercise the methods directly. No claimed
// terminal outcome or resource release is authorized by this claim store.
public sealed class ResearchCoordinatorStore(QuantDeskDbContext db, TimeProvider clock)
{
    public sealed record ClaimDisposition(Guid? ExecutionId, Guid? AttemptId, bool Replay);
    public sealed record LeaseDisposition(DateTime ExpiresAtUtc, string Directive, string? StopReason, long StateRevision);

    private async Task VerifyAcceptanceDatabaseAsync(CancellationToken ct)
    {
        var parsed = new Npgsql.NpgsqlConnectionStringBuilder(db.Database.GetConnectionString() ?? throw new InvalidOperationException("Missing connection string."));
        if (parsed.Database != "quantdesk_m03_test" || parsed.Host is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException("Coordinator acceptance requires the dedicated local M03 test database.");
        var actual = await db.Database.SqlQueryRaw<string>("SELECT current_database() AS \"Value\"").SingleAsync(ct);
        if (actual != "quantdesk_m03_test") throw new InvalidOperationException("Unexpected coordinator acceptance database.");
    }

    public async Task<ClaimDisposition> ClaimForAcceptanceAsync(string workerId, string requestId,
        int freeSlots, IReadOnlyCollection<string> readyDigests, CancellationToken ct)
    {
        if (!ExecutionWire.Identifier(workerId) || !ExecutionWire.Identifier(requestId) || freeSlots is < 0 or > 32 ||
            readyDigests.Count > 64 || readyDigests.Any(d => !ExecutionWire.Digest(d)))
            throw new ArgumentException("Invalid claim request.");
        await VerifyAcceptanceDatabaseAsync(ct);
        var ready = readyDigests.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { freeSlots, ready }))));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ResearchCoordinatorTransaction.LockAsync(db, ct);
        var worker = await db.ResearchExecutionWorkers.SingleOrDefaultAsync(x => x.Id == workerId && x.Enabled, ct)
            ?? throw new InvalidOperationException("Worker is not enabled.");
        if (await db.ResearchWorkerDeliveries.AnyAsync(x => x.WorkerId == workerId && x.RequestId == requestId,ct) ||
            await db.ResearchWorkerRenewalReceipts.AnyAsync(x => x.WorkerId == workerId && x.RequestId == requestId,ct))
            throw new InvalidOperationException("Conflicting claim request identity.");
        var previous = await db.ResearchWorkerClaimReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == workerId && x.RequestId == requestId, ct);
        if (previous is not null)
        {
            if (previous.IntentHash != hash) throw new InvalidOperationException("Conflicting claim replay.");
            var previousAttempt = previous.AttemptId is { } id ? await db.ResearchExecutionAttempts.AsNoTracking().SingleAsync(x => x.Id == id, ct) : null;
            // Returns identity for reconciliation only, not fresh run authority.
            return new(previousAttempt?.ExecutionId, previousAttempt?.Id, true);
        }
        var now = ResearchCoordinatorTransaction.Now(clock);
        ResearchExecutionAttempt? attempt = null;
        if (freeSlots > 0 && await db.ResearchExecutionAttempts.CountAsync(x => x.WorkerId == workerId && x.ReleasedAtUtc == null, ct) < worker.MaxSlots &&
            await db.ResearchExecutionAttempts.CountAsync(x => x.ReleasedAtUtc == null, ct) < 32)
        {
            var queued = await db.ResearchExecutions.Where(e => e.State == "QUEUED" && e.QueueDeadlineUtc > now &&
                !db.ResearchExecutionAttempts.Any(a => a.OwnerUserId == e.OwnerUserId && a.ReleasedAtUtc == null) &&
                db.ResearchProjects.Any(p => p.Id == e.ProjectId && p.DeletedAtUtc == null))
                .OrderBy(e => e.SubmittedAtUtc).ThenBy(e => e.Id).Take(32).ToListAsync(ct);
            foreach (var e in queued)
            {
                using var specification = JsonDocument.Parse(e.SpecificationJson);
                var digest = specification.RootElement.GetProperty("environment").GetProperty("digest").GetString();
                if (digest is null || !ready.Contains(digest, StringComparer.Ordinal)) continue;
                // This test-only claim cannot send source or authorize native execution.
                attempt = ResearchExecutionAttempt.Claim(e, workerId, now);
                e.MarkClaimed(now);
                db.ResearchExecutionAttempts.Add(attempt);
                ResearchCoordinatorTransaction.StateEvent(db, e);
                break;
            }
        }
        db.ResearchWorkerClaimReceipts.Add(ResearchWorkerClaimReceipt.Record(workerId, requestId, hash, attempt?.Id, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(attempt?.ExecutionId, attempt?.Id, false);
    }

    public async Task<LeaseDisposition?> RenewForAcceptanceAsync(string workerId, string requestId, Guid executionId, Guid attemptId, long fence, CancellationToken ct)
    {
        if (!ExecutionWire.Identifier(workerId) || !ExecutionWire.Identifier(requestId) || executionId == Guid.Empty || attemptId == Guid.Empty || fence < 1)
            throw new ArgumentException("Invalid renewal request.");
        await VerifyAcceptanceDatabaseAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ResearchCoordinatorTransaction.LockAsync(db, ct);
        var a = await db.ResearchExecutionAttempts.SingleOrDefaultAsync(x => x.Id == attemptId && x.ExecutionId == executionId && x.WorkerId == workerId, ct);
        if (a is null || a.FenceGeneration != fence || a.Quarantined || a.ReleasedAtUtc is not null) return null;
        var worker = await db.ResearchExecutionWorkers.SingleAsync(x => x.Id == workerId, ct);
        var e = await db.ResearchExecutions.SingleAsync(x => x.Id == executionId, ct);
        var now = ResearchCoordinatorTransaction.Now(clock);
        ResearchCoordinatorTransaction.Advance(db, e, a, now, worker.Enabled);
        LeaseDisposition? result = null;
        if (!a.Quarantined && (e.State is "PREPARING" or "STOPPING"))
        {
            var directive = e.State == "STOPPING" ? "STOP_ONLY" : "RUN_ALLOWED";
            if (await db.ResearchWorkerDeliveries.AnyAsync(x => x.WorkerId == workerId && x.RequestId == requestId,ct) ||
                await db.ResearchWorkerClaimReceipts.AnyAsync(x => x.WorkerId == workerId && x.RequestId == requestId,ct))
                throw new InvalidOperationException("Conflicting renewal request identity.");
            var previous = await db.ResearchWorkerRenewalReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == workerId && x.RequestId == requestId, ct);
            if (previous is not null)
            {
                if (previous.AttemptId != a.Id || previous.FenceGeneration != fence) throw new InvalidOperationException("Conflicting renewal replay.");
                var cap = previous.LeaseExpiresAtUtc < a.LeaseExpiresAtUtc ? previous.LeaseExpiresAtUtc : a.LeaseExpiresAtUtc;
                if (now < cap && previous.Directive == directive) result = new(cap, directive, e.StopReason, e.StateRevision);
            }
            else if (a.Renew(now))
            {
                db.ResearchWorkerRenewalReceipts.Add(ResearchWorkerRenewalReceipt.Record(a, requestId, directive));
                result = new(a.LeaseExpiresAtUtc, directive, e.StopReason, e.StateRevision);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }
}
