using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

// Authenticated private candidates. Verified never-allocated results and
// scoped local observed runs may settle. Uncertain workloads retain capacity.
public sealed class ResearchWorkerDeliveryIntake(QuantDeskDbContext db, TimeProvider clock, ResearchAssignmentAcceptanceOptions? options = null) : IResearchWorkerDeliveryIntake
{
    private static ExecutionReply Reject(int status) => new(status, new { accepted = false });
    private static ExecutionReply Receipt(WorkerDeliveryRequest r, bool ack)
    {
        if (!ack) return Reject(503); // do not let Rust clear an ordinary result journal
        if (r.Output is { } o) return new(200, new { requestId = r.RequestId, key = r.Key, reportId = o.ReportId, reportSequence = o.Sequence, accepted = true });
        if (r.Operation == "stopAck") return new(200, new { requestId = r.RequestId, key = r.Key, directiveStateRevision = r.Payload.GetProperty("directiveStateRevision").GetInt64(), accepted = true });
        return new(200, new { requestId = r.RequestId, key = r.Key, accepted = true });
    }
    public async Task<ExecutionReply> ReceiveAsync(WorkerDeliveryRequest request, string token, CancellationToken ct)
    {
        // The API parser is not the only caller; parse again to enforce binding
        // of the typed fields to the exact bytes that will be persisted.
        var envelope = JsonSerializer.SerializeToUtf8Bytes(new { protocol = "qd-local-worker-v1", operation = request.Operation,
            requestId = request.RequestId, payload = request.Payload }, ExecutionWire.Json);
        WorkerDeliveryRequest r;
        try { r = WorkerPrivateProtocol.Parse(envelope); }
        catch (JsonException) { return Reject(400); }
        if (r.WorkerId != request.WorkerId || r.Operation is not ("outputReport" or "result" or "reconciliationRequired" or "stopAck" or "progress") || r.Key is not { } key ||
            !Guid.TryParseExact(key.AttemptId,"D",out var attemptId) || !Guid.TryParseExact(key.ExecutionId,"D",out var executionId) ||
            key.AttemptId != attemptId.ToString("D") || key.ExecutionId != executionId.ToString("D")) return Reject(400);
        var payload = Encoding.UTF8.GetBytes(request.Payload.GetRawText());
        var hash = Convert.ToHexStringLower(SHA256.HashData(payload));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ResearchCoordinatorTransaction.LockAsync(db,ct);
        // Recheck credentials while holding the same authority transaction lock.
        if (token is not { Length: >= 32 and <= 8192 } || !token.All(c => c is >= '!' and <= '~')) return Reject(401);
        var registered = await db.ResearchExecutionWorkers.FromSqlInterpolated($"SELECT * FROM research_execution_workers WHERE id = {r.WorkerId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (registered is null || !registered.Enabled || !CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(registered.TokenSha256),SHA256.HashData(Encoding.ASCII.GetBytes(token)))) return Reject(401);
        var a = await db.ResearchExecutionAttempts.SingleOrDefaultAsync(x => x.Id == attemptId && x.ExecutionId == executionId && x.WorkerId == r.WorkerId,ct);
        if (a is null) return Reject(409);
        var old = await db.ResearchWorkerDeliveries.AsNoTracking().SingleOrDefaultAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId,ct);
        if (old is not null)
        {
            if (old.AttemptId != a.Id || old.FenceGeneration != key.FenceGeneration || old.Operation != r.Operation || old.PayloadSha256 != hash || !old.Payload.AsSpan().SequenceEqual(payload)) return Reject(409);
            return Receipt(r,old.Acknowledged); // exact receipt even after fencing; no mutation
        }
        if (await db.ResearchWorkerClaimReceipts.AnyAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId,ct) ||
            await db.ResearchWorkerRenewalReceipts.AnyAsync(x => x.WorkerId == r.WorkerId && x.RequestId == r.RequestId,ct)) return Reject(409);
        if (a.Quarantined || a.ReleasedAtUtc is not null || a.FenceGeneration != key.FenceGeneration) return Reject(409);
        var e = await db.ResearchExecutions.SingleAsync(x => x.Id == executionId,ct);
        if (e.IsTerminal || e.State is not ("PREPARING" or "RUNNING" or "STOPPING")) return Reject(409);
        if (a.OwnerUserId != e.OwnerUserId) return Reject(409);
        // In a configured dispatch mode, every new delivery (including
        // prelaunch results, output and stop acknowledgements) is tied to
        // the original scoped claim. Exact historical receipt replay above
        // stays read-only. Direct coordinator acceptance tests without a
        // configured assignment mode retain their original path.
        if (options is { Enabled: true })
        {
            if (!options.AllowsProject(e.ProjectId) || options.WorkerId != a.WorkerId) return Reject(409);
            var claim = await db.ResearchWorkerClaimReceipts.AsNoTracking().SingleOrDefaultAsync(x =>
                x.AttemptId == a.Id && x.WorkerId == a.WorkerId, ct);
            if (claim is null || !ResearchAssignmentAcceptance.MatchesReceipt(options, claim)) return Reject(409);
        }
        var now = ResearchCoordinatorTransaction.Now(clock);
        ResearchCoordinatorTransaction.Advance(db,e,a,now,true);
        if (a.Quarantined)
        {
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return Reject(409);
        }
        if (await db.ResearchWorkerDeliveries.AnyAsync(x => x.AttemptId == attemptId && (x.Operation == "result" || x.Operation == "reconciliationRequired"),ct)) return Reject(409);
        if (r.Record is { } rec)
        {
            using var spec = JsonDocument.Parse(e.SpecificationJson);
            var source = spec.RootElement.GetProperty("source");
            var environment = spec.RootElement.GetProperty("environment");
            if (rec.ResearcherId != e.OwnerUserId.ToString("D") || rec.RevisionId != e.RevisionId.ToString("D") ||
                rec.EntryId != e.EntryPointFileId || rec.EntryPath != e.EntryPointPath || rec.SourceDigest != source.GetProperty("archiveDigest").GetString() ||
                rec.EnvironmentDigest != environment.GetProperty("digest").GetString()) return Reject(409);
        }
        var ack = r.Operation != "result";
        string? qecReports = null;
        if (r.Operation == "progress")
        {
            if (r.Payload.GetProperty("phase").GetString() != "Running" || !await ResearchObservedRunSettlement.AcceptStartAsync(db,e,a,r,options,now,ct)) return Reject(409);
        }
        else if (r.Operation == "stopAck")
        {
            if (e.State != "STOPPING" || e.StopReason is null || r.Payload.GetProperty("directiveStateRevision").GetInt64() != e.StateRevision ||
                await db.ResearchWorkerDeliveries.AnyAsync(x => x.AttemptId == attemptId && x.Operation == "stopAck",ct)) return Reject(409);
        }
        else if (r.Output is { } output)
        {
            var rows = db.ResearchWorkerDeliveries.Where(x => x.AttemptId == attemptId && x.OutputSequence != null);
            var last = await rows.MaxAsync(x => x.OutputSequence,ct) ?? 0;
            var total = await rows.SumAsync(x => (long)x.OutputBytes,ct);
            var rawTotal = await db.Database.SqlQuery<long>($"SELECT COALESCE(SUM(octet_length(payload)), 0)::bigint AS \"Value\" FROM research_worker_deliveries WHERE attempt_id = {attemptId} AND output_sequence IS NOT NULL").SingleAsync(ct);
            if (output.Sequence != last + 1 || total + output.Bytes > 3L*WorkerPrivateProtocol.MaxRawOutput || rawTotal + payload.Length > WorkerPrivateProtocol.MaxMessage) return Reject(409);
        }
        else
        {
            if (r.Operation == "result")
            {
                var evidence = WorkerNativeEvidence.Parse(r.Payload);
                var outText = new StringBuilder(); var errText = new StringBuilder();
                var chunks = await db.ResearchWorkerDeliveries.AsNoTracking().Where(x => x.AttemptId == attemptId && x.OutputSequence != null)
                    .OrderBy(x => x.OutputSequence).Select(x => x.Payload).ToListAsync(ct);
                foreach (var chunk in chunks)
                {
                    using var doc = JsonDocument.Parse(chunk);
                    var report = doc.RootElement.GetProperty("report");
                    var text = report.GetProperty("payload").GetProperty("text").GetString();
                    (report.GetProperty("type").GetString() == "STDOUT" ? outText : errText).Append(text);
                }
                if (evidence.GateReleased ? outText.ToString() != evidence.Stdout || errText.ToString() != evidence.Stderr : chunks.Count != 0) return Reject(409);
                if (chunks.Count == 0 && !await db.ResearchWorkerDeliveries.AnyAsync(x => x.AttemptId == attemptId && x.Operation == "progress",ct))
                    qecReports = ResearchNeverAllocatedSettlement.TrySettle(db,e,a,evidence,hash,now);
                if (qecReports is null && evidence.ProcessStartObservation is not null)
                    qecReports = await ResearchObservedRunSettlement.TrySettleAsync(db,e,a,evidence,hash,options,now,ct);
                ack = qecReports is not null;
            }
            // Preserve and fence every terminal candidate lacking sufficient proof.
            if (qecReports is null) { a.Fence(now); e.MarkReconciling(now); ResearchCoordinatorTransaction.StateEvent(db,e); }
        }
        db.ResearchWorkerDeliveries.Add(ResearchWorkerDelivery.Record(r.WorkerId,r.RequestId,attemptId,key.FenceGeneration,r.Operation,hash,payload,now,r.Output?.Sequence,r.Output?.Bytes ?? 0,ack,qecReports));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Receipt(r,ack);
    }
}
