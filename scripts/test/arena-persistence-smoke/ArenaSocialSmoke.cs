using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;

internal static class ArenaSocialSmoke
{
    public static async Task RunAsync(string cs)
    {
        var options=new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs).Options;
        var users=Enumerable.Range(0,4).Select(_=>new Utilisateur {KeycloakSubject=$"social-test-{Guid.NewGuid():N}",Username=$"social-{Guid.NewGuid():N}"}).ToArray();
        var ids=users.Select(u=>u.Id).ToArray();var a=ids[0];var b=ids[1];var c=ids[2];var outsider=ids[3];
        var nicknames=ids.Select(x=>"s_"+x.ToString("N")[..16]).ToArray();
        var now=DateTimeOffset.UtcNow;var rules=ArenaPrivateRules.Default();var repo=new ArenaMatchRepository(cs);
        ArenaMatchmakingService Service(DateTimeOffset? at=null)=>new(repo,new FixedClock(at??now),ArenaPrivateRules.Catalog());
        var s=Service();bool seeded=false;
        try
        {
            await using(var db=new QuantDeskDbContext(options))
            {
                db.Utilisateurs.AddRange(users);db.ProfilsJoueurs.AddRange(ids.Select((id,i)=>ProfilJoueur.Create(id,nicknames[i])));
                await db.SaveChangesAsync();seeded=true;
            }
            Require((await s.SearchPlayersAsync(a,nicknames[1].ToUpperInvariant())).Single().UserId==b,"Case-insensitive nickname search.");
            Require((await s.SearchPlayersAsync(a,nicknames[0])).Count==0,"No self search.");
            await Expect<ArgumentException>(()=>s.SearchPlayersAsync(a,"%_"));
            await Expect<ArgumentException>(()=>s.RequestContactAsync(a,Guid.NewGuid(),a));
            var ab=Guid.NewGuid();
            Require((await s.RequestContactAsync(a,ab,b)).State=="Pending","Persist contact request.");
            Require((await Service().RequestContactAsync(a,ab,b)).State=="Pending","Same ID retry.");
            Require((await Service().SocialInboxAsync(b)).Contacts.Single(x=>x.Id==ab).Incoming,"Incoming contact survives service recreation.");
            Require((await s.SocialInboxAsync(outsider)).Contacts.Count==0,"Outsider contact privacy.");
            await Expect<KeyNotFoundException>(()=>s.ChangeContactAsync(outsider,ab,"accept"));
            await Expect<InvalidOperationException>(()=>s.ChangeContactAsync(a,ab,"accept"));
            await Expect<InvalidOperationException>(()=>s.RequestContactAsync(b,Guid.NewGuid(),a));
            await Expect<InvalidOperationException>(()=>s.RequestChallengeAsync(a,Guid.NewGuid(),b,rules.Version));
            Require((await s.ChangeContactAsync(b,ab,"accept")).State=="Accepted","Mutual contact consent.");
            Require((await s.ChangeContactAsync(b,ab,"accept")).State=="Accepted","Contact accept retry.");
            var ac=Guid.NewGuid();await s.RequestContactAsync(a,ac,c);await s.ChangeContactAsync(c,ac,"accept");
            var expired=Guid.NewGuid();await s.RequestChallengeAsync(a,expired,b,rules.Version);
            var future=Service(now.AddMinutes(2));
            Require((await future.SocialInboxAsync(b)).Invitations.Single(x=>x.Id==expired).State=="Expired","Exact expiration on read.");
            Require((await future.ChangeChallengeAsync(b,expired,"accept")).State=="Expired","Exact expiration on accept.");
            Require(await new ArenaRoomService(repo).ActiveTicketAsync(a) is null,"Expired invite cannot create a match.");
            var withdrawn=Guid.NewGuid();await s.RequestChallengeAsync(a,withdrawn,c,rules.Version);
            Require((await s.ChangeChallengeAsync(a,withdrawn,"withdraw")).State=="Withdrawn","Sender withdraw.");
            await Expect<InvalidOperationException>(()=>s.ChangeChallengeAsync(c,withdrawn,"accept"));
            var declined=Guid.NewGuid();await s.RequestChallengeAsync(a,declined,c,rules.Version);
            Require((await s.ChangeChallengeAsync(c,declined,"decline")).State=="Declined","Recipient decline.");
            var first=Guid.NewGuid();var second=Guid.NewGuid();
            var preset=ArenaPrivateRules.Catalog().Single(x=>x.StartingCash==25000m&&x.TradingDuration==TimeSpan.FromMinutes(15));
            await s.RequestChallengeAsync(a,first,b,preset.Version);await s.RequestChallengeAsync(a,second,c,preset.Version);
            Require((await Service().SocialInboxAsync(b)).Invitations.Single(x=>x.Id==first).Incoming,"Persistent challenge without local ticket.");
            Require((await s.SocialInboxAsync(outsider)).Invitations.Count==0,"Outsider invitation privacy.");
            await Expect<KeyNotFoundException>(()=>s.ChangeChallengeAsync(outsider,first,"accept"));
            await Expect<InvalidOperationException>(()=>s.ChangeChallengeAsync(a,first,"accept"));
            Require(await new ArenaRoomService(repo).ActiveTicketAsync(a) is null,"No room before consent.");
            async Task<ArenaSocialChange?> Accept(Guid id,Guid owner)
            {try{return await Service().ChangeChallengeAsync(owner,id,"accept");}catch(InvalidOperationException){return null;}}
            var competing=await Task.WhenAll(Accept(first,b),Accept(second,c));
            Require(competing.Count(x=>x?.MatchId is not null)==1,"One competing acceptance wins.");
            var winner=competing[0] is not null?b:c;var winningId=winner==b?first:second;
            var accepted=competing.Single(x=>x is not null)!;var match=accepted.MatchId!.Value;
            Require((await Service().ChangeChallengeAsync(winner,winningId,"accept")).MatchId==match,"Lost reply retries same match.");
            var room=new ArenaRoomService(repo);var active=await room.ActiveTicketAsync(a);
            Require(active?.MatchId==match&&(await room.ActiveTicketAsync(winner))?.MatchId==match,"Both tickets recover from server.");
            var saved=(await repo.ReadAsync(match))!.Match;
            Require(saved.State==ArenaMatchState.Waiting&&saved.Rules.Version==preset.Version&&saved.Participants.Count==2&&saved.Participants.All(p=>p.TradingAccountId is null&&!p.IsReady),"Reviewed preset and no funding or activation.");
            Require((await s.SocialInboxAsync(a)).Invitations.Single(x=>x.Id==winningId).RoomActive,"Sender discovers accepted room.");
            Require((await s.SocialInboxAsync(a)).Contacts.Single(x=>x.UserId==winner).Busy,"Busy state from authoritative Arena.");
            await Expect<InvalidOperationException>(()=>s.RequestChallengeAsync(a,Guid.NewGuid(),winner,rules.Version));
            await s.CancelAsync(active!.RequestId,a,allowUnfundedMatchCancellation:true);
            Require(!(await s.SocialInboxAsync(a)).Invitations.Single(x=>x.Id==winningId).RoomActive,"Closed room no longer advertised.");
            var loser=winner==b?c:b;var losingContact=loser==b?ab:ac;var losingInvite=loser==b?first:second;
            await s.ChangeContactAsync(a,losingContact,"remove");
            Require((await s.SocialInboxAsync(loser)).Invitations.Single(x=>x.Id==losingInvite).State=="Withdrawn","Contact removal fences outstanding invite.");
            await Expect<InvalidOperationException>(()=>s.ChangeChallengeAsync(loser,losingInvite,"accept"));
            var changed=Guid.NewGuid();await s.RequestChallengeAsync(a,changed,winner,rules.Version);
            await using(var db=new QuantDeskDbContext(options)){var sender=await db.Utilisateurs.SingleAsync(x=>x.Id==a);sender.InvalidateSessions();await db.SaveChangesAsync();}
            await Expect<InvalidOperationException>(()=>s.ChangeChallengeAsync(winner,changed,"accept"));
            await using(var db=new QuantDeskDbContext(options)) Require(!await db.ComptesTrading.AnyAsync(x=>ids.Contains(x.OwnerUserId)),"Social changes never fund accounts.");
            Console.WriteLine("PASS: persistent social inbox, contact consent and privacy, challenge expiration, withdrawal, decline, competing acceptance, exact retry, no funding and auth-version fencing");
        }
        finally
        {
            if(seeded)
            {
                await using var conn=new NpgsqlConnection(cs);await conn.OpenAsync();
                await using var cmd=new NpgsqlCommand("DELETE FROM public.utilisateurs WHERE id=ANY(@ids)",conn);cmd.Parameters.AddWithValue("ids",ids);await cmd.ExecuteNonQueryAsync();
            }
        }
        Console.WriteLine("M13 ARENA SOCIAL SMOKE PASSED - FIXTURE USERS REMOVED");
    }
    private sealed class FixedClock(DateTimeOffset now):TimeProvider {public override DateTimeOffset GetUtcNow()=>now;}
    private static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
    private static async Task Expect<T>(Func<Task> call) where T:Exception {try{await call();}catch(T){return;}throw new InvalidOperationException("Expected "+typeof(T).Name);}
}
