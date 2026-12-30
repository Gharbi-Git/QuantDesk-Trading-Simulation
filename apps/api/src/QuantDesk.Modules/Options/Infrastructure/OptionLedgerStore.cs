using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Options.Domain;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.Portfolio.Infrastructure.Services;

namespace QuantDesk.Modules.Options.Infrastructure;

/// <summary>Production adapter must authenticate provenance, enforce market/session lifecycle,
/// and validate authoritative fills and expiry prices within its transaction. There is deliberately
/// no default authority and no HTTP or background worker registration in this patch.</summary>
public interface IOptionInstructionAuthority
{
    Task VerifyAsync(QuantDeskDbContext db, Guid ownerId, Guid accountId,
        OptionInstruction instruction, CancellationToken ct);
}

/// <summary>Transactional virtual-account ledger. Caller owns a transaction and must roll back on
/// any error. For matched internal executions, settle both account legs in the SAME transaction,
/// locking accounts in canonical order. Do not use for external-bank cash accounts. The caller
/// must keep its event checkpoint in that transaction. No live adapter is installed.</summary>
public sealed class OptionLedgerStore(IOptionInstructionAuthority authority)
{
    public async Task<bool> ApplyInTransactionAsync(QuantDeskDbContext db, Guid ownerId, Guid accountId,
        OptionInstruction instruction, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(instruction);
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Option accounting requires an existing transaction.");
        var account = await PortfolioReservationService.LockOwnedAccountAsync(db, ownerId, accountId, ct);
        // Only explicit isolated virtual accounts are allowed. External-bank funding and the
        // personal portfolio must never be mutated by this adapter.
        if (account.AccountType is not ("Arena" or "ArenaLiquidity"))
            throw new InvalidOperationException("Only isolated virtual competition accounts are supported.");
        var scope = await db.Database.SqlQuery<Guid>($"""
            SELECT scope_id AS "Value" FROM qd_options.account_scopes WHERE account_id = {accountId}
            """).ToListAsync(ct);
        if (scope.Count != 1 || scope[0] != instruction.ScopeId)
            throw new InvalidOperationException("Account is not bound to this options market scope.");
        await authority.VerifyAsync(db, ownerId, accountId, instruction, ct);
        // Normalize decimal scale so semantically identical decimal values are exact retries.
        var payload = JsonSerializer.Serialize(instruction with { Price = decimal.Parse(instruction.Price.ToString("G29", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture) });
        var prior = await db.Database.SqlQuery<string>($"""
            SELECT payload AS "Value" FROM qd_options.events WHERE account_id = {accountId} AND event_id = {instruction.EventId}
            """).ToListAsync(ct);
        if (prior.Count != 0)
        {
            if (!string.Equals(prior.Single(), payload, StringComparison.Ordinal))
                throw new InvalidOperationException("Option event ID reused with different content.");
            return true;
        }
        var instrument = instruction.InstrumentId;
        var marketScope = instruction.ScopeId;
        var row = await db.Database.SqlQuery<ContractRow>($"""
            SELECT underlying_id AS "UnderlyingId", kind AS "Kind", strike AS "Strike", multiplier AS "Multiplier",
                   expires_at_market_utc AS "ExpiresAtMarketUtc"
            FROM qd_options.contracts WHERE scope_id = {marketScope} AND instrument_id = {instrument}
            """).SingleOrDefaultAsync(ct) ?? throw new InvalidOperationException("Unknown option instrument.");
        var terms = new OptionTerms(marketScope, instrument, row.UnderlyingId,
            Enum.Parse<OptionKind>(row.Kind), row.Strike, row.Multiplier, row.ExpiresAtMarketUtc);
        var holding = await db.Database.SqlQuery<HoldingRow>($"""
            SELECT quantity AS "Quantity", cost_basis AS "CostBasis", realized_pnl AS "RealizedPnl", expired AS "Expired"
            FROM qd_options.positions WHERE account_id = {accountId} AND scope_id = {marketScope} AND instrument_id = {instrument}
            """).SingleOrDefaultAsync(ct);
        var current = holding is null ? OptionHolding.Empty : new OptionHolding(holding.Quantity, holding.CostBasis, holding.RealizedPnl, holding.Expired);
        var requestedOrder = instruction.OrderId ?? Guid.Empty;
        var orders = await db.Database.SqlQuery<OrderRow>($"""
            SELECT order_id AS "OrderId", side AS "Side", original_quantity AS "OriginalQuantity", filled_quantity AS "FilledQuantity",
                   limit_premium AS "LimitPremium", status AS "Status", instrument_id AS "InstrumentId"
            FROM qd_options.reservations WHERE account_id = {accountId} AND scope_id = {marketScope}
              AND (instrument_id = {instrument} AND status = 'Active' OR order_id = {requestedOrder})
            """).ToListAsync(ct);
        var found = orders.SingleOrDefault(o => o.OrderId == instruction.OrderId);
        if (found is not null && found.InstrumentId != instrument)
            throw new InvalidOperationException("Order belongs to another instrument.");
        var r = found?.ToDomain();
        var active = orders.Where(o => o.InstrumentId == instrument && o.Status == "Active").Select(o => o.ToDomain()).ToArray();
        var reservedContracts = active.Where(o => o.Side == OptionSide.Sell).Sum(o => o.Remaining);
        var reservedCash = await ReservationAvailability.ReservedCashAsync(db, accountId, ct);
        var next = OptionAccountingRules.Apply(terms, current, r, instruction,
            account.CashBalance, reservedCash, reservedContracts, active.Length);
        if (instruction.Kind is OptionEventKind.Fill or OptionEventKind.Expire)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO qd_options.positions(account_id,scope_id,instrument_id,quantity,cost_basis,realized_pnl,expired)
                VALUES ({accountId},{marketScope},{instrument},{next.Holding.Quantity},{next.Holding.CostBasis},{next.Holding.RealizedPnl},{next.Holding.Expired})
                ON CONFLICT(account_id,scope_id,instrument_id) DO UPDATE SET quantity=EXCLUDED.quantity,
                cost_basis=EXCLUDED.cost_basis,realized_pnl=EXCLUDED.realized_pnl,expired=EXCLUDED.expired
                """, ct);
        }
        if (next.Reservation is { } nr)
        {
            if (r is null)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO qd_options.reservations(account_id,scope_id,instrument_id,order_id,side,original_quantity,filled_quantity,limit_premium,status)
                    VALUES ({accountId},{marketScope},{instrument},{nr.OrderId},{nr.Side.ToString()},{nr.OriginalQuantity},{nr.FilledQuantity},{nr.LimitPremium},{nr.Status.ToString()})
                    """, ct);
            else
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE qd_options.reservations SET filled_quantity={nr.FilledQuantity},status={nr.Status.ToString()}
                    WHERE account_id={accountId} AND order_id={nr.OrderId}
                    """, ct);
        }
        if (next.CashDelta != 0m)
        {
            account.ApplySettlementCash(next.CashDelta);
            db.CashJournal.Add(new CashJournalEntry(account.Id, next.CashDelta, $"option-{instruction.Kind.ToString().ToLowerInvariant()}:{instruction.EventId:D}"));
        }
        else account.AdvanceReservationVersion();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO qd_options.events(account_id,scope_id,instrument_id,event_id,event_kind,payload,cash_delta,recorded_at_utc)
            VALUES ({accountId},{marketScope},{instrument},{instruction.EventId},{instruction.Kind.ToString()},{payload},{next.CashDelta},{DateTime.UtcNow})
            """, ct);
        await db.SaveChangesAsync(ct);
        return false;
    }
    public sealed class ContractRow
    {
        public string UnderlyingId { get; set; } = "";
        public string Kind { get; set; } = "";
        public decimal Strike { get; set; }
        public int Multiplier { get; set; }
        public DateTime ExpiresAtMarketUtc { get; set; }
    }
    public sealed class HoldingRow
    {
        public long Quantity { get; set; }
        public decimal CostBasis { get; set; }
        public decimal RealizedPnl { get; set; }
        public bool Expired { get; set; }
    }
    public sealed class OrderRow
    {
        public Guid OrderId { get; set; }
        public string Side { get; set; } = "";
        public string InstrumentId { get; set; } = "";
        public long OriginalQuantity { get; set; }
        public long FilledQuantity { get; set; }
        public decimal LimitPremium { get; set; }
        public string Status { get; set; } = "";
        public OptionReservation ToDomain() => new(OrderId, Enum.Parse<OptionSide>(Side), OriginalQuantity,
            FilledQuantity, LimitPremium, Enum.Parse<OptionOrderStatus>(Status));
    }
}
