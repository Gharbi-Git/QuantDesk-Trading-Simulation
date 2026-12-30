using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.Portfolio.Infrastructure.Services;

namespace QuantDesk.Exchange.Outcomes.Settlement;

public sealed record ArenaTerminalProgress(long ReconciledSequence, int ReleasedUnprepared, int OutstandingOrders)
{
    public bool ReadyForScoring => OutstandingOrders == 0;
}

/// <summary>Explicit local-test close gate for an already bound journal. No scoring, completion,
/// automatic worker or engine seal. Requires exclusive trusted dispatch/settlement writers and
/// synchronized clocks. Unknown submission/cancellation outcomes always block this operation.</summary>
public sealed class ArenaTerminalReconciliation
{
    private readonly ArenaMatchRepository repo;
    private readonly IArenaDispatchTransport exchange;
    private readonly TimeProvider clock;
    public ArenaTerminalReconciliation(string connectionString, IArenaDispatchTransport transport, TimeProvider clock)
    {
        repo = new(connectionString, allowSharedLobby: true); exchange = transport ?? throw new ArgumentNullException(nameof(transport));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        ExchangeWire.ValidateEpoch(exchange.JournalEpoch); exchange.Scope.Validate();
    }

    public async Task<ArenaTerminalProgress> ReconcileAsync(Guid matchId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId);
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        var match = await ArenaCancellationDispatcher.LockMatchAsync(c, tx, matchId, exchange, ct);
        var now = clock.GetUtcNow();
        if (match.State != ArenaMatchState.Finalizing || now.Offset != TimeSpan.Zero || now < match.LastChangedAtUtc || now < match.EffectiveTradingEndsAtUtc!.Value)
            throw new InvalidOperationException("Expired, finalizing match required.");
        if (match.EffectiveTradingEndsAtUtc < match.TradingEndsAtUtc &&
            (exchange is not IArenaEarlyFreezeTransport frozen || ExchangeWire.ToUtc(await frozen.FreezeAsync(ct)) != match.EffectiveTradingEndsAtUtc))
            throw new InvalidOperationException("Native early cutoff mismatch.");
        long cursor;
        await using (var q = new NpgsqlCommand("SELECT last_command_sequence FROM qd_arena.settlement_checkpoints WHERE match_id=@id AND journal_epoch=@epoch", c, tx))
        {
            q.Parameters.AddWithValue("id", matchId); q.Parameters.AddWithValue("epoch", exchange.JournalEpoch);
            if (await q.ExecuteScalarAsync(ct) is not long n || n < 0) throw new InvalidOperationException("Reconciliation checkpoint required.");
            cursor = n;
        }
        var page = await exchange.GetDeliveryBatchAsync(cursor, 1, ct);
        OutcomeWire.ValidateDelivery(page, exchange.JournalEpoch, cursor, 1);
        if (page.HighWatermark != cursor || page.Records.Count != 0) throw new InvalidOperationException("Journal not fully reconciled.");
        await using (var q = new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM qd_arena.dispatch_intents WHERE match_id=@id AND (journal_epoch<>@epoch OR receipt IS NULL OR decision_sequence>@cursor))
                OR EXISTS(SELECT 1 FROM qd_arena.cancellation_intents WHERE match_id=@id AND (journal_epoch<>@epoch OR receipt IS NULL OR decision_sequence>@cursor))
            """, c, tx))
        {
            q.Parameters.AddWithValue("id", matchId); q.Parameters.AddWithValue("epoch", exchange.JournalEpoch); q.Parameters.AddWithValue("cursor", cursor);
            if (await q.ExecuteScalarAsync(ct) is not false) throw new InvalidOperationException("Unresolved dispatch or cancellation intent; holds retained.");
        }
        var admissions = new Dictionary<Guid,(Guid Owner, bool Prepared)>();
        await using (var q = new NpgsqlCommand("""
            SELECT a.order_id,a.owner_id,d.order_id IS NOT NULL
            FROM qd_arena.order_admissions a LEFT JOIN qd_arena.dispatch_intents d ON d.order_id=a.order_id
            WHERE a.match_id=@id
            """, c, tx))
        {
            q.Parameters.AddWithValue("id", matchId);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) admissions.Add(r.GetGuid(0), (r.GetGuid(1),r.GetBoolean(2)));
        }
        await using var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options);
        await db.Database.UseTransactionAsync(tx, ct);
        var accounts = new Dictionary<Guid,CompteTrading>();
        var maker=await ArenaFinancialScope.ReadMakerAsync(c,tx,match,ct);
        var owners=match.Participants.Select(p=>p.Competitor.Id).ToList();
        if(maker is not null) owners.Add(maker.Owner);
        foreach(var owner in owners.OrderBy(o=>ArenaFinancialScope.Resolve(match,maker,o)))
        {
            var id=ArenaFinancialScope.Resolve(match,maker,owner);
            var account=await PortfolioReservationService.LockOwnedAccountAsync(db,owner,id,ct);
            if(account.AccountType!=ArenaFinancialScope.AccountType(maker,owner)) throw new InvalidOperationException("Arena account required.");
            accounts.Add(id,account);
        }
        var accountIds = accounts.Keys.ToArray();
        var holds = await db.EquityOrderReservations.Where(h => h.SessionId == match.SessionId || accountIds.Contains(h.AccountId)).ToListAsync(ct);
        if (holds.Count != admissions.Count) throw new InvalidOperationException("Untracked or missing Arena reservation.");
        int released = 0, outstanding = 0;
        foreach (var hold in holds)
        {
            if (!admissions.TryGetValue(hold.OrderId, out var a) || hold.SessionId != match.SessionId ||
                ArenaFinancialScope.Resolve(match,maker,a.Owner) != hold.AccountId)
                throw new InvalidOperationException("Arena reservation ownership mismatch.");
            ArenaFinancialScope.RequireInstrument(maker,hold.InstrumentId);
            if (!a.Prepared)
            {
                if (hold.FilledQuantity != 0 || hold.Status is not (EquityReservationStatus.Active or EquityReservationStatus.Released))
                    throw new InvalidOperationException("Unprepared order has impossible financial state.");
                if (hold.Status == EquityReservationStatus.Active)
                {
                    hold.Release(); accounts[hold.AccountId].AdvanceReservationVersion(); released++;
                }
            }
            else if (hold.Status == EquityReservationStatus.Active) outstanding++;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(cursor, released, outstanding);
    }
}
