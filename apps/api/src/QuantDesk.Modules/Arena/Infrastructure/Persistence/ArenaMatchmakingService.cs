using Npgsql;
using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public enum ArenaQueueState { Waiting = 1, Matched = 2, Cancelled = 3 }
public sealed record ArenaQueueTicket(Guid RequestId, Guid UserId, string RulesVersion,
    ArenaQueueState State, Guid? MatchId, DateTimeOffset EnqueuedAtUtc);

/// <summary>Trusted internal, local test-only PvP FIFO queue. No endpoint, worker,
/// funded account, rating or trading authorization. All queue writers cooperate
/// through the transaction-scoped advisory lock; direct SQL is unsupported.</summary>
public sealed class ArenaMatchmakingService
{
    private readonly ArenaMatchRepository _repository;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string,ArenaRules> _rules = new(StringComparer.Ordinal);
    public ArenaMatchmakingService(ArenaMatchRepository repository, TimeProvider clock, IEnumerable<ArenaRules> rules)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var rule in rules)
        {
            ArgumentNullException.ThrowIfNull(rule);
            if (!_rules.TryAdd(rule.Version,rule)) throw new ArgumentException("Duplicate rules version.");
        }
        if (_rules.Count == 0) throw new ArgumentException("Reviewed rules required.");
    }
    private ArenaRules Rule(string version) => version is not null && _rules.TryGetValue(version,out var r)
        ? r : throw new ArgumentException("Unknown rules version.");
    private static void Identity(Guid requestId, Guid userId)
    {
        if (requestId == Guid.Empty || userId == Guid.Empty) throw new ArgumentException("Request and user IDs required.");
    }
    private static async Task LockAsync(NpgsqlConnection c,NpgsqlTransaction tx,CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(6130501)",c,tx);
        await cmd.ExecuteNonQueryAsync(ct);
    }
    private const string Fields = "request_id,user_id,rules_version,state,match_id,enqueued_ticks,starting_cash,warmup_ticks,countdown_ticks,trading_ticks";
    private sealed record Stored(ArenaQueueTicket Ticket, decimal Cash, long Warmup, long Countdown, long Trading);
    private static Stored Map(NpgsqlDataReader r) => new(new ArenaQueueTicket(r.GetGuid(0),r.GetGuid(1),r.GetString(2),
        (ArenaQueueState)r.GetInt32(3),r.IsDBNull(4)?null:r.GetGuid(4),new DateTimeOffset(r.GetInt64(5),TimeSpan.Zero)),
        r.GetDecimal(6),r.GetInt64(7),r.GetInt64(8),r.GetInt64(9));
    private static bool SameRules(Stored s,ArenaRules r) => s.Ticket.RulesVersion==r.Version && s.Cash==r.StartingCash &&
        s.Warmup==r.WarmupDuration.Ticks && s.Countdown==r.CountdownDuration.Ticks && s.Trading==r.TradingDuration.Ticks;
    private static async Task<Stored?> ReadCore(NpgsqlConnection c,NpgsqlTransaction tx,Guid id,CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"SELECT {Fields} FROM qd_arena.matchmaking_tickets WHERE request_id=@id",c,tx);
        cmd.Parameters.AddWithValue("id",id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)?Map(reader):null;
    }
    private static void AddRules(NpgsqlCommand cmd,ArenaRules r)
    {
        cmd.Parameters.AddWithValue("rules",r.Version); cmd.Parameters.AddWithValue("cash",r.StartingCash);
        cmd.Parameters.AddWithValue("warmup",r.WarmupDuration.Ticks); cmd.Parameters.AddWithValue("countdown",r.CountdownDuration.Ticks);
        cmd.Parameters.AddWithValue("trading",r.TradingDuration.Ticks);
    }
    public async Task<ArenaQueueTicket> EnqueueAsync(Guid requestId,Guid userId,string rulesVersion,CancellationToken ct=default)
    {
        Identity(requestId,userId); var rules=Rule(rulesVersion);
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        await LockAsync(c,tx,ct);
        var previous=await ReadCore(c,tx,requestId,ct);
        if(previous is not null)
        {
            if(previous.Ticket.UserId!=userId || !SameRules(previous,rules)) throw new InvalidOperationException("Queue request conflict.");
            await tx.CommitAsync(ct); return previous.Ticket;
        }
        await using(var cmd=new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@user FOR SHARE",c,tx))
        {
            cmd.Parameters.AddWithValue("user",userId);
            if(await cmd.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Active human identity required.");
        }
        await using(var cmd=new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM qd_arena.matchmaking_tickets WHERE user_id=@user AND state=1)
            OR EXISTS(SELECT 1 FROM qd_arena.arena_participants p JOIN qd_arena.arena_matches m ON m.id=p.match_id
                WHERE p.kind=1 AND p.competitor_id=@user AND m.state NOT IN (7,8))
            """,c,tx))
        {
            cmd.Parameters.AddWithValue("user",userId);
            if(await cmd.ExecuteScalarAsync(ct) is true) throw new InvalidOperationException("User already queued or in an unfinished match.");
        }
        var now=_clock.GetUtcNow().ToUniversalTime();
        _=now.Add(rules.WarmupDuration).Add(rules.CountdownDuration).Add(rules.TradingDuration);
        await using(var cmd=new NpgsqlCommand("""
            INSERT INTO qd_arena.matchmaking_tickets(request_id,user_id,rules_version,starting_cash,warmup_ticks,countdown_ticks,trading_ticks,enqueued_ticks)
            VALUES(@id,@user,@rules,@cash,@warmup,@countdown,@trading,@now)
            """,c,tx))
        {
            cmd.Parameters.AddWithValue("id",requestId); cmd.Parameters.AddWithValue("user",userId); cmd.Parameters.AddWithValue("now",now.UtcTicks);
            AddRules(cmd,rules); await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct); return new(requestId,userId,rulesVersion,ArenaQueueState.Waiting,null,now);
    }
    public async Task<ArenaQueueTicket?> ReadAsync(Guid requestId,Guid userId,CancellationToken ct=default)
    {
        Identity(requestId,userId);
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        var s=await ReadCore(c,tx,requestId,ct); await tx.CommitAsync(ct);
        return s is not null && s.Ticket.UserId==userId?s.Ticket:null;
    }
    public async Task<ArenaQueueTicket> CancelAsync(Guid requestId,Guid userId,CancellationToken ct=default)
    {
        Identity(requestId,userId);
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        await LockAsync(c,tx,ct); var s=await ReadCore(c,tx,requestId,ct);
        if(s is null || s.Ticket.UserId!=userId) throw new KeyNotFoundException("Ticket not found.");
        if(s.Ticket.State==ArenaQueueState.Matched) throw new InvalidOperationException("Matched ticket cannot be cancelled; match policy is separate.");
        if(s.Ticket.State==ArenaQueueState.Waiting)
        {
            await using var cmd=new NpgsqlCommand("UPDATE qd_arena.matchmaking_tickets SET state=3 WHERE request_id=@id AND state=1",c,tx);
            cmd.Parameters.AddWithValue("id",requestId); if(await cmd.ExecuteNonQueryAsync(ct)!=1) throw new ArenaConcurrencyException();
        }
        await tx.CommitAsync(ct); return s.Ticket with { State=ArenaQueueState.Cancelled };
    }
    // Explicit single pairing attempt, FIFO by database-issued queue ordinal.
    // Only eligible active humans with exact rules and no unfinished match.
    public async Task<Guid?> TryPairAsync(string rulesVersion,CancellationToken ct=default)
    {
        var rules=Rule(rulesVersion);
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        await LockAsync(c,tx,ct);
        var candidates=new List<Stored>();
        await using(var cmd=new NpgsqlCommand("""
            SELECT q.request_id,q.user_id,q.rules_version,q.state,q.match_id,q.enqueued_ticks,q.starting_cash,q.warmup_ticks,q.countdown_ticks,q.trading_ticks
            FROM qd_arena.matchmaking_tickets q JOIN public.utilisateurs u ON u.id=q.user_id
            WHERE q.state=1 AND u.status='Active' AND q.rules_version=@rules AND q.starting_cash=@cash
            AND q.warmup_ticks=@warmup AND q.countdown_ticks=@countdown AND q.trading_ticks=@trading
            AND NOT EXISTS(SELECT 1 FROM qd_arena.arena_participants p JOIN qd_arena.arena_matches m ON m.id=p.match_id
                WHERE p.kind=1 AND p.competitor_id=q.user_id AND m.state NOT IN (7,8))
            ORDER BY q.ordinal LIMIT 2 FOR SHARE OF u
            """,c,tx))
        {
            AddRules(cmd,rules); await using var reader=await cmd.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct)) candidates.Add(Map(reader));
        }
        if(candidates.Count<2) { await tx.CommitAsync(ct); return null; }
        var now=_clock.GetUtcNow().ToUniversalTime();
        if(candidates.Any(s=>s.Ticket.EnqueuedAtUtc>now)) throw new InvalidOperationException("Server clock regressed.");
        _=now.Add(rules.WarmupDuration).Add(rules.CountdownDuration).Add(rules.TradingDuration);
        var match=new ArenaMatch(Guid.NewGuid(),Guid.NewGuid(),ArenaMode.PvP,rules,now);
        await ArenaMatchRepository.CreateCoreAsync(c,tx,match,ct);
        foreach(var s in candidates) match.Join(ArenaCompetitor.Human(s.Ticket.UserId),now);
        await ArenaMatchRepository.PersistCoreAsync(c,tx,match,0,ct);
        foreach(var s in candidates)
        {
            await using var cmd=new NpgsqlCommand("UPDATE qd_arena.matchmaking_tickets SET state=2,match_id=@match WHERE request_id=@id AND state=1",c,tx);
            cmd.Parameters.AddWithValue("match",match.Id); cmd.Parameters.AddWithValue("id",s.Ticket.RequestId);
            if(await cmd.ExecuteNonQueryAsync(ct)!=1) throw new ArenaConcurrencyException();
        }
        await tx.CommitAsync(ct); return match.Id;
    }
}
