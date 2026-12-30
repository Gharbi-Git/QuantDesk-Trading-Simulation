namespace QuantDesk.Modules.Arena.Application;

public sealed record ArenaPlayerScore(Guid CompetitorId, Guid AccountId, decimal StartingCash,
    decimal Cash, long Shares, decimal CostBasis, decimal RealizedPnl, decimal MarkPrice,
    decimal MarketValue, decimal UnrealizedPnl, decimal FinalEquity, decimal TotalPnl, decimal ReturnFraction);

/// <summary>Cash-only opening portfolio, long-only, single instrument, no fees. Exact equity
/// determines rank; display rounding is never a tie breaker.</summary>
public static class ArenaFinalScoring
{
    public const string Version = "arena-final-equity-v1";
    public static ArenaPlayerScore Value(Guid competitor, Guid account, decimal startingCash,
        decimal cash, long shares, decimal costBasis, decimal realizedPnl, decimal mark)
    {
        if (competitor == Guid.Empty || account == Guid.Empty || startingCash <= 0 || cash < 0 ||
            shares < 0 || costBasis < 0 || (shares == 0 ? costBasis != 0 : costBasis == 0) || mark <= 0)
            throw new ArgumentException("Invalid cash-only Arena portfolio.");
        var marketValue = checked(shares * mark);
        var unrealized = checked(marketValue - costBasis);
        var equity = checked(cash + marketValue);
        var pnl = checked(equity - startingCash);
        if (pnl != checked(realizedPnl + unrealized))
            throw new InvalidOperationException("Arena P&L does not reconcile with equity change.");
        return new(competitor,account,startingCash,cash,shares,costBasis,realizedPnl,mark,
            marketValue,unrealized,equity,pnl,pnl/startingCash);
    }
    // Equal funding is required. A null winner is an exact draw, not an unresolved result.
    public static Guid? Winner(ArenaPlayerScore first, ArenaPlayerScore second)
    {
        if (first.CompetitorId == second.CompetitorId || first.AccountId == second.AccountId ||
            first.StartingCash != second.StartingCash || first.MarkPrice != second.MarkPrice)
            throw new ArgumentException("Comparable, distinct Arena competitors required.");
        return first.FinalEquity == second.FinalEquity ? null :
            first.FinalEquity > second.FinalEquity ? first.CompetitorId : second.CompetitorId;
    }
}
