using Npgsql;
using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public sealed record ArenaRematchView(string State, bool YourAccepted, bool OpponentAccepted, DateTimeOffset? ExpiresAtUtc, Guid? NextMatchId, ArenaQueueTicket? NextTicket);

public enum ArenaQueueState { Waiting = 1, Matched = 2, Cancelled = 3 }
public sealed record ArenaQueueTicket(Guid RequestId, Guid UserId, string RulesVersion,
    ArenaQueueState State, Guid? MatchId, DateTimeOffset EnqueuedAtUtc, Guid? PrivateRoomCode = null);

/// <summary>Trusted internal, local test-only PvP FIFO queue. No endpoint, worker,
/// funded account, rating or trading authorization. All queue writers cooperate
/// through the transaction-scoped advisory lock; direct SQL is unsupported.</summary>
public sealed partial class ArenaMatchmakingService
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
        (ArenaQueueState)r.GetInt32(3),r.IsDBNull(4)?null:r.GetGuid(4),new DateTimeOffset(r.GetInt64(5),TimeSpan.Zero), r.FieldCount > 10 && !r.IsDBNull(10) ? r.GetGuid(10) : null),
        r.GetDecimal(6),r.GetInt64(7),r.GetInt64(8),r.GetInt64(9));
    private static bool SameRules(Stored s,ArenaRules r) => s.Ticket.RulesVersion==r.Version && s.Cash==r.StartingCash &&
        s.Warmup==r.WarmupDuration.Ticks && s.Countdown==r.CountdownDuration.Ticks && s.Trading==r.TradingDuration.Ticks;
    private static async Task<Stored?> ReadCore(NpgsqlConnection c,NpgsqlTransaction tx,Guid id,CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"SELECT {Fields},(SELECT room_code FROM qd_arena.private_room_tickets p WHERE p.request_id=matchmaking_tickets.request_id) FROM qd_arena.matchmaking_tickets WHERE request_id=@id",c,tx);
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
    public Task<ArenaQueueTicket> EnqueueAsync(Guid requestId,Guid userId,string rulesVersion,CancellationToken ct=default) =>
        EnqueueCoreAsync(requestId,userId,rulesVersion,null,ct);

    public Task<ArenaQueueTicket> CreatePrivateAsync(Guid requestId,Guid userId,string rulesVersion,CancellationToken ct=default) =>
        EnqueueCoreAsync(requestId,userId,rulesVersion,requestId,ct);

    public Task<ArenaQueueTicket> JoinPrivateAsync(Guid requestId,Guid userId,string rulesVersion,Guid code,CancellationToken ct=default)
    {
        if (code==Guid.Empty || code==requestId) throw new ArgumentException("Valid private room code required.");
        return EnqueueCoreAsync(requestId,userId,rulesVersion,code,ct);
    }

    private async Task<ArenaQueueTicket> EnqueueCoreAsync(Guid requestId,Guid userId,string rulesVersion,Guid? code,CancellationToken ct)
    {
        Identity(requestId,userId); var rules=Rule(rulesVersion);
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        await LockAsync(c,tx,ct);
        var previous=await ReadCore(c,tx,requestId,ct);
        if(previous is not null)
        {
            if(previous.Ticket.UserId!=userId || previous.Ticket.PrivateRoomCode!=code || !SameRules(previous,rules)) throw new InvalidOperationException("Queue request conflict.");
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
        Stored? host = null;
        if (code is Guid roomCode && roomCode != requestId)
        {
            host=await ReadCore(c,tx,roomCode,ct);
            if (host is null || host.Ticket.PrivateRoomCode != roomCode || host.Ticket.State != ArenaQueueState.Waiting ||
                host.Ticket.UserId==userId || !SameRules(host,rules) || host.Ticket.EnqueuedAtUtc <= now-SearchWindow || host.Ticket.EnqueuedAtUtc>now)
                throw new KeyNotFoundException("Private room unavailable.");
            await using var check = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@owner FOR SHARE",c,tx);
            check.Parameters.AddWithValue("owner",host.Ticket.UserId);
            if(await check.ExecuteScalarAsync(ct) is not "Active") throw new KeyNotFoundException("Private room unavailable.");
            await using var active = new NpgsqlCommand("""
                SELECT EXISTS(SELECT 1 FROM qd_arena.arena_participants p JOIN qd_arena.arena_matches m ON m.id=p.match_id
                WHERE p.kind=1 AND p.competitor_id=@owner AND m.state NOT IN (7,8))
                """,c,tx);
            active.Parameters.AddWithValue("owner",host.Ticket.UserId);
            if(await active.ExecuteScalarAsync(ct) is true) throw new KeyNotFoundException("Private room unavailable.");
        }
        _=now.Add(rules.WarmupDuration).Add(rules.CountdownDuration).Add(rules.TradingDuration);
        await using(var cmd=new NpgsqlCommand("""
            INSERT INTO qd_arena.matchmaking_tickets(request_id,user_id,rules_version,starting_cash,warmup_ticks,countdown_ticks,trading_ticks,enqueued_ticks)
            VALUES(@id,@user,@rules,@cash,@warmup,@countdown,@trading,@now)
            """,c,tx))
        {
            cmd.Parameters.AddWithValue("id",requestId); cmd.Parameters.AddWithValue("user",userId); cmd.Parameters.AddWithValue("now",now.UtcTicks);
            AddRules(cmd,rules); await cmd.ExecuteNonQueryAsync(ct);
        }
        if(code is Guid privateCode)
        {
            await using var entry=new NpgsqlCommand("INSERT INTO qd_arena.private_room_tickets(request_id,room_code) VALUES(@id,@code)",c,tx);
            entry.Parameters.AddWithValue("id",requestId); entry.Parameters.AddWithValue("code",privateCode);
            await entry.ExecuteNonQueryAsync(ct);
        }
        var ticket=new ArenaQueueTicket(requestId,userId,rulesVersion,ArenaQueueState.Waiting,null,now,code);
        if(host is not null)
        {
            var matchId=await PairCoreAsync(c,tx,rules,new[]{host.Ticket,ticket},now,ct);
            ticket=ticket with {State=ArenaQueueState.Matched,MatchId=matchId};
        }
        await tx.CommitAsync(ct); return ticket;
    }
    public async Task<ArenaQueueTicket?> ReadAsync(Guid requestId,Guid userId,CancellationToken ct=default)
    {
        Identity(requestId,userId);
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        var s=await ReadCore(c,tx,requestId,ct); await tx.CommitAsync(ct);
        return s is not null && s.Ticket.UserId==userId?s.Ticket:null;
    }
    public async Task<ArenaQueueTicket> CancelAsync(Guid requestId,Guid userId,CancellationToken ct=default, bool allowUnfundedMatchCancellation=false)
    {
        Identity(requestId,userId);
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        await LockAsync(c,tx,ct); var s=await ReadCore(c,tx,requestId,ct);
        if(s is null || s.Ticket.UserId!=userId) throw new KeyNotFoundException("Ticket not found.");
        if(s.Ticket.State==ArenaQueueState.Matched)
        {
            if(!allowUnfundedMatchCancellation || s.Ticket.MatchId is not Guid matchId)
                throw new InvalidOperationException("Matched ticket cannot be cancelled; match policy is separate.");
            await using(var gate=new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE",c,tx))
            { gate.Parameters.AddWithValue("id",matchId); await gate.ExecuteScalarAsync(ct); }
            var snapshot=await ArenaMatchRepository.ReadCoreAsync(c,tx,matchId,ct) ?? throw new KeyNotFoundException("Match not found.");
            var match=snapshot.Match;
            if(match.Mode!=ArenaMode.PvP || !match.Participants.Any(p=>p.Competitor.Id==userId && p.Competitor.Kind==ArenaCompetitorKind.Human))
                throw new KeyNotFoundException("Match not found.");
            if(match.State==ArenaMatchState.Cancelled) { await tx.CommitAsync(ct); return s.Ticket; }
            if(match.State!=ArenaMatchState.Waiting || match.Participants.Any(p=>p.IsReady || p.TradingAccountId is not null))
                throw new InvalidOperationException("Only unfunded waiting matches can be left.");
            await using(var guard=new NpgsqlCommand("""
                SELECT EXISTS(SELECT 1 FROM qd_arena.readiness_confirmations WHERE match_id=@id)
                    OR EXISTS(SELECT 1 FROM qd_arena.liquidity_accounts WHERE match_id=@id)
                    OR EXISTS(SELECT 1 FROM qd_arena.market_launches WHERE match_id=@id)
                    OR EXISTS(SELECT 1 FROM qd_arena.dispatch_journals WHERE match_id=@id)
                """,c,tx))
            { guard.Parameters.AddWithValue("id",matchId); if(await guard.ExecuteScalarAsync(ct) is not false) throw new InvalidOperationException("Match preparation already began."); }
            match.CancelBeforeStart(_clock.GetUtcNow().ToUniversalTime());
            await ArenaMatchRepository.PersistCoreAsync(c,tx,match,snapshot.Version,ct);
            await tx.CommitAsync(ct);
            // Both tickets retain the match ID and can observe the terminal match.
            return s.Ticket;
        }
        if(s.Ticket.State==ArenaQueueState.Waiting)
        {
            await using var cmd=new NpgsqlCommand("UPDATE qd_arena.matchmaking_tickets SET state=3 WHERE request_id=@id AND state=1",c,tx);
            cmd.Parameters.AddWithValue("id",requestId); if(await cmd.ExecuteNonQueryAsync(ct)!=1) throw new ArenaConcurrencyException();
        }
        await tx.CommitAsync(ct); return s.Ticket with { State=ArenaQueueState.Cancelled };
    }
    public static readonly TimeSpan SearchWindow = TimeSpan.FromMinutes(10);

    /// <summary>Expire only unfunded queued/paired rooms; never touch an activated match.</summary>
    public async Task<int> ExpireAbandonedAsync(CancellationToken ct = default)
    {
        await using var c = await _repository.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await LockAsync(c, tx, ct);
        var now = _clock.GetUtcNow().ToUniversalTime();
        int expired;
        await using (var q = new NpgsqlCommand("""
            UPDATE qd_arena.matchmaking_tickets SET state=3 WHERE state=1 AND enqueued_ticks<=@cutoff
            """, c, tx))
        {
            q.Parameters.AddWithValue("cutoff", now.UtcTicks - SearchWindow.Ticks);
            expired = await q.ExecuteNonQueryAsync(ct);
        }
        var rooms = new List<Guid>();
        await using (var q = new NpgsqlCommand("""
            SELECT m.id FROM qd_arena.arena_matches m WHERE m.mode=1 AND m.state=1 AND m.created_ticks<=@cutoff
            AND EXISTS(SELECT 1 FROM qd_arena.matchmaking_tickets t WHERE t.match_id=m.id AND t.state=2)
            ORDER BY m.created_ticks,m.id LIMIT 32 FOR UPDATE OF m SKIP LOCKED
            """, c, tx))
        {
            q.Parameters.AddWithValue("cutoff", now.UtcTicks - QuantDesk.Modules.Arena.Application.ArenaPvpReadinessPolicy.ConfirmationWindow.Ticks);
            await using var rd = await q.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) rooms.Add(rd.GetGuid(0));
        }
        foreach (var id in rooms)
        {
            var snapshot = await ArenaMatchRepository.ReadCoreAsync(c,tx,id,ct) ?? throw new InvalidOperationException("Expired room missing.");
            var match = snapshot.Match;
            if (match.Participants.Any(p => p.IsReady || p.TradingAccountId is not null)) continue;
            await using var guard = new NpgsqlCommand("""
                SELECT EXISTS(SELECT 1 FROM qd_arena.readiness_confirmations WHERE match_id=@id)
                    OR EXISTS(SELECT 1 FROM qd_arena.liquidity_accounts WHERE match_id=@id)
                    OR EXISTS(SELECT 1 FROM qd_arena.market_launches WHERE match_id=@id)
                    OR EXISTS(SELECT 1 FROM qd_arena.dispatch_journals WHERE match_id=@id)
                """,c,tx);
            guard.Parameters.AddWithValue("id",id);
            if (await guard.ExecuteScalarAsync(ct) is not false) continue;
            match.CancelBeforeStart(now);
            await ArenaMatchRepository.PersistCoreAsync(c,tx,match,snapshot.Version,ct);
            expired++;
        }
        await tx.CommitAsync(ct);
        return expired;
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
            WHERE q.state=1 AND u.status='Active' AND q.enqueued_ticks>@cutoff AND q.rules_version=@rules AND q.starting_cash=@cash
            AND q.warmup_ticks=@warmup AND q.countdown_ticks=@countdown AND q.trading_ticks=@trading
            AND NOT EXISTS(SELECT 1 FROM qd_arena.private_room_tickets i WHERE i.request_id=q.request_id)
            AND NOT EXISTS(SELECT 1 FROM qd_arena.arena_participants p JOIN qd_arena.arena_matches m ON m.id=p.match_id
                WHERE p.kind=1 AND p.competitor_id=q.user_id AND m.state NOT IN (7,8))
            ORDER BY q.ordinal LIMIT 2 FOR SHARE OF u
            """,c,tx))
        {
            AddRules(cmd,rules); cmd.Parameters.AddWithValue("cutoff",_clock.GetUtcNow().UtcTicks-SearchWindow.Ticks); await using var reader=await cmd.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct)) candidates.Add(Map(reader));
        }
        if(candidates.Count<2) { await tx.CommitAsync(ct); return null; }
        var now=_clock.GetUtcNow().ToUniversalTime();
        if(candidates.Any(s=>s.Ticket.EnqueuedAtUtc>now)) throw new InvalidOperationException("Server clock regressed.");
        _=now.Add(rules.WarmupDuration).Add(rules.CountdownDuration).Add(rules.TradingDuration);
        var id=await PairCoreAsync(c,tx,rules,candidates.Select(s=>s.Ticket).ToArray(),now,ct);
        await tx.CommitAsync(ct); return id;
    }

    // Consent is scoped to the exact previous completed duel; never match strangers,
    // never fund automatically. The global queue gate covers both acceptance and pairing.
    public async Task<ArenaRematchView> RematchAsync(Guid matchId, Guid owner, bool? accept, CancellationToken ct=default)
    {
        Identity(matchId,owner);
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        await LockAsync(c,tx,ct);
        var prior=(await ArenaMatchRepository.ReadCoreAsync(c,tx,matchId,ct))?.Match;
        if(prior is null || prior.Mode!=ArenaMode.PvP || prior.State!=ArenaMatchState.Completed || prior.Participants.Count!=2 ||
            prior.Participants.Any(p=>p.Competitor.Kind!=ArenaCompetitorKind.Human) || !prior.Participants.Any(p=>p.Competitor.Id==owner)) throw new KeyNotFoundException();
        var players=prior.Participants.OrderBy(p=>p.Slot).Select(p=>p.Competitor.Id).ToArray();
        var mine=players[0]==owner;
        var now=_clock.GetUtcNow().ToUniversalTime();
        if(now<prior.CompletedAtUtc!.Value) throw new InvalidOperationException("Rematch clock regressed.");
        long? expires=null; bool first=false,second=false,declined=false; Guid? next=null;
        await using(var read=new NpgsqlCommand("SELECT expires_ticks,first_accepted,second_accepted,declined,next_match_id FROM qd_arena.rematch_intents WHERE source_match_id=@id",c,tx))
        {
            read.Parameters.AddWithValue("id",matchId); await using var r=await read.ExecuteReaderAsync(ct);
            if(await r.ReadAsync(ct)) { expires=r.GetInt64(0);first=r.GetBoolean(1);second=r.GetBoolean(2);declined=r.GetBoolean(3);next=r.IsDBNull(4)?null:r.GetGuid(4); }
        }
        // One invitation per completed duel. Expired/declined invitations cannot be
        // silently restarted, and a committed pair is immutable on every retry.
        if(accept.HasValue && next is null && !declined && (expires is null || expires>now.UtcTicks))
        {
            var rules=Rule(prior.Rules.Version);
            if(rules.StartingCash!=prior.Rules.StartingCash || rules.TradingDuration!=prior.Rules.TradingDuration || rules.WarmupDuration!=prior.Rules.WarmupDuration || rules.CountdownDuration!=prior.Rules.CountdownDuration)
                throw new InvalidOperationException("Original rematch rules unavailable.");
            if(accept.Value)
            {
                // Both humans must still be eligible when consenting. Check again
                // atomically with pairing; no reservation of a future queue slot.
                foreach(var p in players.OrderBy(x=>x))
                {
                    await using var status=new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@owner FOR SHARE",c,tx);
                    status.Parameters.AddWithValue("owner",p);
                    if(await status.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Player unavailable for rematch.");
                    await using var available=new NpgsqlCommand("""
                        SELECT NOT EXISTS(SELECT 1 FROM qd_arena.matchmaking_tickets WHERE user_id=@owner AND state=1)
                        AND NOT EXISTS(SELECT 1 FROM qd_arena.arena_participants p JOIN qd_arena.arena_matches m ON m.id=p.match_id
                            WHERE p.competitor_id=@owner AND p.kind=1 AND m.state NOT IN (7,8))
                        """,c,tx);
                    available.Parameters.AddWithValue("owner",p);
                    if(await available.ExecuteScalarAsync(ct) is not true) throw new InvalidOperationException("Player already queued or in another match.");
                }
                if(mine)first=true;else second=true;
            }
            else declined=true;
            expires??=now.AddMinutes(2).UtcTicks;
            if(first && second && !declined)
            {
                var ids=new[]{Guid.NewGuid(),Guid.NewGuid()};
                var tickets=new List<ArenaQueueTicket>();
                for(var i=0;i<2;i++)
                {
                    await using(var insert=new NpgsqlCommand("""
                        INSERT INTO qd_arena.matchmaking_tickets(request_id,user_id,rules_version,starting_cash,warmup_ticks,countdown_ticks,trading_ticks,enqueued_ticks)
                        VALUES(@id,@owner,@rules,@cash,@warmup,@countdown,@trading,@now)
                        """,c,tx))
                    { insert.Parameters.AddWithValue("id",ids[i]);insert.Parameters.AddWithValue("owner",players[i]);insert.Parameters.AddWithValue("now",now.UtcTicks);AddRules(insert,rules);await insert.ExecuteNonQueryAsync(ct); }
                    await using(var code=new NpgsqlCommand("INSERT INTO qd_arena.private_room_tickets(request_id,room_code) VALUES(@id,@code)",c,tx))
                    { code.Parameters.AddWithValue("id",ids[i]);code.Parameters.AddWithValue("code",ids[0]);await code.ExecuteNonQueryAsync(ct); }
                    tickets.Add(new(ids[i],players[i],rules.Version,ArenaQueueState.Waiting,null,now,ids[0]));
                }
                next=await PairCoreAsync(c,tx,rules,tickets,now,ct);
            }
            await using var save=new NpgsqlCommand("""
                INSERT INTO qd_arena.rematch_intents(source_match_id,expires_ticks,first_accepted,second_accepted,declined,next_match_id)
                VALUES(@id,@expires,@first,@second,@declined,@next)
                ON CONFLICT(source_match_id) DO UPDATE SET first_accepted=excluded.first_accepted,second_accepted=excluded.second_accepted,
                    declined=excluded.declined,next_match_id=excluded.next_match_id
                """,c,tx);
            save.Parameters.AddWithValue("id",matchId);save.Parameters.AddWithValue("expires",expires.Value);
            save.Parameters.AddWithValue("first",first);save.Parameters.AddWithValue("second",second);save.Parameters.AddWithValue("declined",declined);
            save.Parameters.AddWithValue("next",NpgsqlTypes.NpgsqlDbType.Uuid,(object?)next??DBNull.Value);await save.ExecuteNonQueryAsync(ct);
        }
        ArenaQueueTicket? nextTicket=null;
        if(next is Guid pair)
        {
            await using var q=new NpgsqlCommand("""
                SELECT q.request_id FROM qd_arena.matchmaking_tickets q JOIN qd_arena.arena_matches m ON m.id=q.match_id
                WHERE q.match_id=@pair AND q.user_id=@owner AND q.state=2 AND m.state NOT IN (7,8)
                """,c,tx);
            q.Parameters.AddWithValue("pair",pair);q.Parameters.AddWithValue("owner",owner);
            if(await q.ExecuteScalarAsync(ct) is Guid id) nextTicket=(await ReadCore(c,tx,id,ct))?.Ticket;
        }
        var state=next.HasValue?"Created":declined?"Declined":expires is null?"Available":expires<=now.UtcTicks?"Expired":"Pending";
        await tx.CommitAsync(ct);
        return new(state,mine?first:second,mine?second:first,expires is long ticks?new DateTimeOffset(ticks,TimeSpan.Zero):null,next,nextTicket);
    }

    private static async Task<Guid> PairCoreAsync(NpgsqlConnection c,NpgsqlTransaction tx,ArenaRules rules,
        IReadOnlyList<ArenaQueueTicket> candidates, DateTimeOffset now,CancellationToken ct)
    {
        var match=new ArenaMatch(Guid.NewGuid(),Guid.NewGuid(),ArenaMode.PvP,rules,now);
        await ArenaMatchRepository.CreateCoreAsync(c,tx,match,ct);
        foreach(var s in candidates) match.Join(ArenaCompetitor.Human(s.UserId),now);
        await ArenaMatchRepository.PersistCoreAsync(c,tx,match,0,ct);
        foreach(var s in candidates)
        {
            await using var cmd=new NpgsqlCommand("UPDATE qd_arena.matchmaking_tickets SET state=2,match_id=@match WHERE request_id=@id AND state=1",c,tx);
            cmd.Parameters.AddWithValue("match",match.Id); cmd.Parameters.AddWithValue("id",s.RequestId);
            if(await cmd.ExecuteNonQueryAsync(ct)!=1) throw new ArenaConcurrencyException();
        }
        return match.Id;
    }
}
