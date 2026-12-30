using Npgsql;
using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public sealed record ArenaForfeit(Guid ForfeiterId, string Reason, long DecidedTicks)
{
    public Guid Winner(Guid first, Guid second) => ForfeiterId == first ? second : ForfeiterId == second ? first : throw new InvalidDataException("Forfeiter is not a competitor.");
}

// Trusted callers only. The market-run lock serializes adjudication with player writes
// and maker updates. A forfeit freezes managed trading, not the native clock or settlement.
public sealed class ArenaForfeitStore(string connectionString, TimeProvider clock)
{
    private readonly ArenaMatchRepository repo = new(connectionString, allowSharedLobby: true);
    public async Task<ArenaForfeit?> ReadAsync(Guid matchId, CancellationToken ct = default)
    {
        await using var c = await repo.OpenAsync(ct);
        return await ReadCoreAsync(c,null,matchId,ct);
    }
    public async Task<ArenaForfeit> SurrenderAsync(Guid matchId, Guid owner, CancellationToken ct = default)
    {
        await using var c = await repo.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using (var timeout = new NpgsqlCommand("SET LOCAL lock_timeout = '4s'",c,tx)) await timeout.ExecuteNonQueryAsync(ct);
        await using (var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))",c,tx))
        { gate.Parameters.AddWithValue("key",$"qd-arena-market-run:{matchId:D}"); await gate.ExecuteNonQueryAsync(ct); }
        var match = (await ArenaMatchRepository.ReadCoreAsync(c,tx,matchId,ct) ?? throw new KeyNotFoundException()).Match;
        if (match.Mode != ArenaMode.PvP || !match.Participants.Any(p=>p.Competitor.Id==owner && p.Competitor.Kind==ArenaCompetitorKind.Human)) throw new KeyNotFoundException();
        var prior = await ReadCoreAsync(c,tx,matchId,ct);
        if (prior is not null) { await tx.CommitAsync(ct); return prior; }
        var result = await RecordCoreAsync(c,tx,match,owner,"Surrender",clock.GetUtcNow(),ct);
        await tx.CommitAsync(ct); return result;
    }
    internal static async Task<ArenaForfeit?> ReadCoreAsync(NpgsqlConnection c,NpgsqlTransaction? tx,Guid matchId,CancellationToken ct)
    {
        await using var q = new NpgsqlCommand("SELECT forfeiter_id,reason,decided_ticks FROM qd_arena.match_forfeits WHERE match_id=@id",c,tx);
        q.Parameters.AddWithValue("id",matchId); await using var r=await q.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new(r.GetGuid(0),r.GetString(1),r.GetInt64(2)) : null;
    }
    // Caller holds market-run lock; first decision wins. Cannot be invoked after the scheduled cutoff.
    internal static async Task<ArenaForfeit> RecordCoreAsync(NpgsqlConnection c,NpgsqlTransaction tx,ArenaMatch match,Guid forfeiter,string reason,DateTimeOffset now,CancellationToken ct)
    {
        if (match.Mode != ArenaMode.PvP || !match.IsTradingWindowOpen(now) || now < match.LastChangedAtUtc ||
            !match.Participants.Any(p=>p.Competitor.Id==forfeiter && p.Competitor.Kind==ArenaCompetitorKind.Human) || reason is not ("Surrender" or "Abandonment"))
            throw new InvalidOperationException("Competition cannot be forfeited in its current state.");
        await using var q = new NpgsqlCommand("INSERT INTO qd_arena.match_forfeits(match_id,forfeiter_id,reason,decided_ticks) VALUES(@id,@owner,@reason,@ticks)",c,tx);
        q.Parameters.AddWithValue("id",match.Id);q.Parameters.AddWithValue("owner",forfeiter);q.Parameters.AddWithValue("reason",reason);q.Parameters.AddWithValue("ticks",now.UtcTicks);
        await q.ExecuteNonQueryAsync(ct);return new(forfeiter,reason,now.UtcTicks);
    }
}
