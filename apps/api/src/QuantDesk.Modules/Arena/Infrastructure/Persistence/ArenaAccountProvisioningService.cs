using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public sealed record ArenaFundedAccount(Guid MatchId, Guid SessionId, Guid CompetitorId,
    Guid AccountId, decimal StartingCash, long MatchVersion);

/// <summary>Local test candidate, trusted internal caller only. Human ownership is
/// resolved from the existing participant, never from an arbitrary account reference.
/// No bot owner mapping, public authorization, or trading admission is enabled.</summary>
public sealed class ArenaAccountProvisioningService(ArenaMatchRepository repository, TimeProvider clock)
{
    public async Task<ArenaFundedAccount> FundHumanAsync(Guid matchId, Guid competitorId, long expectedVersion,
        CancellationToken ct = default)
    {
        if (matchId == Guid.Empty || competitorId == Guid.Empty || expectedVersion < 0)
            throw new ArgumentException("Valid match, competitor and version are required.");
        await using var connection = await repository.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        // Lock the match before reading, serializing cooperating funding attempts.
        // Ordinary repository writers retain optimistic version fencing.
        await using (var cmd = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE", connection, tx))
        {
            cmd.Parameters.AddWithValue("id", matchId);
            if (await cmd.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Arena match not found.");
        }
        var snapshot = await ArenaMatchRepository.ReadCoreAsync(connection, tx, matchId, ct)
            ?? throw new KeyNotFoundException("Arena match not found.");
        var match = snapshot.Match;
        var participant = match.Participants.SingleOrDefault(p => p.Competitor.Id == competitorId)
            ?? throw new InvalidOperationException("Competitor is not in this match.");
        if (participant.Competitor.Kind != ArenaCompetitorKind.Human)
            throw new InvalidOperationException("Bot owner mapping is not enabled.");
        if (match.State is not (ArenaMatchState.Waiting or ArenaMatchState.Ready))
            throw new InvalidOperationException("Funding is restricted to pre-start Waiting/Ready matches.");
        // Lock the local user status against cooperating suspension updates for this transaction.
        await using (var owner = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@id FOR SHARE", connection, tx))
        {
            owner.Parameters.AddWithValue("id", competitorId);
            if (await owner.ExecuteScalarAsync(ct) is not "Active")
                throw new InvalidOperationException("Active local human identity required.");
        }
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(connection).Options;
        await using var db = new QuantDeskDbContext(options);
        await db.Database.UseTransactionAsync(tx, ct);
        if (participant.TradingAccountId is Guid existing)
        {
            // Retry after a lost reply: verify the exact pristine M07 account. Never
            // fund it again or adopt personal, foreign or already-used accounts.
            await VerifyPristineAsync(db, match, competitorId, existing, ct);
            await tx.CommitAsync(ct);
            return new(matchId, match.SessionId, competitorId, existing, match.Rules.StartingCash, snapshot.Version);
        }
        if (snapshot.Version != expectedVersion) throw new ArenaConcurrencyException();
        if (match.State != ArenaMatchState.Waiting) throw new InvalidOperationException("New funding requires Waiting state.");
        var created = CompteTrading.OpenArena(competitorId, match.Rules.StartingCash);
        match.AttachTradingAccount(competitorId, created.Id, clock.GetUtcNow().ToUniversalTime());
        db.ComptesTrading.Add(created);
        await db.SaveChangesAsync(ct);
        var saved = await ArenaMatchRepository.PersistCoreAsync(connection, tx, match, expectedVersion, ct);
        // Both M07 rows and Arena attachment commit together. Any failure or lost
        // version rolls back all writes. Uncertain commit is resolved by exact retry.
        await tx.CommitAsync(ct);
        return new(matchId, match.SessionId, competitorId, created.Id, match.Rules.StartingCash, saved.Version);
    }
    // Shared verification for M13.6. Independent order/settlement writers must be stopped.
    internal static async Task VerifyPristineAsync(QuantDeskDbContext db, ArenaMatch match,
        Guid competitorId, Guid existing, CancellationToken ct)
    {
        var account = await db.ComptesTrading.AsNoTracking().SingleOrDefaultAsync(a => a.Id == existing, ct);
        var journal = await db.CashJournal.AsNoTracking().Where(j => j.CompteTradingId == existing).ToListAsync(ct);
        if (account is null || account.OwnerUserId != competitorId || account.AccountType != "Arena" ||
            account.Currency != match.Rules.Currency || account.CashBalance != match.Rules.StartingCash || account.Version != 0 ||
            journal.Count != 1 || journal[0].Amount != match.Rules.StartingCash || journal[0].EventKey != $"initial-funding:{existing:D}" ||
            !await db.Portefeuilles.AnyAsync(p => p.CompteTradingId == existing, ct) ||
            await db.PositionsAction.AnyAsync(p => p.CompteTradingId == existing, ct) ||
            await db.EquityOrderReservations.AnyAsync(r => r.AccountId == existing, ct) ||
            await db.EquitySettlements.AnyAsync(e => e.BuyerAccountId == existing || e.SellerAccountId == existing, ct))
            throw new InvalidOperationException("Attached account is not verified pristine Arena funding.");
    }
}
