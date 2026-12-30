namespace QuantDesk.Modules.Options.Application;

/// <summary>Market marks are supplied by a trusted adapter, not derived from fixture data or acquisition cost.</summary>
public sealed record OptionPositionSnapshot(string InstrumentId, string UnderlyingId, string Kind,
    decimal Strike, int Multiplier, DateTime ExpiresAtMarketUtc, long Quantity, long ReservedContracts,
    long AvailableContracts, decimal CostBasis, decimal? AveragePremium, decimal RealizedPnl, bool Expired,
    decimal? MarkPremium, DateTime? MarkAsOfUtc, string? MarkSource, decimal? MarketValue, decimal? UnrealizedPnl);
public static class OptionPortfolioValuation
{
    public static (decimal? MarketValue, decimal? UnrealizedPnl) Value(long quantity, int multiplier,
        decimal costBasis, decimal? premium, DateTime? observedAtUtc, DateTime? marketTimeUtc,
        DateTime expiryMarketUtc, DateTime asOfUtc, TimeSpan maxAge)
    {
        if (quantity < 0 || multiplier <= 0 || costBasis < 0 || (quantity == 0 && costBasis != 0) ||
            asOfUtc.Kind != DateTimeKind.Utc || expiryMarketUtc.Kind != DateTimeKind.Utc || maxAge <= TimeSpan.Zero)
            throw new ArgumentException("Invalid option valuation inputs.");
        if (quantity == 0) return (0m, 0m);
        if (premium is not decimal mark || mark < 0 || observedAtUtc is not DateTime observed ||
            observed.Kind != DateTimeKind.Utc || observed > asOfUtc || asOfUtc - observed > maxAge ||
            marketTimeUtc is not DateTime market || market.Kind != DateTimeKind.Utc || market >= expiryMarketUtc)
            return (null, null);
        var value = checked(quantity * (decimal)multiplier * mark);
        return (value, checked(value - costBasis));
    }
}
