using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;

internal static class ArenaMatchmakingSmoke
{
    public static async Task RunAsync(string cs)
    {
        var options=new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs).Options;
        var users=Enumerable.Range(0,6).Select(_=>new Utilisateur { KeycloakSubject=$"arena-queue-test-{Guid.NewGuid():N}",Username=$"arena-{Guid.NewGuid():N}" }).ToArray();
        users[5].Suspendre(); var ids=users.Select(u=>u.Id).ToArray();
        var repo=new ArenaMatchRepository(cs);
        var rules=new ArenaRules("queue-review-v1",10000m,TimeSpan.Zero,TimeSpan.FromSeconds(5),TimeSpan.FromMinutes(10));
        var other=new ArenaRules("queue-review-v2",20000m,TimeSpan.Zero,TimeSpan.FromSeconds(5),TimeSpan.FromMinutes(10));
        ArenaMatchmakingService Service()=>new(new ArenaMatchRepository(cs),TimeProvider.System,new[]{rules,other});
        var q=Service(); bool seeded=false;
        try
        {
            await using(var db=new QuantDeskDbContext(options)) { db.Utilisateurs.AddRange(users); await db.SaveChangesAsync(); seeded=true; }
            var a=await q.EnqueueAsync(Guid.NewGuid(),ids[0],rules.Version);
            Require(await q.EnqueueAsync(a.RequestId,ids[0],rules.Version)==a,"Enqueue retry.");
            Require(await q.ReadAsync(a.RequestId,ids[1]) is null,"Foreign ticket hidden.");
            await Expect<InvalidOperationException>(()=>q.EnqueueAsync(a.RequestId,ids[1],rules.Version));
            await Expect<InvalidOperationException>(()=>q.EnqueueAsync(Guid.NewGuid(),ids[0],other.Version));
            await Expect<InvalidOperationException>(()=>q.EnqueueAsync(Guid.NewGuid(),ids[5],rules.Version));
            var incompatible=await q.EnqueueAsync(Guid.NewGuid(),ids[1],other.Version);
            Require(await q.TryPairAsync(rules.Version) is null,"Incompatible rules must not pair.");
            var cancelled=await q.CancelAsync(incompatible.RequestId,ids[1]);
            Require(cancelled.State==ArenaQueueState.Cancelled && await q.CancelAsync(incompatible.RequestId,ids[1])==cancelled,"Cancel retry.");
            var b=await q.EnqueueAsync(Guid.NewGuid(),ids[2],rules.Version);
            var c=await q.EnqueueAsync(Guid.NewGuid(),ids[3],rules.Version);
            // Three waiting users, two simultaneous workers: one match only, oldest two win.
            var pair=await Task.WhenAll(q.TryPairAsync(rules.Version),Service().TryPairAsync(rules.Version));
            Require(pair.Count(x=>x.HasValue)==1,"Exactly one pair.");
            var matchId=pair.Single(x=>x.HasValue)!.Value;
            var saved=(await repo.ReadAsync(matchId))!;
            Require(saved.Version==1 && saved.Match.State==ArenaMatchState.Waiting && saved.Match.Mode==ArenaMode.PvP &&
                saved.Match.Participants.Select(p=>p.Competitor.Id).SequenceEqual(new[]{ids[0],ids[2]}) &&
                saved.Match.Participants.All(p=>p.TradingAccountId is null && !p.IsReady),"FIFO, no activation.");
            Require((await q.ReadAsync(a.RequestId,ids[0]))?.MatchId==matchId && (await q.ReadAsync(b.RequestId,ids[2]))?.MatchId==matchId &&
                (await q.ReadAsync(c.RequestId,ids[3]))?.State==ArenaQueueState.Waiting,"Atomic ticket assignment.");
            Require((await q.EnqueueAsync(a.RequestId,ids[0],rules.Version)).MatchId==matchId,"Matched retry.");
            await Expect<InvalidOperationException>(()=>q.CancelAsync(a.RequestId,ids[0]));
            await Expect<InvalidOperationException>(()=>q.EnqueueAsync(Guid.NewGuid(),ids[0],rules.Version));
            // Late failure when marking the second ticket: no match or partial ticket assignment may survive.
            var d=await q.EnqueueAsync(Guid.NewGuid(),ids[4],rules.Version);
            await using(var conn=new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd=new NpgsqlCommand($"""
                    CREATE FUNCTION qd_arena.reject_test_pair() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN IF NEW.request_id='{d.RequestId:D}'::uuid AND NEW.state=2 THEN
                      RAISE EXCEPTION 'injected pairing failure' USING ERRCODE='23514';
                    END IF; RETURN NEW; END; $$;
                    CREATE TRIGGER reject_test_pair BEFORE UPDATE ON qd_arena.matchmaking_tickets
                    FOR EACH ROW EXECUTE FUNCTION qd_arena.reject_test_pair();
                    """,conn);
                await cmd.ExecuteNonQueryAsync();
            }
            try { await q.TryPairAsync(rules.Version); throw new Exception("Expected pairing failure."); }
            catch(PostgresException e) when(e.SqlState=="23514" && e.MessageText=="injected pairing failure") { }
            Require((await q.ReadAsync(c.RequestId,ids[3]))?.State==ArenaQueueState.Waiting && (await q.ReadAsync(d.RequestId,ids[4]))?.State==ArenaQueueState.Waiting,"Pair rollback.");
            await using(var conn=new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using(var cmd=new NpgsqlCommand("SELECT count(*) FROM qd_arena.arena_participants WHERE competitor_id=ANY(@ids)",conn))
                { cmd.Parameters.AddWithValue("ids",new[]{ids[3],ids[4]}); Require(await cmd.ExecuteScalarAsync() is 0L,"No orphan match participants."); }
                await using var drop=new NpgsqlCommand("DROP TRIGGER reject_test_pair ON qd_arena.matchmaking_tickets; DROP FUNCTION qd_arena.reject_test_pair()",conn);
                await drop.ExecuteNonQueryAsync();
            }
            Require(await q.TryPairAsync(rules.Version) is not null,"Successful retry after rollback.");
            await using(var db=new QuantDeskDbContext(options))
                Require(!await db.ComptesTrading.AnyAsync(a=>ids.Contains(a.OwnerUserId)),"Queue must not fund accounts.");
            Console.WriteLine("PASS: persistent FIFO PvP queue, rules compatibility, owner fencing, cancel/retry, concurrent pairing, atomic rollback, no funding or activation");
        }
        finally
        {
            if(seeded)
            {
                await using var conn=new NpgsqlConnection(cs); await conn.OpenAsync();
                await using var cmd=new NpgsqlCommand("DELETE FROM public.utilisateurs WHERE id=ANY(@ids)",conn);
                cmd.Parameters.AddWithValue("ids",ids); await cmd.ExecuteNonQueryAsync();
            }
        }
        Console.WriteLine("M13 ARENA MATCHMAKING SMOKE PASSED - FIXTURE USERS REMOVED");
    }
    private static void Require(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
    private static async Task Expect<T>(Func<Task> call) where T:Exception
    { try { await call(); } catch(T) { return; } throw new InvalidOperationException("Expected "+typeof(T).Name); }
}
