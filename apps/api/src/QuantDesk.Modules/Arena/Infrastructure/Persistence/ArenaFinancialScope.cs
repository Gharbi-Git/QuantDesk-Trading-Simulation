using Npgsql;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

// Caller holds the match row lock. A maker is never a participant. Financial
// scope comes from immutable genesis, not an RPC-provided account identifier.
internal sealed record ArenaMakerBinding(Guid Owner, Guid Account, string Instrument);
internal static class ArenaFinancialScope
{
    internal static async Task<ArenaMakerBinding?> ReadMakerAsync(NpgsqlConnection c, NpgsqlTransaction tx, ArenaMatch match, CancellationToken ct)
    {
        await using var q = new NpgsqlCommand("""
            SELECT l.owner_id,l.account_id,l.instrument_id,l.funded_ticks,a.owner_user_id,a.account_type,a.currency,u.keycloak_subject
            FROM qd_arena.liquidity_accounts l JOIN public.comptes_trading a ON a."Id"=l.account_id
            JOIN public.utilisateurs u ON u.id=l.owner_id WHERE l.match_id=@id
            """,c,tx);
        q.Parameters.AddWithValue("id",match.Id);
        await using var rd=await q.ExecuteReaderAsync(ct);
        if(!await rd.ReadAsync(ct)) return null;
        var owner=rd.GetGuid(0); var account=rd.GetGuid(1); var instrument=rd.GetString(2); var funded=rd.GetInt64(3);
        if(owner==Guid.Empty || account==Guid.Empty || match.Mode!=ArenaMode.PvP || match.Participants.Count!=2 ||
            match.Participants.Any(p=>p.Competitor.Id==owner || p.TradingAccountId==account) ||
            rd.GetGuid(4)!=owner || rd.GetString(5)!="ArenaLiquidity" || rd.GetString(6)!=match.Rules.Currency ||
            rd.GetString(7)!=$"qd-arena-maker-local:{owner:D}" || instrument.Length is <1 or >128 ||
            instrument.Any(ch=>ch is <'!' or >'~') || funded<match.CreatedAtUtc.UtcTicks ||
            (match.StartedAtUtc is DateTimeOffset start && funded>start.UtcTicks))
            throw new InvalidOperationException("Invalid persisted liquidity binding.");
        return new(owner,account,instrument);
    }
    internal static Guid Resolve(ArenaMatch match,ArenaMakerBinding? maker,Guid owner) =>
        maker is not null && maker.Owner==owner ? maker.Account : ArenaPvpOrderPolicy.ResolveAccount(match,owner,match.SessionId);
    internal static string AccountType(ArenaMakerBinding? maker, Guid owner) => maker?.Owner==owner ? "ArenaLiquidity" : "Arena";
    internal static void RequireInstrument(ArenaMakerBinding? maker,string instrument)
    {
        if(maker is not null && maker.Instrument!=instrument) throw new InvalidOperationException("Wrong funded instrument.");
    }
    internal static async Task RequireMakerIdentityAsync(NpgsqlConnection c,NpgsqlTransaction tx,ArenaMakerBinding maker,CancellationToken ct)
    {
        await using var q=new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@id AND keycloak_subject=@subject FOR SHARE",c,tx);
        q.Parameters.AddWithValue("id",maker.Owner); q.Parameters.AddWithValue("subject",$"qd-arena-maker-local:{maker.Owner:D}");
        if(await q.ExecuteScalarAsync(ct) is not "Suspended") throw new InvalidOperationException("Non-login maker identity required.");
    }
}
