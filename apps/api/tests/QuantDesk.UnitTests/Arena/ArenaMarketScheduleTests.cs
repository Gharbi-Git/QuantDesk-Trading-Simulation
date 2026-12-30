using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using Xunit;

namespace QuantDesk.UnitTests.Arena;
public sealed class ArenaMarketScheduleTests
{
    private static ArenaMarketPolicy Policy()=>new(100,100,90,110,3,42,2,3,2,3,10,50,100,10,2);
    [Fact] public void NativeReferenceGoldenVector()
    {
        Assert.Equal(new long[]{10000,10200,10400,10100,10000,10300,10400,10300},Enumerable.Range(0,8).Select(Policy().ReferenceAt));
        Assert.Equal(10000, (Policy() with {MaxMoveTicks=0}).ReferenceAt(99999));
    }
    [Fact] public void NativeQuoteGoldenVector()
    {
        var plan=Policy().Plan(0,1000000,50,50);
        Assert.Equal(new long[]{9700,9500,9300,10300,10500,10700},plan.Select(q=>q.PriceUnits));
        Assert.All(plan,q=>Assert.Equal(10,q.Quantity));
        Assert.Equal(285000,plan.Where(q=>q.Side==EquityReservationSide.Buy).Sum(q=>q.PriceUnits*q.Quantity));
        Assert.Equal(9900,Policy().Plan(0,1000000,30,30)[0].PriceUnits);
    }
    [Fact] public void BudgetAndExposure()
    {
        var plan=Policy().Plan(0,9500*2+9300,95,3);
        Assert.Equal(3,plan.Where(q=>q.Side==EquityReservationSide.Buy).Sum(q=>q.Quantity));
        Assert.Equal(3,plan.Where(q=>q.Side==EquityReservationSide.Sell).Sum(q=>q.Quantity));
        Assert.Empty(Policy().Plan(0,0,0,0));
        Assert.DoesNotContain(Policy().Plan(0,1000000,100,100),q=>q.Side==EquityReservationSide.Buy);
    }
    [Fact] public void ExactScheduleBoundaries()
    {
        var start=DateTimeOffset.UnixEpoch; var end=start.AddSeconds(5); var p=Policy();
        Assert.Equal(0,p.StepAt(start,end,start)); Assert.Equal(0,p.StepAt(start,end,start.AddSeconds(2).AddTicks(-1)));
        Assert.Equal(1,p.StepAt(start,end,start.AddSeconds(2))); Assert.Equal(2,p.StepAt(start,end,end.AddTicks(-1)));
        Assert.Throws<InvalidOperationException>(()=>p.StepAt(start,end,end));
        Assert.Throws<InvalidOperationException>(()=>p.StepAt(start,end,start.AddTicks(-1)));
        Assert.Throws<ArgumentException>(()=>p.StepAt(start,start.AddSeconds(200001),start));
    }
    [Fact] public void InvalidConfigurationsAndSnapshots()
    {
        Assert.Throws<ArgumentException>(()=>(Policy() with {MaxSkewTicks=3}).Validate());
        Assert.Throws<ArgumentException>(()=>Policy().Plan(0,-1,50,50));
        Assert.Throws<ArgumentException>(()=>Policy().Plan(0,0,50,51));
        Assert.Throws<ArgumentOutOfRangeException>(()=>Policy().ReferenceAt(100000));
    }
}
