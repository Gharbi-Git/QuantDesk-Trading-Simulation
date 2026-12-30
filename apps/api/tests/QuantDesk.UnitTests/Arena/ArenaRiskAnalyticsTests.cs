using QuantDesk.Modules.Arena.Application;
using Xunit;

namespace QuantDesk.UnitTests.Arena;
public sealed class ArenaRiskAnalyticsTests
{
    private static ArenaEquityPoint Point(long t,decimal equity)=>new(t,1000000,equity,0,equity);
    private static readonly DateTimeOffset Start=new(2026,1,1,0,0,0,TimeSpan.Zero);
    private static readonly ArenaMarketPolicy Policy=new(100,10000,10000,10000,0,42,2,3,2,2,2,20,40,10,2);
    [Fact] public void SampleDrawdownAndRisk()
    {
        var m=ArenaRiskAnalytics.Metrics([Point(0,100),Point(2,120),Point(4,90),Point(6,99)],2);
        Assert.Equal(-.01m,m.TotalReturn); Assert.Equal(.25m,m.MaximumDrawdown); Assert.Equal(3,m.FullPeriods);
        var mean=(.2-.25+.1)/3; var sd=Math.Sqrt((Math.Pow(.2-mean,2)+Math.Pow(-.25-mean,2)+Math.Pow(.1-mean,2))/2);
        Assert.Equal(sd,m.PeriodVolatility!.Value,12); Assert.Equal(mean/sd,m.PeriodSharpe!.Value,12);
    }
    [Fact] public void FlatAndInsufficientSamples()
    {
        var flat=ArenaRiskAnalytics.Metrics([Point(0,100),Point(2,100),Point(4,100)],2);
        Assert.Equal(0d,flat.PeriodVolatility!.Value); Assert.Null(flat.PeriodSharpe); Assert.Equal(0m,flat.MaximumDrawdown);
        var shortSeries=ArenaRiskAnalytics.Metrics([Point(0,100),Point(1,110)],2);
        Assert.Equal(0,shortSeries.FullPeriods); Assert.Null(shortSeries.PeriodVolatility); Assert.Null(shortSeries.PeriodSharpe);
    }
    [Fact] public void ShortFinalIntervalExcludedFromPeriodicStatistics()
    {
        var m=ArenaRiskAnalytics.Metrics([Point(0,100),Point(2,100),Point(4,100),Point(5,80)],2);
        Assert.Equal(2,m.FullPeriods); Assert.Equal(0d,m.PeriodVolatility!.Value); Assert.Null(m.PeriodSharpe);
        Assert.Equal(.2m,m.MaximumDrawdown); Assert.Equal(-.2m,m.TotalReturn);
        Assert.Throws<ArgumentException>(()=>ArenaRiskAnalytics.Metrics([Point(0,100),Point(1,100),Point(3,100)],2));
    }
    [Fact] public void ReplayUsesExclusiveExecutionCutoffAndFinalMark()
    {
        var a=ArenaFinalScoring.Value(Guid.NewGuid(),Guid.NewGuid(),1000,910,1,90,0,100);
        var b=ArenaFinalScoring.Value(Guid.NewGuid(),Guid.NewGuid(),1000,1000,0,0,0,100);
        var maker=Guid.NewGuid(); var fill=new ArenaRiskFill(Guid.NewGuid(),a.AccountId,maker,1,90,Start.AddSeconds(2).UtcTicks);
        var p=ArenaRiskAnalytics.Replay(a,b,maker,1000,10,Start,Start.AddSeconds(5),Policy,[fill]);
        Assert.Equal(4,p[0].Points.Length); Assert.Equal(0L,p[0].Points[1].Shares); Assert.Equal(1L,p[0].Points[2].Shares);
        Assert.Equal(1010m,p[0].Points[^1].Equity); Assert.Equal(.01m,p[0].Metrics.TotalReturn);
        Assert.All(p[1].Points,x=>Assert.Equal(1000m,x.Equity)); Assert.Equal(2,p[0].Metrics.FullPeriods);
    }
    [Fact] public void RejectDuplicateForeignLateAndUnfundedFills()
    {
        var a=ArenaFinalScoring.Value(Guid.NewGuid(),Guid.NewGuid(),1000,910,1,90,0,100);
        var b=ArenaFinalScoring.Value(Guid.NewGuid(),Guid.NewGuid(),1000,1000,0,0,0,100);
        var maker=Guid.NewGuid(); var f=new ArenaRiskFill(Guid.NewGuid(),a.AccountId,maker,1,90,Start.UtcTicks);
        void Run(ArenaRiskFill[] fills,long inventory=10)=>ArenaRiskAnalytics.Replay(a,b,maker,1000,inventory,Start,Start.AddSeconds(5),Policy,fills);
        Assert.Throws<InvalidOperationException>(()=>Run([f,f]));
        Assert.Throws<InvalidOperationException>(()=>Run([f with {Seller=Guid.NewGuid()}]));
        Assert.Throws<InvalidOperationException>(()=>Run([f with {ExecutedTicks=Start.AddSeconds(5).UtcTicks}]));
        Assert.Throws<InvalidOperationException>(()=>Run([f],0));
        Assert.Throws<InvalidOperationException>(()=>Run([]));
    }
}
