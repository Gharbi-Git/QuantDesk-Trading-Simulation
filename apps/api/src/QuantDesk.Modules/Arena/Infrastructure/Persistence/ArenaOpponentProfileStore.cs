using Npgsql;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public sealed record ArenaProfileVisibility(bool ShareAvatar, bool ShareCareer);
public sealed record ArenaOpponentCareer(int Matches, int Wins, int Losses, int Draws);
public sealed record ArenaOpponentProfile(string Nickname, bool AvatarAvailable, ArenaOpponentCareer? Career);

// Only participant-scoped reads. Avatar and career opt-in; nickname already public in rooms.
public sealed class ArenaOpponentProfileStore(ArenaMatchRepository repository)
{
    public async Task<ArenaProfileVisibility> VisibilityAsync(Guid owner, ArenaProfileVisibility? change=null, CancellationToken ct=default)
    {
        if(owner==Guid.Empty) throw new ArgumentException("Owner required.");
        await using var c=await repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        if(change is not null)
        {
            await using var q=new NpgsqlCommand("""
                INSERT INTO qd_arena.profile_visibility(user_id,share_avatar,share_career) VALUES(@owner,@avatar,@career)
                ON CONFLICT(user_id) DO UPDATE SET share_avatar=excluded.share_avatar,share_career=excluded.share_career
                """,c,tx);
            q.Parameters.AddWithValue("owner",owner);q.Parameters.AddWithValue("avatar",change.ShareAvatar);q.Parameters.AddWithValue("career",change.ShareCareer);await q.ExecuteNonQueryAsync(ct);
        }
        ArenaProfileVisibility result=new(false,false);
        await using(var q=new NpgsqlCommand("SELECT share_avatar,share_career FROM qd_arena.profile_visibility WHERE user_id=@owner",c,tx))
        { q.Parameters.AddWithValue("owner",owner);await using var r=await q.ExecuteReaderAsync(ct);if(await r.ReadAsync(ct))result=new(r.GetBoolean(0),r.GetBoolean(1)); }
        await tx.CommitAsync(ct);return result;
    }
    private const string OpponentSql="""
        FROM qd_arena.arena_participants me JOIN qd_arena.arena_matches m ON m.id=me.match_id AND m.mode=1
        JOIN qd_arena.arena_participants other ON other.match_id=me.match_id AND other.competitor_id<>me.competitor_id AND other.kind=1
        LEFT JOIN qd_arena.profile_visibility v ON v.user_id=other.competitor_id
        LEFT JOIN public.profils_joueurs p ON p.utilisateur_id=other.competitor_id
        WHERE me.match_id=@match AND me.competitor_id=@owner AND me.kind=1
        """;
    public async Task<ArenaOpponentProfile?> ReadAsync(Guid match,Guid owner,CancellationToken ct=default)
    {
        await using var c=await repository.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        Guid opponent;string name;bool avatar,career;
        await using(var q=new NpgsqlCommand("SELECT other.competitor_id,COALESCE(NULLIF(p.pseudo_public,''),'Opponent'),COALESCE(v.share_avatar,false),COALESCE(v.share_career,false) "+OpponentSql,c,tx))
        {
            q.Parameters.AddWithValue("match",match);q.Parameters.AddWithValue("owner",owner);await using var r=await q.ExecuteReaderAsync(ct);
            if(!await r.ReadAsync(ct))return null;opponent=r.GetGuid(0);name=r.GetString(1);avatar=r.GetBoolean(2);career=r.GetBoolean(3);
        }
        if(avatar)
        {
            await using var q=new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM public.user_avatars WHERE user_id=@id)",c,tx);
            q.Parameters.AddWithValue("id",opponent);avatar=await q.ExecuteScalarAsync(ct) is true;
        }
        ArenaOpponentCareer? stats=null;
        if(career)
        {
            // Aggregate only finalized PvP results. Forfeit overrides equity ranking,
            // but never rewrites the underlying financial result. No balances exposed.
            await using var q=new NpgsqlCommand("""
                SELECT count(*) FILTER (WHERE outcome='W'),count(*) FILTER (WHERE outcome='L'),count(*) FILTER (WHERE outcome='D')
                FROM (SELECT CASE WHEN f.forfeiter_id IS NOT NULL THEN CASE WHEN f.forfeiter_id=@id THEN 'L' ELSE 'W' END
                    WHEN r.result::jsonb->>'WinnerId' IS NULL THEN 'D' WHEN (r.result::jsonb->>'WinnerId')::uuid=@id THEN 'W' ELSE 'L' END AS outcome
                    FROM qd_arena.arena_participants p JOIN qd_arena.arena_matches m ON m.id=p.match_id AND m.state=7 AND m.mode=1
                    JOIN qd_arena.match_completions c ON c.match_id=m.id JOIN qd_arena.final_results r ON r.match_id=m.id AND r.journal_epoch=c.journal_epoch
                    LEFT JOIN qd_arena.match_forfeits f ON f.match_id=m.id
                    WHERE p.competitor_id=@id AND p.kind=1 ORDER BY c.completed_ticks DESC,c.match_id DESC LIMIT 50) recent
                """,c,tx);
            q.Parameters.AddWithValue("id",opponent);await using var r=await q.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))throw new InvalidDataException("Missing career aggregate.");
            var wins=checked((int)r.GetInt64(0));var losses=checked((int)r.GetInt64(1));var draws=checked((int)r.GetInt64(2));stats=new(wins+losses+draws,wins,losses,draws);
        }
        await tx.CommitAsync(ct);return new(name,avatar,stats);
    }
    public async Task<byte[]?> AvatarAsync(Guid match,Guid owner,CancellationToken ct=default)
    {
        await using var c=await repository.OpenAsync(ct);
        await using var q=new NpgsqlCommand("SELECT (SELECT a.png FROM public.user_avatars a WHERE a.user_id=other.competitor_id) "+OpponentSql+" AND v.share_avatar",c);
        q.Parameters.AddWithValue("match",match);q.Parameters.AddWithValue("owner",owner);
        return await q.ExecuteScalarAsync(ct) as byte[];
    }
}
