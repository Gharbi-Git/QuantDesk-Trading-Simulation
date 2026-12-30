using Npgsql;
using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public sealed record ArenaRoomPlayer(int Slot, bool IsYou, string DisplayName, bool Ready);
public sealed record ArenaRoomView(Guid MatchId, long Version, IReadOnlyList<ArenaRoomPlayer> Participants, long FirstVersion = 0, long SecondVersion = 0, long MatchVersion = 0);

/// <summary>Reversible room intent only. Never funds accounts, confirms financial readiness or starts an exchange.</summary>
public sealed class ArenaRoomService(ArenaMatchRepository repository)
{
    public async Task<ArenaQueueTicket?> ActiveTicketAsync(Guid owner, CancellationToken ct = default)
    {
        await using var c = await repository.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT q.request_id,q.rules_version,q.state,q.match_id,q.enqueued_ticks,(SELECT room_code FROM qd_arena.private_room_tickets i WHERE i.request_id=q.request_id)
            FROM qd_arena.matchmaking_tickets q LEFT JOIN qd_arena.arena_matches m ON m.id=q.match_id
            WHERE q.user_id=@owner AND (q.state=1 OR (q.state=2 AND m.state NOT IN (7,8)))
            ORDER BY q.ordinal DESC LIMIT 2
            """, c);
        cmd.Parameters.AddWithValue("owner", owner);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        if (!await rd.ReadAsync(ct)) return null;
        var result = new ArenaQueueTicket(rd.GetGuid(0), owner, rd.GetString(1), (ArenaQueueState)rd.GetInt32(2),
            rd.IsDBNull(3) ? null : rd.GetGuid(3), new DateTimeOffset(rd.GetInt64(4), TimeSpan.Zero),rd.IsDBNull(5)?null:rd.GetGuid(5));
        if (await rd.ReadAsync(ct)) throw new InvalidOperationException("Multiple active Arena tickets.");
        return result;
    }

    public Task<ArenaRoomView?> ReadAsync(Guid match, Guid owner, CancellationToken ct = default) =>
        ExecuteAsync(match, owner, null, 0, ct);
    public Task<ArenaRoomView?> SetAsync(Guid match, Guid owner, bool ready, long expectedVersion, CancellationToken ct = default) =>
        ExecuteAsync(match, owner, ready, expectedVersion, ct);

    private async Task<ArenaRoomView?> ExecuteAsync(Guid match, Guid owner, bool? desired, long expectedVersion, CancellationToken ct)
    {
        await using var c = await repository.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        // Same match lock as unfunded cancellation; membership and lifecycle are checked under the lock.
        await using (var gate = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE", c, tx))
        {
            gate.Parameters.AddWithValue("id", match);
            if (await gate.ExecuteScalarAsync(ct) is null) return null;
        }
        var snapshot = await ArenaMatchRepository.ReadCoreAsync(c, tx, match, ct);
        if (snapshot is null || snapshot.Match.Mode != ArenaMode.PvP || snapshot.Match.Participants.Count != 2 ||
            snapshot.Match.Participants.Any(p => p.Competitor.Kind != ArenaCompetitorKind.Human)) return null;
        var mine = snapshot.Match.Participants.SingleOrDefault(p => p.Competitor.Id == owner);
        if (mine is null) return null;
        if (snapshot.Match.State != ArenaMatchState.Waiting || snapshot.Match.Participants.Any(p => p.IsReady || p.TradingAccountId is not null))
        {
            if (desired.HasValue) throw new InvalidOperationException("Room is no longer editable.");
            return null;
        }
        bool first = false, second = false; long v1 = 0, v2 = 0;
        await using (var cmd = new NpgsqlCommand("SELECT first_ready,second_ready,first_version,second_version FROM qd_arena.room_intents WHERE match_id=@id", c, tx))
        {
            cmd.Parameters.AddWithValue("id", match);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct)) { first=rd.GetBoolean(0); second=rd.GetBoolean(1); v1=rd.GetInt64(2); v2=rd.GetInt64(3); }
        }
        var slot1 = mine.Slot == 1;
        if (desired is bool value && value != (slot1 ? first : second))
        {
            if (expectedVersion != (slot1 ? v1 : v2)) throw new ArenaConcurrencyException();
            await using (var user = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@owner FOR SHARE", c, tx))
            {
                user.Parameters.AddWithValue("owner", owner);
                if (await user.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Active player required.");
            }
            if (slot1) { first=value; v1=checked(v1+1); } else { second=value; v2=checked(v2+1); }
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO qd_arena.room_intents(match_id,first_ready,second_ready,first_version,second_version)
                VALUES(@id,@a,@b,@v1,@v2) ON CONFLICT(match_id) DO UPDATE SET
                first_ready=excluded.first_ready,second_ready=excluded.second_ready,
                first_version=excluded.first_version,second_version=excluded.second_version
                """, c, tx);
            cmd.Parameters.AddWithValue("id",match); cmd.Parameters.AddWithValue("a",first); cmd.Parameters.AddWithValue("b",second);
            cmd.Parameters.AddWithValue("v1",v1); cmd.Parameters.AddWithValue("v2",v2);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        var players = new List<ArenaRoomPlayer>();
        foreach (var p in snapshot.Match.Participants)
        {
            // Public game nickname only; never expose emails, login IDs or account IDs.
            await using var cmd = new NpgsqlCommand("SELECT pseudo_public FROM public.profils_joueurs WHERE utilisateur_id=@id", c, tx);
            cmd.Parameters.AddWithValue("id",p.Competitor.Id);
            var name = await cmd.ExecuteScalarAsync(ct) as string;
            players.Add(new(p.Slot,p.Slot==mine.Slot,string.IsNullOrWhiteSpace(name) ? $"Player {p.Slot}" : name,p.Slot==1?first:second));
        }
        await tx.CommitAsync(ct);
        return new(match,slot1?v1:v2,players,v1,v2,snapshot.Version);
    }
}
