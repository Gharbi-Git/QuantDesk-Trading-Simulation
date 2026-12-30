using Npgsql;
using NpgsqlTypes;
using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public sealed record ArenaMatchSnapshot(ArenaMatch Match, long Version);
public sealed class ArenaConcurrencyException() : InvalidOperationException("Arena match version changed; reload before retrying.") { }

/// <summary>Trusted test-only persistence adapter. No player authorization or account provisioning.
/// All writes must use this adapter; direct SQL writers are not supported.</summary>
public sealed class ArenaMatchRepository
{
    private readonly string _connection;
    private readonly bool _shared;
    public ArenaMatchRepository(string connectionString, bool allowSharedLobby = false)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        _shared = allowSharedLobby && ArenaSharedSchema.IsSharedDatabase(settings);
        if (!_shared && (settings.Database != "quantdesk_test" || settings.Host is not ("localhost" or "127.0.0.1" or "::1")))
            throw new InvalidOperationException("Arena repository requires local quantdesk_test or explicit shared lobby access.");
        _connection = settings.ConnectionString;
    }

    public async Task<ArenaMatchSnapshot?> ReadAsync(Guid id, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        return await ReadCoreAsync(connection, null, id, ct);
    }

    public async Task<ArenaMatchSnapshot> CreateAsync(ArenaMatch match, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (match.State != ArenaMatchState.Waiting || match.Participants.Count != 0 || match.LastChangedAtUtc != match.CreatedAtUtc)
            throw new InvalidOperationException("Only a fresh empty match may be created.");
        await using var connection = await OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        var result = await CreateCoreAsync(connection, tx, match, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    internal static async Task<ArenaMatchSnapshot> CreateCoreAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        ArenaMatch match, CancellationToken ct)
    {
        if (match.State != ArenaMatchState.Waiting || match.Participants.Count != 0 || match.LastChangedAtUtc != match.CreatedAtUtc)
            throw new InvalidOperationException("Only a fresh empty match may be created.");
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO qd_arena.arena_matches(id,session_id,mode,rules_version,starting_cash,warmup_ticks,countdown_ticks,trading_ticks,state,created_ticks,changed_ticks,version)
            VALUES (@id,@session,@mode,@rules,@cash,@warmup,@countdown,@trading,@state,@created,@changed,0)
            """, connection, tx);
        cmd.Parameters.AddWithValue("id", match.Id);
        cmd.Parameters.AddWithValue("session", match.SessionId);
        cmd.Parameters.AddWithValue("mode", (int)match.Mode);
        cmd.Parameters.AddWithValue("rules", match.Rules.Version);
        cmd.Parameters.AddWithValue("cash", match.Rules.StartingCash);
        cmd.Parameters.AddWithValue("warmup", match.Rules.WarmupDuration.Ticks);
        cmd.Parameters.AddWithValue("countdown", match.Rules.CountdownDuration.Ticks);
        cmd.Parameters.AddWithValue("trading", match.Rules.TradingDuration.Ticks);
        cmd.Parameters.AddWithValue("state", (int)match.State);
        cmd.Parameters.AddWithValue("created", match.CreatedAtUtc.UtcTicks);
        cmd.Parameters.AddWithValue("changed", match.LastChangedAtUtc.UtcTicks);
        await cmd.ExecuteNonQueryAsync(ct);
        return new(match, 0);
    }

    // Mutation callback must be synchronous, trusted and free of external effects.
    // A stale version is never automatically retried; uncertain commit requires a reload.
    public async Task<ArenaMatchSnapshot> UpdateAsync(Guid id, long expectedVersion, Action<ArenaMatch> mutate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        await using var connection = await OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        var snapshot = await ReadCoreAsync(connection, tx, id, ct) ?? throw new KeyNotFoundException("Arena match not found.");
        if (snapshot.Version != expectedVersion) throw new ArenaConcurrencyException();
        var match = snapshot.Match;
        if (match.State == ArenaMatchState.Completed) throw new InvalidOperationException("Completed Arena matches are immutable.");
        mutate(match);
        if (match.State == ArenaMatchState.Completed) throw new InvalidOperationException("Completion requires the trusted result service.");
        var result = await PersistCoreAsync(connection, tx, match, expectedVersion, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    // Shared transaction boundary for trusted Arena account provisioning.
    internal static async Task<ArenaMatchSnapshot> PersistCoreAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        ArenaMatch match, long expectedVersion, CancellationToken ct)
    {
        var id = match.Id;
        if (match.FinalizingAtUtc is DateTimeOffset cutoff && cutoff < match.TradingEndsAtUtc!.Value)
        {
            var forfeit = await ArenaForfeitStore.ReadCoreAsync(connection,tx,id,ct);
            if (forfeit is null || forfeit.DecidedTicks > cutoff.UtcTicks || forfeit.DecidedTicks < match.StartedAtUtc!.Value.UtcTicks)
                throw new InvalidOperationException("Early finalization requires durable forfeiture evidence.");
        }
        long next = checked(expectedVersion + 1);
        await using (var cmd = new NpgsqlCommand("""
            UPDATE qd_arena.arena_matches SET state=@state,changed_ticks=@changed,warmup_end_ticks=@warmup,
                countdown_end_ticks=@countdown,started_ticks=@started,trading_end_ticks=@end,
                finalizing_ticks=@finalizing,cancelled_ticks=@cancelled,completed_ticks=@completed,version=@next
            WHERE id=@id AND version=@expected
            """, connection, tx))
        {
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("state", (int)match.State);
            cmd.Parameters.AddWithValue("changed", match.LastChangedAtUtc.UtcTicks);
            AddNullableTicks(cmd, "warmup", match.WarmupEndsAtUtc);
            AddNullableTicks(cmd, "countdown", match.CountdownEndsAtUtc);
            AddNullableTicks(cmd, "started", match.StartedAtUtc);
            AddNullableTicks(cmd, "end", match.TradingEndsAtUtc);
            AddNullableTicks(cmd, "finalizing", match.FinalizingAtUtc);
            AddNullableTicks(cmd, "cancelled", match.CancelledAtUtc);
            AddNullableTicks(cmd, "completed", match.CompletedAtUtc);
            cmd.Parameters.AddWithValue("expected", expectedVersion);
            cmd.Parameters.AddWithValue("next", next);
            if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new ArenaConcurrencyException();
        }
        foreach (var p in match.Participants)
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO qd_arena.arena_participants(match_id,slot,competitor_id,kind,strategy_id,account_id,ready)
                VALUES (@id,@slot,@competitor,@kind,@strategy,@account,@ready)
                ON CONFLICT (match_id,slot) DO UPDATE SET account_id=excluded.account_id,ready=excluded.ready
                WHERE arena_participants.competitor_id=excluded.competitor_id AND arena_participants.kind=excluded.kind
                    AND arena_participants.strategy_id IS NOT DISTINCT FROM excluded.strategy_id
                """, connection, tx);
            cmd.Parameters.AddWithValue("id", id);
            cmd.Parameters.AddWithValue("slot", p.Slot);
            cmd.Parameters.AddWithValue("competitor", p.Competitor.Id);
            cmd.Parameters.AddWithValue("kind", (int)p.Competitor.Kind);
            cmd.Parameters.AddWithValue("strategy", NpgsqlDbType.Uuid, (object?)p.Competitor.StrategyId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("account", NpgsqlDbType.Uuid, (object?)p.TradingAccountId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ready", p.IsReady);
            if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Stored participant identity differs.");
        }
        return new(match, next);
    }

    internal async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new NpgsqlConnection(_connection);
        try
        {
            await connection.OpenAsync(ct);
            if (_shared) await ArenaSharedSchema.VerifyAsync(connection, null, ct);
            await using var cmd = new NpgsqlCommand("SELECT version FROM qd_arena.schema_version WHERE singleton", connection);
            if (await cmd.ExecuteScalarAsync(ct) is not 1) throw new InvalidOperationException("Expected Arena schema version 1.");
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    private static void AddNullableTicks(NpgsqlCommand cmd, string name, DateTimeOffset? time) =>
        cmd.Parameters.AddWithValue(name, NpgsqlDbType.Bigint, (object?)time?.UtcTicks ?? DBNull.Value);
    private static DateTimeOffset At(long ticks) => new(ticks, TimeSpan.Zero);
    private static DateTimeOffset? Time(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : At(r.GetInt64(i));
    private static Guid? Uuid(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);

    // One statement gives a consistent snapshot even with concurrent writers.
    internal static async Task<ArenaMatchSnapshot?> ReadCoreAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT m.session_id,m.mode,m.rules_version,m.starting_cash,m.warmup_ticks,m.countdown_ticks,m.trading_ticks,
                m.state,m.created_ticks,m.changed_ticks,m.warmup_end_ticks,m.countdown_end_ticks,m.started_ticks,
                m.trading_end_ticks,m.finalizing_ticks,m.cancelled_ticks,m.version,
                p.slot,p.competitor_id,p.kind,p.strategy_id,p.account_id,p.ready,m.completed_ticks,mc.completed_ticks
            FROM qd_arena.arena_matches m LEFT JOIN qd_arena.arena_participants p ON p.match_id=m.id
            LEFT JOIN qd_arena.match_completions mc ON mc.match_id=m.id
            WHERE m.id=@id ORDER BY p.slot
            """, connection, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var rules = new ArenaRules(r.GetString(2), r.GetDecimal(3), TimeSpan.FromTicks(r.GetInt64(4)),
            TimeSpan.FromTicks(r.GetInt64(5)), TimeSpan.FromTicks(r.GetInt64(6)));
        var created = At(r.GetInt64(8)); var changed = At(r.GetInt64(9));
        var state = (ArenaMatchState)r.GetInt32(7);
        var warmup = Time(r,10); var countdown = Time(r,11); var started = Time(r,12);
        var end = Time(r,13); var finalizing = Time(r,14); var cancelled = Time(r,15);
        long version = r.GetInt64(16);
        var completed = Time(r,23); var evidence = Time(r,24);
        if (completed != evidence) throw new InvalidOperationException("Missing or conflicting Arena completion evidence.");
        var match = new ArenaMatch(id, r.GetGuid(0), (ArenaMode)r.GetInt32(1), rules, created);
        var participants = new List<(ArenaCompetitor Actor, Guid? Account, bool Ready)>();
        do
        {
            if (r.IsDBNull(17)) continue;
            if (r.GetInt32(17) != participants.Count + 1) throw new InvalidOperationException("Noncontiguous Arena slots.");
            var strategy = Uuid(r,20);
            var actor = (ArenaCompetitorKind)r.GetInt32(19) switch
            {
                ArenaCompetitorKind.Human when strategy is null => ArenaCompetitor.Human(r.GetGuid(18)),
                ArenaCompetitorKind.Bot when strategy.HasValue => ArenaCompetitor.Bot(r.GetGuid(18), strategy.Value),
                _ => throw new InvalidOperationException("Invalid competitor identity.")
            };
            participants.Add((actor, Uuid(r,21), r.GetBoolean(22)));
        } while (await r.ReadAsync(ct));
        // Replay only the retained aggregate state, not a historical event log.
        // Membership timestamps are not separately stored. Reconstruct them at creation,
        // then restore the exact last-change timestamp after checking the lifecycle.
        foreach (var p in participants) match.Join(p.Actor, created);
        foreach (var p in participants) if (p.Account.HasValue) match.AttachTradingAccount(p.Actor.Id, p.Account.Value, created);
        foreach (var p in participants) if (p.Ready) match.MarkReady(p.Actor.Id, created);
        if (warmup.HasValue) match.BeginWarmup(warmup.Value.Subtract(rules.WarmupDuration));
        if (countdown.HasValue) match.BeginCountdown(countdown.Value.Subtract(rules.CountdownDuration));
        if (started.HasValue) match.Start(started.Value);
        await r.DisposeAsync();
        if (finalizing.HasValue)
        {
            if (end is DateTimeOffset scheduled && finalizing.Value < scheduled)
            {
                var forfeit = await ArenaForfeitStore.ReadCoreAsync(connection,tx,id,ct);
                if (forfeit is null || started is null || forfeit.DecidedTicks < started.Value.UtcTicks || forfeit.DecidedTicks > finalizing.Value.UtcTicks ||
                    !match.Participants.Any(p=>p.Competitor.Id==forfeit.ForfeiterId && p.Competitor.Kind==ArenaCompetitorKind.Human))
                    throw new InvalidOperationException("Missing early finalization evidence.");
                match.BeginForfeitFinalization(finalizing.Value);
            }
            else match.BeginFinalization(finalizing.Value);
        }
        if (cancelled.HasValue) match.CancelBeforeStart(cancelled.Value);
        if (completed.HasValue) match.Complete(completed.Value);
        if (match.State != state || match.WarmupEndsAtUtc != warmup || match.CountdownEndsAtUtc != countdown ||
            match.StartedAtUtc != started || match.TradingEndsAtUtc != end || match.FinalizingAtUtc != finalizing ||
            match.CompletedAtUtc != completed || match.CancelledAtUtc != cancelled || changed < match.LastChangedAtUtc ||
            (state is not (ArenaMatchState.Waiting or ArenaMatchState.Ready) && changed != match.LastChangedAtUtc))
            throw new InvalidOperationException("Inconsistent stored Arena lifecycle.");
        match.RestoreLastChangedAtUtc(changed);
        return new(match, version);
    }
}
