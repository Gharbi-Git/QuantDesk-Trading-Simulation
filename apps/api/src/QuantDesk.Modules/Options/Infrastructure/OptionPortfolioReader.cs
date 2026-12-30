using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Options.Application;

namespace QuantDesk.Modules.Options.Infrastructure;

/// <summary>Internal reads, used only after existing account authorization in the same transaction.</summary>
internal static class OptionPortfolioReader
{
    internal static Task<decimal> ReservedCashAsync(QuantDeskDbContext db, Guid accountId, CancellationToken ct) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT COALESCE(SUM((r.original_quantity-r.filled_quantity)::numeric * c.multiplier * r.limit_premium),0) AS "Value"
            FROM qd_options.reservations r JOIN qd_options.contracts c USING(scope_id,instrument_id)
            WHERE r.account_id={accountId} AND r.status='Active' AND r.side='Buy'
            """).SingleAsync(ct);

    internal static async Task<IReadOnlyList<OptionPositionSnapshot>> ReadAsync(QuantDeskDbContext db,
        Guid accountId, DateTime asOf, TimeSpan maxAge, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<PositionRow>($"""
            SELECT p.instrument_id AS "InstrumentId", c.underlying_id AS "UnderlyingId", c.kind AS "Kind", c.strike AS "Strike",
                   c.multiplier AS "Multiplier", c.expires_at_market_utc AS "ExpiresAtMarketUtc",
                   p.quantity AS "Quantity", p.cost_basis AS "CostBasis", p.realized_pnl AS "RealizedPnl", p.expired AS "Expired",
                   COALESCE((SELECT SUM(r.original_quantity-r.filled_quantity)::bigint FROM qd_options.reservations r
                     WHERE r.account_id=p.account_id AND r.scope_id=p.scope_id AND r.instrument_id=p.instrument_id
                       AND r.side='Sell' AND r.status='Active'),0)::bigint AS "ReservedContracts",
                   m.premium AS "MarkPremium", m.observed_at_utc AS "MarkAsOfUtc", m.market_time_utc AS "MarketTimeUtc", m.source AS "MarkSource"
            FROM qd_options.positions p JOIN qd_options.contracts c USING(scope_id,instrument_id)
            LEFT JOIN qd_options.marks m USING(scope_id,instrument_id)
            WHERE p.account_id={accountId}
            """).ToListAsync(ct);
        return rows.OrderBy(r => r.InstrumentId, StringComparer.Ordinal).Select(r =>
        {
            if (r.ReservedContracts < 0 || r.ReservedContracts > r.Quantity)
                throw new InvalidOperationException("Option reservations exceed owned contracts.");
            var (value, pnl) = OptionPortfolioValuation.Value(r.Quantity, r.Multiplier, r.CostBasis,
                r.MarkPremium, r.MarkAsOfUtc, r.MarketTimeUtc, r.ExpiresAtMarketUtc, asOf, maxAge);
            var marked = r.Quantity > 0 && value.HasValue;
            return new OptionPositionSnapshot(r.InstrumentId, r.UnderlyingId, r.Kind, r.Strike, r.Multiplier,
                r.ExpiresAtMarketUtc, r.Quantity, r.ReservedContracts, r.Quantity - r.ReservedContracts,
                r.CostBasis, r.Quantity == 0 ? null : r.CostBasis / r.Quantity / r.Multiplier, r.RealizedPnl,
                r.Expired, marked ? r.MarkPremium : null, marked ? r.MarkAsOfUtc : null, marked ? r.MarkSource : null, value, pnl);
        }).ToArray();
    }
    public sealed class PositionRow
    {
        public string InstrumentId { get; set; } = "";
        public string UnderlyingId { get; set; } = "";
        public string Kind { get; set; } = "";
        public decimal Strike { get; set; }
        public int Multiplier { get; set; }
        public DateTime ExpiresAtMarketUtc { get; set; }
        public long Quantity { get; set; }
        public long ReservedContracts { get; set; }
        public decimal CostBasis { get; set; }
        public decimal RealizedPnl { get; set; }
        public bool Expired { get; set; }
        public decimal? MarkPremium { get; set; }
        public DateTime? MarkAsOfUtc { get; set; }
        public DateTime? MarketTimeUtc { get; set; }
        public string? MarkSource { get; set; }
    }
}
