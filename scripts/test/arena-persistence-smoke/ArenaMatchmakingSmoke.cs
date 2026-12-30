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
            await Expect<KeyNotFoundException>(()=>q.CancelAsync(a.RequestId,ids[1],allowUnfundedMatchCancellation:true));
            var room = new ArenaRoomService(repo);
            Require((await room.ActiveTicketAsync(ids[0]))?.MatchId==matchId,"Active ticket recovery.");
            Require(await room.ReadAsync(matchId,ids[1]) is null && await room.SetAsync(matchId,ids[1],true,0) is null,"Foreign room hidden.");
            var initialRoom=(await room.ReadAsync(matchId,ids[0]))!;
            Require(initialRoom.Version==0 && initialRoom.Participants.All(p=>!p.Ready),"Initial room not ready.");
            await Task.WhenAll(room.SetAsync(matchId,ids[0],true,0),room.SetAsync(matchId,ids[2],true,0));
            var both=(await room.ReadAsync(matchId,ids[0]))!;
            Require(both.Version==1 && both.Participants.All(p=>p.Ready),"Independent concurrent player readiness.");
            Require((await room.SetAsync(matchId,ids[0],true,0))?.Version==1,"Ready retry idempotent.");
            await Expect<ArenaConcurrencyException>(()=>room.SetAsync(matchId,ids[0],false,0));
            var unready=(await room.SetAsync(matchId,ids[0],false,1))!;
            Require(unready.Version==2 && !unready.Participants.Single(p=>p.IsYou).Ready && unready.Participants.Single(p=>!p.IsYou).Ready,"Reversible own readiness.");
            Require((await repo.ReadAsync(matchId))!.Match.Participants.All(p=>!p.IsReady && p.TradingAccountId is null),"Room intent never funds or starts.");
            var left=await q.CancelAsync(a.RequestId,ids[0],allowUnfundedMatchCancellation:true);
            Require(await room.ActiveTicketAsync(ids[0]) is null && await room.ReadAsync(matchId,ids[2]) is null,"Cancelled room terminal.");
            await Expect<InvalidOperationException>(()=>room.SetAsync(matchId,ids[2],false,1));
            Console.WriteLine("PASS: room recovery, foreign owner rejection, concurrent ready, reversible intent, stale retry and terminal fencing");
            Require(left.MatchId==matchId && left.State==ArenaQueueState.Matched &&
                (await repo.ReadAsync(matchId))?.Match.State==ArenaMatchState.Cancelled,"Unfunded leave retains terminal match reference.");
            Require(await q.CancelAsync(b.RequestId,ids[2],allowUnfundedMatchCancellation:true)==(await q.ReadAsync(b.RequestId,ids[2])),"Other participant can retry leave.");
            var again=await q.EnqueueAsync(Guid.NewGuid(),ids[0],rules.Version);
            Require(again.State==ArenaQueueState.Waiting,"Leave frees participant for next queue.");
            await using(var db=new QuantDeskDbContext(options))
                Require(!await db.ComptesTrading.AnyAsync(a=>ids.Contains(a.OwnerUserId)),"Queue must not fund accounts.");
            Console.WriteLine("PASS: shared lobby unfunded match leave, foreign owner rejection, retry and requeue");
            Console.WriteLine("PASS: persistent FIFO PvP queue, rules compatibility, owner fencing, cancel/retry, concurrent pairing, atomic rollback, no funding or activation");
            await q.CancelAsync(again.RequestId,ids[0]);
            var host = await q.CreatePrivateAsync(Guid.NewGuid(),ids[0],rules.Version);
            Require(host.PrivateRoomCode==host.RequestId && await q.CreatePrivateAsync(host.RequestId,ids[0],rules.Version)==host,"Private host retry.");
            var publicTicket=await q.EnqueueAsync(Guid.NewGuid(),ids[2],rules.Version);
            Require(await q.TryPairAsync(rules.Version) is null,"Private host never joins public queue.");
            await q.CancelAsync(publicTicket.RequestId,ids[2]);
            await Expect<InvalidOperationException>(()=>q.EnqueueAsync(host.RequestId,ids[0],rules.Version));
            await Expect<KeyNotFoundException>(()=>q.JoinPrivateAsync(Guid.NewGuid(),ids[1],rules.Version,Guid.NewGuid()));
            var guest1=Guid.NewGuid(); var guest2=Guid.NewGuid();
            async Task<ArenaQueueTicket?> Join(Guid request, Guid user)
            {
                try { return await Service().JoinPrivateAsync(request,user,rules.Version,host.RequestId); }
                catch(KeyNotFoundException) { return null; }
            }
            var guests=await Task.WhenAll(Join(guest1,ids[1]),Join(guest2,ids[2]));
            Require(guests.Count(x=>x is not null)==1,"One private invite redemption wins.");
            var guest=guests.Single(x=>x is not null)!;
            var privateMatch=guest.MatchId!.Value;
            Require((await q.ReadAsync(host.RequestId,ids[0]))?.MatchId==privateMatch && guest.State==ArenaQueueState.Matched,
                "Private pairing atomic.");
            Require(await q.JoinPrivateAsync(guest.RequestId,guest.UserId,rules.Version,host.RequestId)==guest,"Lost reply private join retry.");
            Require(await q.ReadAsync(host.RequestId,guest.UserId) is null,"Foreign private ticket hidden.");
            var privateRoom=(await repo.ReadAsync(privateMatch))!;
            Require(privateRoom.Match.Participants.Select(p=>p.Competitor.Id).SequenceEqual(new[]{ids[0],guest.UserId}),"Private opponent exact.");
            var idle = ids[1]==guest.UserId?ids[2]:ids[1];
            var idleTicket=await q.CreatePrivateAsync(Guid.NewGuid(),idle,rules.Version);
            var future=new ArenaMatchmakingService(repo,new FixedClock(DateTimeOffset.UtcNow.AddMinutes(11)),new[]{rules,other});
            Require(await future.ExpireAbandonedAsync()>=2,"Expired search and room swept.");
            Require((await q.ReadAsync(idleTicket.RequestId,idle))?.State==ArenaQueueState.Cancelled &&
                (await repo.ReadAsync(privateMatch))?.Match.State==ArenaMatchState.Cancelled && await room.ActiveTicketAsync(guest.UserId) is null,
                "Timeout frees both room participants without funding.");
            Require(await future.ExpireAbandonedAsync()==0,"Expiration retry idempotent.");
            await using(var db=new QuantDeskDbContext(options))
                Require(!await db.ComptesTrading.AnyAsync(a=>ids.Contains(a.OwnerUserId)),"Private and timeout paths never fund accounts.");
            Console.WriteLine("PASS: private invite isolation, competing joins, exact retry, owner privacy and automatic unfunded expiry");
            var presets = QuantDesk.Modules.Arena.Application.ArenaPrivateRules.Catalog();
            var custom = presets.Single(p=>p.StartingCash==25000m && p.TradingDuration==TimeSpan.FromMinutes(15));
            var reviewed = new ArenaMatchmakingService(repo, TimeProvider.System, presets);
            var customHost = await reviewed.CreatePrivateAsync(Guid.NewGuid(),ids[0],custom.Version);
            await Expect<KeyNotFoundException>(()=>reviewed.JoinPrivateAsync(Guid.NewGuid(),guest.UserId,QuantDesk.Modules.Arena.Application.ArenaPrivateRules.DefaultVersion,customHost.RequestId));
            var customGuestId = Guid.NewGuid();
            var customGuest = await reviewed.JoinPrivateAsync(customGuestId,guest.UserId,custom.Version,customHost.RequestId);
            var customMatch = (await repo.ReadAsync(customGuest.MatchId!.Value))!.Match;
            Require(customMatch.Rules.Version==custom.Version && customMatch.Rules.StartingCash==25000m && customMatch.Rules.TradingDuration==TimeSpan.FromMinutes(15) && customMatch.Participants.All(p=>p.TradingAccountId is null),"Private preset persisted without funding.");
            Require(await reviewed.JoinPrivateAsync(customGuestId,guest.UserId,custom.Version,customHost.RequestId)==customGuest,"Custom invite retry.");
            Require((await room.ActiveTicketAsync(guest.UserId))?.RulesVersion==custom.Version,"Custom active recovery.");
            await reviewed.CancelAsync(customHost.RequestId,ids[0],allowUnfundedMatchCancellation:true);
            Console.WriteLine("PASS: reviewed private preset, wrong-rule rejection, immutable match rules and same-ID recovery");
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
    private sealed class FixedClock(DateTimeOffset now):TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private static void Require(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
    private static async Task Expect<T>(Func<Task> call) where T:Exception
    { try { await call(); } catch(T) { return; } throw new InvalidOperationException("Expected "+typeof(T).Name); }
}
