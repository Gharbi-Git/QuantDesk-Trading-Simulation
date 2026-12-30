using QuantDesk.Modules.Arena.Application;
using Xunit;

namespace QuantDesk.UnitTests.Arena;
public sealed class ArenaFinalScoringTests
{
    private static ArenaPlayerScore Score(decimal cash, long shares, decimal basis, decimal realized, decimal mark=100m) =>
        ArenaFinalScoring.Value(Guid.NewGuid(),Guid.NewGuid(),1000m,cash,shares,basis,realized,mark);
    [Fact] public void MarkToMarketProfit()
    {
        var s=Score(820m,2,180m,0m);
        Assert.Equal(200m,s.MarketValue); Assert.Equal(20m,s.UnrealizedPnl);
        Assert.Equal(1020m,s.FinalEquity); Assert.Equal(20m,s.TotalPnl); Assert.Equal(.02m,s.ReturnFraction);
    }
    [Fact] public void RealizedAndUnrealizedCombine()
    {
        var s=Score(890m,1,90m,-20m);
        Assert.Equal(-20m,s.RealizedPnl); Assert.Equal(10m,s.UnrealizedPnl);
        Assert.Equal(-10m,s.TotalPnl); Assert.Equal(-.01m,s.ReturnFraction);
    }
    [Fact] public void ExactDrawAndSubCentWinner()
    {
        var a=Score(1000m,0,0m,0m); var b=Score(900m,1,100m,0m);
        Assert.Null(ArenaFinalScoring.Winner(a,b));
        var c=Score(1000.0001m,0,0m,.0001m);
        Assert.Equal<Guid?>(c.CompetitorId,ArenaFinalScoring.Winner(a,c));
        Assert.Equal<Guid?>(c.CompetitorId,ArenaFinalScoring.Winner(c,b));
    }
    [Fact] public void FullySoldPositionKeepsRealizedPnl()
    {
        var s=Score(975m,0,0m,-25m);
        Assert.Equal(0m,s.UnrealizedPnl); Assert.Equal(-25m,s.TotalPnl);
    }
    [Fact] public void RejectUnreconciledOrInvalidFinancialInputs()
    {
        Assert.Throws<InvalidOperationException>(()=>Score(1000m,1,90m,0m));
        Assert.Throws<ArgumentException>(()=>Score(1000m,0,1m,0m));
        Assert.Throws<ArgumentException>(()=>Score(1000m,0,0m,0m,0m));
        Assert.Throws<ArgumentException>(()=>Score(-1m,0,0m,0m));
        var a=Score(1000m,0,0m,0m);
        Assert.Throws<ArgumentException>(()=>ArenaFinalScoring.Winner(a,a));
        Assert.Throws<ArgumentException>(()=>ArenaFinalScoring.Winner(a,Score(1000m,0,0m,0m,101m)));
    }
}
