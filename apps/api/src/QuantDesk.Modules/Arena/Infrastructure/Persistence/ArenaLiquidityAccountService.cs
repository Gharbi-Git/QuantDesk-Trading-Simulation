using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

/// <summary>Trusted, provisional single-instrument funding configuration. Native
/// price/cash representation is signed int64 in 1/10000 USD units.</summary>
public sealed record ArenaLiquidityFundingPolicy(string Version, string InstrumentId,
    decimal OpeningCash, long OpeningQuantity, decimal OpeningPrice)
{
    public const decimal NativeMoneyMax = 922337203685477.5807m;
    public void Validate()
    {
        static bool Canonical(string s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 128 && s == s.Trim();
        if (!Canonical(Version) || !Canonical(InstrumentId) || OpeningCash <= 0 ||
            OpeningCash > NativeMoneyMax || decimal.Round(OpeningCash,2) != OpeningCash ||
            OpeningQuantity is < 1 or > 1_000_000_000 || OpeningPrice <= 0 ||
            OpeningPrice > NativeMoneyMax || decimal.Round(OpeningPrice,4) != OpeningPrice ||
            OpeningPrice > NativeMoneyMax / OpeningQuantity)
            throw new ArgumentException("Invalid reviewed liquidity funding policy.");
        // Exact native conversion; division above bounds multiplication to a safe range.
        if (OpeningQuantity * OpeningPrice > NativeMoneyMax)
            throw new ArgumentException("Opening inventory exceeds native monetary range.");
    }
}

public sealed record ArenaLiquidityGenesis(Guid MatchId, Guid SessionId, Guid OwnerId,
    Guid AccountId, ArenaLiquidityFundingPolicy Policy, DateTimeOffset FundedAtUtc);

/// <summary>Local quantdesk_test only, no public registration. Uses a separate
/// suspended synthetic local identity solely for the existing M07 owner FK. No
/// credentials, player profile, participant slot, admission or engine permission.
/// Competing financial and identity writers must remain stopped.</summary>
public sealed class ArenaLiquidityAccountService
{
    private readonly ArenaMatchRepository repository;
    private readonly TimeProvider clock;
    private readonly ArenaLiquidityFundingPolicy policy;
    public ArenaLiquidityAccountService(ArenaMatchRepository repository, TimeProvider clock,
        ArenaLiquidityFundingPolicy reviewedPolicy)
    {
        this.repository = repository ?? throw new ArgumentNullException(nameof(repository));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        policy = reviewedPolicy ?? throw new ArgumentNullException(nameof(reviewedPolicy));
        policy.Validate();
    }

    public async Task<ArenaLiquidityGenesis> ProvisionAsync(Guid matchId, long expectedVersion,
        CancellationToken ct = default)
    {
        if (matchId == Guid.Empty || expectedVersion < 0) throw new ArgumentException("Match and version required.");
        await using var c = await repository.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using (var cmd = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE",c,tx))
        {
            cmd.Parameters.AddWithValue("id",matchId);
            if (await cmd.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Match not found.");
        }
        var snapshot = await ArenaMatchRepository.ReadCoreAsync(c,tx,matchId,ct) ?? throw new KeyNotFoundException("Match not found.");
        var result = await ProvisionCoreAsync(c, tx, snapshot, expectedVersion, ct);
        await tx.CommitAsync(ct);
        return result;
    }

    // Caller holds the match row lock and owns commit/rollback. This enables
    // all three accounts and both consents to share one database transaction.
    internal async Task<ArenaLiquidityGenesis> ProvisionCoreAsync(NpgsqlConnection c, NpgsqlTransaction tx,
        ArenaMatchSnapshot snapshot, long expectedVersion, CancellationToken ct)
    {
        var match = snapshot.Match;
        var matchId = match.Id;
        if (match.Mode != ArenaMode.PvP || match.Participants.Count != 2 ||
            match.Participants.Any(p => p.Competitor.Kind != ArenaCompetitorKind.Human) ||
            match.State != ArenaMatchState.Waiting || match.Participants.Any(p => p.IsReady))
            throw new InvalidOperationException("Paired, unready Waiting PvP match required.");
        var now = clock.GetUtcNow().ToUniversalTime();
        if (ArenaPvpReadinessPolicy.IsExpired(match,now)) throw new InvalidOperationException("Readiness expired.");
        foreach(var user in match.Participants.Select(p=>p.Competitor.Id).OrderBy(id=>id))
        {
            await using var cmd = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@id FOR SHARE",c,tx);
            cmd.Parameters.AddWithValue("id",user);
            if (await cmd.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Active paired players required.");
        }
        ArenaLiquidityGenesis? existing = null;
        await using (var cmd = new NpgsqlCommand("SELECT owner_id,account_id,policy_version,instrument_id,opening_cash,opening_quantity,opening_price,funded_ticks FROM qd_arena.liquidity_accounts WHERE match_id=@id",c,tx))
        {
            cmd.Parameters.AddWithValue("id",matchId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if(await rd.ReadAsync(ct)) existing = new(matchId,match.SessionId,rd.GetGuid(0),rd.GetGuid(1),
                new(rd.GetString(2),rd.GetString(3),rd.GetDecimal(4),rd.GetInt64(5),rd.GetDecimal(6)),
                new DateTimeOffset(rd.GetInt64(7),TimeSpan.Zero));
        }
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options;
        await using var db = new QuantDeskDbContext(options);
        await db.Database.UseTransactionAsync(tx,ct);
        if(existing is not null)
        {
            if(existing.Policy != policy || existing.FundedAtUtc < match.CreatedAtUtc || existing.FundedAtUtc > now ||
                match.Participants.Any(p=>p.Competitor.Id==existing.OwnerId || p.TradingAccountId==existing.AccountId))
                throw new InvalidOperationException("Liquidity genesis conflict.");
            await VerifyPristineAsync(db,existing,ct);
            return existing;
        }
        if(snapshot.Version != expectedVersion) throw new ArenaConcurrencyException();
        var owner = new Utilisateur { Id=Guid.NewGuid() };
        owner.KeycloakSubject = Subject(owner.Id);
        owner.Username = $"arena-liquidity-{owner.Id:N}";
        owner.UpdateDisplayName("Arena liquidity (local test)");
        owner.Suspendre();
        var account = CompteTrading.OpenArenaLiquidity(owner.Id,policy.OpeningCash);
        account.Portefeuille.Positions.Add(PositionAction.OpenArenaInventory(account.Id,policy.InstrumentId,
            policy.OpeningQuantity,policy.OpeningPrice));
        db.Utilisateurs.Add(owner);
        db.ComptesTrading.Add(account);
        await db.SaveChangesAsync(ct);
        // Clock checked again after financial writes. All genesis rows commit together.
        var fundedAt = clock.GetUtcNow().ToUniversalTime();
        if(fundedAt < now || ArenaPvpReadinessPolicy.IsExpired(match,fundedAt))
            throw new InvalidOperationException("Liquidity funding deadline or clock regression.");
        await using(var cmd = new NpgsqlCommand("""
            INSERT INTO qd_arena.liquidity_accounts(match_id,owner_id,account_id,policy_version,instrument_id,opening_cash,opening_quantity,opening_price,funded_ticks)
            VALUES(@id,@owner,@account,@policy,@instrument,@cash,@qty,@price,@ticks)
            """,c,tx))
        {
            cmd.Parameters.AddWithValue("id",matchId); cmd.Parameters.AddWithValue("owner",owner.Id);
            cmd.Parameters.AddWithValue("account",account.Id); cmd.Parameters.AddWithValue("policy",policy.Version);
            cmd.Parameters.AddWithValue("instrument",policy.InstrumentId); cmd.Parameters.AddWithValue("cash",policy.OpeningCash);
            cmd.Parameters.AddWithValue("qty",policy.OpeningQuantity); cmd.Parameters.AddWithValue("price",policy.OpeningPrice);
            cmd.Parameters.AddWithValue("ticks",fundedAt.UtcTicks); await cmd.ExecuteNonQueryAsync(ct);
        }
        // The match aggregate/version is deliberately not changed: the genesis is a
        // separate immutable record, serialized using the same match row lock.
        return new(matchId,match.SessionId,owner.Id,account.Id,policy,fundedAt);
    }

    private static string Subject(Guid id) => $"qd-arena-maker-local:{id:D}";

    private static async Task VerifyPristineAsync(QuantDeskDbContext db,ArenaLiquidityGenesis g,CancellationToken ct)
    {
        var owner = await db.Utilisateurs.AsNoTracking().SingleOrDefaultAsync(u=>u.Id==g.OwnerId,ct);
        var accounts = await db.ComptesTrading.AsNoTracking().Where(a=>a.OwnerUserId==g.OwnerId).ToListAsync(ct);
        var account = accounts.SingleOrDefault(a=>a.Id==g.AccountId);
        var journal = await db.CashJournal.AsNoTracking().Where(j=>j.CompteTradingId==g.AccountId).ToListAsync(ct);
        var positions = await db.PositionsAction.AsNoTracking().Where(p=>p.CompteTradingId==g.AccountId).ToListAsync(ct);
        if(owner is null || owner.Status!=UserStatus.Suspended || owner.KeycloakSubject!=Subject(g.OwnerId) ||
            accounts.Count!=1 || account is null || account.AccountType!="ArenaLiquidity" || account.Currency!="USD" ||
            account.CashBalance!=g.Policy.OpeningCash || account.Version!=0 ||
            journal.Count!=1 || journal[0].Amount!=g.Policy.OpeningCash || journal[0].EventKey!=$"initial-funding:{g.AccountId:D}" ||
            positions.Count!=1 || positions[0].InstrumentId!=g.Policy.InstrumentId || positions[0].Quantity!=g.Policy.OpeningQuantity ||
            positions[0].CostBasis!=g.Policy.OpeningQuantity*g.Policy.OpeningPrice || positions[0].RealizedPnl!=0 || positions[0].Version!=0 ||
            !await db.Portefeuilles.AnyAsync(p=>p.CompteTradingId==g.AccountId,ct) ||
            await db.ProfilsJoueurs.AnyAsync(p=>p.UtilisateurId==g.OwnerId,ct) ||
            await db.EquityOrderReservations.AnyAsync(r=>r.AccountId==g.AccountId,ct) ||
            await db.EquitySettlements.AnyAsync(e=>e.BuyerAccountId==g.AccountId || e.SellerAccountId==g.AccountId,ct))
            throw new InvalidOperationException("Liquidity genesis no longer pristine; no repair or re-funding permitted.");
    }
}
