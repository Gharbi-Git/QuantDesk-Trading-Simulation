using Npgsql;
using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public sealed record ArenaSocialPlayer(Guid UserId, string Nickname);
public sealed record ArenaSocialContact(Guid Id, Guid UserId, string Nickname, bool Incoming, string State, bool Busy);
public sealed record ArenaSocialInvitation(Guid Id, Guid UserId, string Nickname, bool Incoming, string State,
    string RulesVersion, DateTimeOffset ExpiresAtUtc, Guid? MatchId, string Kind, bool RoomActive);
public sealed record ArenaSocialInbox(IReadOnlyList<ArenaSocialContact> Contacts, IReadOnlyList<ArenaSocialInvitation> Invitations);
public sealed record ArenaSocialChange(Guid OtherId, string State, Guid? MatchId = null);

public sealed partial class ArenaMatchmakingService
{
    private const string BusySql = """
        (EXISTS(SELECT 1 FROM qd_arena.matchmaking_tickets q WHERE q.user_id={0} AND q.state=1)
         OR EXISTS(SELECT 1 FROM qd_arena.arena_participants ap JOIN qd_arena.arena_matches am ON am.id=ap.match_id
                  WHERE ap.kind=1 AND ap.competitor_id={0} AND am.state NOT IN (7,8)))
        """;
    private static NpgsqlCommand SocialCommand(NpgsqlConnection c, NpgsqlTransaction? tx, string sql,
        params (string Name, object Value)[] args)
    {
        var q = new NpgsqlCommand(sql,c,tx);
        foreach(var (name,value) in args) q.Parameters.AddWithValue(name,value);
        return q;
    }
    private static async Task<long> SocialIdentityAsync(NpgsqlConnection c,NpgsqlTransaction tx,Guid id,CancellationToken ct)
    {
        await using var q=SocialCommand(c,tx,"""
            SELECT u.auth_version FROM public.utilisateurs u JOIN public.profils_joueurs p ON p.utilisateur_id=u.id
            WHERE u.id=@id AND u.status='Active' FOR SHARE OF u
            """,("id",id));
        return await q.ExecuteScalarAsync(ct) is long version ? version : throw new InvalidOperationException("Player unavailable.");
    }
    private static async Task<bool> SocialBusyAsync(NpgsqlConnection c,NpgsqlTransaction tx,Guid id,CancellationToken ct)
    {
        await using var q=SocialCommand(c,tx,"SELECT "+string.Format(BusySql,"@id"),("id",id));
        return await q.ExecuteScalarAsync(ct) is true;
    }
    private static async Task<bool> AcceptedContactAsync(NpgsqlConnection c,NpgsqlTransaction tx,Guid a,Guid b,CancellationToken ct)
    {
        await using var q=SocialCommand(c,tx,"""
            SELECT EXISTS(SELECT 1 FROM qd_arena.social_contacts WHERE state='Accepted' AND
                LEAST(sender_id,recipient_id)=LEAST(@a,@b) AND GREATEST(sender_id,recipient_id)=GREATEST(@a,@b))
            """,("a",a),("b",b));
        return await q.ExecuteScalarAsync(ct) is true;
    }
    public async Task<IReadOnlyList<ArenaSocialPlayer>> SearchPlayersAsync(Guid owner,string nickname,CancellationToken ct=default)
    {
        if(owner==Guid.Empty || nickname.Length is <3 or >32 || nickname.Any(ch=>!char.IsAsciiLetterOrDigit(ch)&&ch is not ('_' or '.' or '-'))) throw new ArgumentException("Invalid nickname.");
        await using var c=await _repository.OpenAsync(ct);
        await using var q=SocialCommand(c,null,"""
            SELECT u.id,p.pseudo_public FROM public.profils_joueurs p JOIN public.utilisateurs u ON u.id=p.utilisateur_id
            WHERE u.status='Active' AND u.id<>@owner AND starts_with(lower(p.pseudo_public),lower(@name))
            ORDER BY lower(p.pseudo_public),u.id LIMIT 20
            """,("owner",owner),("name",nickname));
        var result=new List<ArenaSocialPlayer>();
        await using var r=await q.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct)) result.Add(new(r.GetGuid(0),r.GetString(1)));
        return result;
    }
    public async Task<ArenaSocialInbox> SocialInboxAsync(Guid owner,CancellationToken ct=default)
    {
        await using var c=await _repository.OpenAsync(ct);
        await using var tx=await c.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var now=_clock.GetUtcNow().UtcTicks;
        var contacts=new List<ArenaSocialContact>();
        await using(var q=SocialCommand(c,tx,"""
            SELECT s.id,u.id,p.pseudo_public,s.recipient_id=@owner,s.state,
            """+" CASE WHEN s.state='Accepted' THEN "+string.Format(BusySql,"u.id")+" ELSE false END "+"""
            FROM qd_arena.social_contacts s JOIN public.utilisateurs u ON u.id=CASE WHEN s.sender_id=@owner THEN s.recipient_id ELSE s.sender_id END
            JOIN public.profils_joueurs p ON p.utilisateur_id=u.id
            WHERE (s.sender_id=@owner OR s.recipient_id=@owner) AND u.status='Active' AND s.state IN ('Pending','Accepted')
            ORDER BY s.created_ticks DESC,s.id LIMIT 100
            """,("owner",owner)))
        await using(var r=await q.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct)) contacts.Add(new(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetBoolean(3),r.GetString(4),r.GetBoolean(5)));
        var invites=new List<ArenaSocialInvitation>();
        // Rematches use the authoritative existing consent row; there is no mirrored invitation to drift.
        await using(var q=SocialCommand(c,tx,"""
            SELECT s.id,u.id,p.pseudo_public,s.recipient_id=@owner,
                CASE WHEN s.state='Pending' AND s.expires_ticks<=@now THEN 'Expired' ELSE s.state END,
                s.rules_version,s.expires_ticks,s.match_id,'Challenge',
                EXISTS(SELECT 1 FROM qd_arena.arena_matches next_match WHERE next_match.id=s.match_id AND next_match.state NOT IN (7,8))
            FROM qd_arena.social_challenges s JOIN public.utilisateurs u ON u.id=CASE WHEN s.sender_id=@owner THEN s.recipient_id ELSE s.sender_id END
            JOIN public.profils_joueurs p ON p.utilisateur_id=u.id
            WHERE (s.sender_id=@owner OR s.recipient_id=@owner) AND u.status='Active'
                AND (s.expires_ticks>@now OR s.created_ticks>@recent)
            UNION ALL
            SELECT ri.source_match_id,u.id,p.pseudo_public,
                CASE WHEN me.slot=1 THEN ri.second_accepted AND NOT ri.first_accepted ELSE ri.first_accepted AND NOT ri.second_accepted END,
                CASE WHEN ri.next_match_id IS NOT NULL THEN 'Accepted' WHEN ri.declined THEN 'Declined'
                     WHEN ri.expires_ticks<=@now THEN 'Expired' ELSE 'Pending' END,
                m.rules_version,ri.expires_ticks,ri.next_match_id,'Rematch',
                EXISTS(SELECT 1 FROM qd_arena.arena_matches next_match WHERE next_match.id=ri.next_match_id AND next_match.state NOT IN (7,8))
            FROM qd_arena.rematch_intents ri JOIN qd_arena.arena_matches m ON m.id=ri.source_match_id AND m.state=7 AND m.mode=1
            JOIN qd_arena.arena_participants me ON me.match_id=m.id AND me.kind=1 AND me.competitor_id=@owner
            JOIN qd_arena.arena_participants other ON other.match_id=m.id AND other.kind=1 AND other.slot<>me.slot
            JOIN public.utilisateurs u ON u.id=other.competitor_id JOIN public.profils_joueurs p ON p.utilisateur_id=u.id
            WHERE u.status='Active' AND (ri.first_accepted OR ri.second_accepted) AND ri.expires_ticks>@recent
            ORDER BY 7 DESC,1 LIMIT 100
            """,("owner",owner),("now",now),("recent",now-TimeSpan.FromDays(1).Ticks)))
        await using(var r=await q.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct)) invites.Add(new(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetBoolean(3),r.GetString(4),r.GetString(5),new(r.GetInt64(6),TimeSpan.Zero),r.IsDBNull(7)?null:r.GetGuid(7),r.GetString(8),r.GetBoolean(9)));
        await tx.CommitAsync(ct);
        return new(contacts,invites);
    }
    private static async Task LimitContactsAsync(NpgsqlConnection c,NpgsqlTransaction tx,Guid a,Guid b,CancellationToken ct)
    {
        foreach(var id in new[]{a,b})
        {
            await using var q=SocialCommand(c,tx,"SELECT count(*) FROM qd_arena.social_contacts WHERE (sender_id=@id OR recipient_id=@id) AND state IN ('Pending','Accepted')",("id",id));
            if(await q.ExecuteScalarAsync(ct) is long count && count>=100) throw new InvalidOperationException("Contact limit reached.");
        }
    }
    public async Task<ArenaSocialChange> RequestContactAsync(Guid owner,Guid id,Guid recipient,CancellationToken ct=default)
    {
        Identity(id,owner); Identity(id,recipient); if(owner==recipient) throw new ArgumentException();
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct); await LockAsync(c,tx,ct);
        await using(var q=SocialCommand(c,tx,"SELECT sender_id,recipient_id,state FROM qd_arena.social_contacts WHERE id=@id",("id",id)))
        await using(var r=await q.ExecuteReaderAsync(ct))
            if(await r.ReadAsync(ct))
            {
                if(r.GetGuid(0)!=owner||r.GetGuid(1)!=recipient) throw new InvalidOperationException();
                return new(recipient,r.GetString(2));
            }
        await SocialIdentityAsync(c,tx,owner,ct); await SocialIdentityAsync(c,tx,recipient,ct);
        await LimitContactsAsync(c,tx,owner,recipient,ct);
        await using(var q=SocialCommand(c,tx,"""
            INSERT INTO qd_arena.social_contacts(id,sender_id,recipient_id,state,created_ticks)
            VALUES(@id,@owner,@recipient,'Pending',@now) ON CONFLICT DO NOTHING
            """,("id",id),("owner",owner),("recipient",recipient),("now",_clock.GetUtcNow().UtcTicks)))
            if(await q.ExecuteNonQueryAsync(ct)!=1) throw new InvalidOperationException("Contact already exists.");
        await tx.CommitAsync(ct); return new(recipient,"Pending");
    }
    public async Task<ArenaSocialChange> ChangeContactAsync(Guid owner,Guid id,string action,CancellationToken ct=default)
    {
        Identity(id,owner);
        await using var c=await _repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct); await LockAsync(c,tx,ct);
        Guid sender,recipient; string state;
        await using(var q=SocialCommand(c,tx,"SELECT sender_id,recipient_id,state FROM qd_arena.social_contacts WHERE id=@id AND (sender_id=@owner OR recipient_id=@owner)",("id",id),("owner",owner)))
        await using(var r=await q.ExecuteReaderAsync(ct))
        { if(!await r.ReadAsync(ct)) throw new KeyNotFoundException(); sender=r.GetGuid(0);recipient=r.GetGuid(1);state=r.GetString(2); }
        var other=sender==owner?recipient:sender;
        var desired=action switch { "accept" when owner==recipient=>"Accepted", "decline" when owner==recipient=>"Declined", "withdraw" when owner==sender=>"Withdrawn", "remove"=>"Removed", _=>throw new InvalidOperationException() };
        if(state==desired) return new(other,state);
        if(action=="remove" ? state!="Accepted" : state!="Pending") throw new InvalidOperationException();
        if(action=="accept") { await SocialIdentityAsync(c,tx,owner,ct);await SocialIdentityAsync(c,tx,other,ct); }
        await using(var q=SocialCommand(c,tx,"UPDATE qd_arena.social_contacts SET state=@state WHERE id=@id",("state",desired),("id",id))) await q.ExecuteNonQueryAsync(ct);
        if(action=="remove")
        {
            await using var q=SocialCommand(c,tx,"""
                UPDATE qd_arena.social_challenges SET state='Withdrawn' WHERE state='Pending' AND
                    LEAST(sender_id,recipient_id)=LEAST(@a,@b) AND GREATEST(sender_id,recipient_id)=GREATEST(@a,@b)
                """,("a",owner),("b",other)); await q.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);return new(other,desired);
    }
    public async Task<ArenaSocialChange> RequestChallengeAsync(Guid owner,Guid id,Guid recipient,string version,CancellationToken ct=default)
    {
        Identity(id,owner);Identity(id,recipient);if(owner==recipient) throw new ArgumentException();var rules=Rule(version);
        await using var c=await _repository.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await LockAsync(c,tx,ct);
        var now=_clock.GetUtcNow();
        await using(var q=SocialCommand(c,tx,"SELECT sender_id,recipient_id,rules_version,state,expires_ticks,match_id FROM qd_arena.social_challenges WHERE id=@id",("id",id)))
        await using(var r=await q.ExecuteReaderAsync(ct))
            if(await r.ReadAsync(ct))
            {
                if(r.GetGuid(0)!=owner||r.GetGuid(1)!=recipient||r.GetString(2)!=version) throw new InvalidOperationException();
                var state=r.GetString(3);return new(recipient,state=="Pending"&&r.GetInt64(4)<=now.UtcTicks?"Expired":state,r.IsDBNull(5)?null:r.GetGuid(5));
            }
        var senderVersion=await SocialIdentityAsync(c,tx,owner,ct);var recipientVersion=await SocialIdentityAsync(c,tx,recipient,ct);
        if(!await AcceptedContactAsync(c,tx,owner,recipient,ct)||await SocialBusyAsync(c,tx,owner,ct)||await SocialBusyAsync(c,tx,recipient,ct)) throw new InvalidOperationException("Both contacts must be available.");
        await using(var q=SocialCommand(c,tx,"UPDATE qd_arena.social_challenges SET state='Expired' WHERE state='Pending' AND expires_ticks<=@now AND (sender_id IN (@a,@b) OR recipient_id IN (@a,@b))",("now",now.UtcTicks),("a",owner),("b",recipient))) await q.ExecuteNonQueryAsync(ct);
        foreach(var player in new[]{owner,recipient})
        {
            await using var q=SocialCommand(c,tx,"SELECT count(*) FROM qd_arena.social_challenges WHERE state='Pending' AND (sender_id=@id OR recipient_id=@id)",("id",player));
            if(await q.ExecuteScalarAsync(ct) is long count&&count>=20) throw new InvalidOperationException("Invitation limit reached.");
        }
        await using(var q=SocialCommand(c,tx,"""
            INSERT INTO qd_arena.social_challenges(id,sender_id,recipient_id,rules_version,sender_auth_version,recipient_auth_version,state,created_ticks,expires_ticks)
            VALUES(@id,@a,@b,@rules,@av,@bv,'Pending',@now,@expires) ON CONFLICT DO NOTHING
            """,("id",id),("a",owner),("b",recipient),("rules",rules.Version),("av",senderVersion),("bv",recipientVersion),("now",now.UtcTicks),("expires",now.AddMinutes(2).UtcTicks)))
            if(await q.ExecuteNonQueryAsync(ct)!=1) throw new InvalidOperationException("Challenge already pending.");
        await tx.CommitAsync(ct);return new(recipient,"Pending");
    }
    public async Task<ArenaSocialChange> ChangeChallengeAsync(Guid owner,Guid id,string action,CancellationToken ct=default)
    {
        Identity(id,owner);
        await using var c=await _repository.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);await LockAsync(c,tx,ct);
        Guid sender,recipient;Guid? match;string version,state;long av,bv,expires;
        await using(var q=SocialCommand(c,tx,"SELECT sender_id,recipient_id,rules_version,state,sender_auth_version,recipient_auth_version,expires_ticks,match_id FROM qd_arena.social_challenges WHERE id=@id AND (sender_id=@owner OR recipient_id=@owner)",("id",id),("owner",owner)))
        await using(var r=await q.ExecuteReaderAsync(ct))
        {if(!await r.ReadAsync(ct))throw new KeyNotFoundException();sender=r.GetGuid(0);recipient=r.GetGuid(1);version=r.GetString(2);state=r.GetString(3);av=r.GetInt64(4);bv=r.GetInt64(5);expires=r.GetInt64(6);match=r.IsDBNull(7)?null:r.GetGuid(7);}
        var other=sender==owner?recipient:sender;
        var desired=action switch {"accept" when owner==recipient=>"Accepted","decline" when owner==recipient=>"Declined","withdraw" when owner==sender=>"Withdrawn",_=>throw new InvalidOperationException()};
        if(state==desired)return new(other,state,match);
        if(state!="Pending")throw new InvalidOperationException();
        var now=_clock.GetUtcNow();
        if(expires<=now.UtcTicks)desired="Expired";
        if(desired=="Accepted")
        {
            if(await SocialIdentityAsync(c,tx,sender,ct)!=av||await SocialIdentityAsync(c,tx,recipient,ct)!=bv||!await AcceptedContactAsync(c,tx,sender,recipient,ct)||await SocialBusyAsync(c,tx,sender,ct)||await SocialBusyAsync(c,tx,recipient,ct)) throw new InvalidOperationException("A player or contact is no longer eligible.");
            var rules=Rule(version);var ids=new[]{Guid.NewGuid(),Guid.NewGuid()};var players=new[]{sender,recipient};var tickets=new List<ArenaQueueTicket>();
            for(var i=0;i<2;i++)
            {
                await using(var insert=SocialCommand(c,tx,"""
                    INSERT INTO qd_arena.matchmaking_tickets(request_id,user_id,rules_version,starting_cash,warmup_ticks,countdown_ticks,trading_ticks,enqueued_ticks)
                    VALUES(@id,@owner,@rules,@cash,@warmup,@countdown,@trading,@now)
                    """,("id",ids[i]),("owner",players[i]),("now",now.UtcTicks))) {AddRules(insert,rules);await insert.ExecuteNonQueryAsync(ct);}
                await using(var code=SocialCommand(c,tx,"INSERT INTO qd_arena.private_room_tickets(request_id,room_code) VALUES(@id,@code)",("id",ids[i]),("code",ids[0]))) await code.ExecuteNonQueryAsync(ct);
                tickets.Add(new(ids[i],players[i],rules.Version,ArenaQueueState.Waiting,null,now,ids[0]));
            }
            match=await PairCoreAsync(c,tx,rules,tickets,now,ct);
        }
        await using(var q=SocialCommand(c,tx,"UPDATE qd_arena.social_challenges SET state=@state,match_id=@match WHERE id=@id",("state",desired),("id",id)))
        {q.Parameters.AddWithValue("match",NpgsqlTypes.NpgsqlDbType.Uuid,(object?)match??DBNull.Value);await q.ExecuteNonQueryAsync(ct);}
        await tx.CommitAsync(ct);return new(other,desired,match);
    }
}
