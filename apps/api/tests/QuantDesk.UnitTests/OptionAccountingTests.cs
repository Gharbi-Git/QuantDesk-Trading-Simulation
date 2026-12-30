using QuantDesk.Modules.Options.Domain;
using QuantDesk.Modules.Options.Application;

namespace QuantDesk.UnitTests;
public sealed class OptionAccountingTests
{
    private static readonly DateTime T = new(2030,1,1,0,0,0,DateTimeKind.Utc);
    private static OptionTerms Terms(OptionKind kind = OptionKind.Call) => new(Guid.NewGuid(), "test-contract", "test-underlying", kind, 100m,100,T.AddDays(30));
    private static OptionInstruction Event(OptionTerms t, OptionEventKind kind, Guid? order = null, long qty = 0, decimal price = 0m, DateTime? time = null) => new(Guid.NewGuid(),t.ScopeId,t.InstrumentId,kind,time ?? T,order,qty,price);
    [Fact] public void Multiplier_and_partial_buy_release_price_improvement()
    {
        var t = Terms(); var id = Guid.NewGuid(); var h = OptionHolding.Empty;
        var reserve = OptionAccountingRules.Apply(t,h,null,Event(t,OptionEventKind.ReserveBuy,id,2,4m),10000,0,0,0);
        Assert.Equal(800m,OptionAccountingRules.ReservedCash(t,reserve.Reservation!));
        var fill = OptionAccountingRules.Apply(t,h,reserve.Reservation,Event(t,OptionEventKind.Fill,id,1,3m),10000,800,0,1);
        Assert.Equal(-300m,fill.CashDelta); Assert.Equal(1L,fill.Holding.Quantity); Assert.Equal(300m,fill.Holding.CostBasis);
        Assert.Equal(400m,OptionAccountingRules.ReservedCash(t,fill.Reservation!));
        var release = OptionAccountingRules.Apply(t,fill.Holding,fill.Reservation,Event(t,OptionEventKind.Release,id),9700,400,0,1);
        Assert.Equal(0m,OptionAccountingRules.ReservedCash(t,release.Reservation!)); Assert.Equal(fill.Holding,release.Holding);
    }
    [Fact] public void Sale_allocates_weighted_cost_and_cannot_oversell()
    {
        var t=Terms(); var h=new OptionHolding(3,1000,0); var id=Guid.NewGuid();
        Assert.Throws<InvalidOperationException>(()=>OptionAccountingRules.Apply(t,h,null,Event(t,OptionEventKind.ReserveSell,id,3,5),1000,0,1,1));
        var r=OptionAccountingRules.Apply(t,h,null,Event(t,OptionEventKind.ReserveSell,id,1,5),1000,0,0,0).Reservation;
        var sale=OptionAccountingRules.Apply(t,h,r,Event(t,OptionEventKind.Fill,id,1,5),1000,0,1,1);
        Assert.Equal(500m,sale.CashDelta); Assert.Equal(666.66666667m,sale.Holding.CostBasis); Assert.Equal(166.66666667m,sale.Holding.RealizedPnl);
    }
    [Theory] [InlineData(OptionKind.Call,110,1000)] [InlineData(OptionKind.Put,90,1000)] [InlineData(OptionKind.Call,90,0)] [InlineData(OptionKind.Put,110,0)]
    public void Expiration_credits_intrinsic_value_once_and_closes(OptionKind kind,int price,int expected)
    {
        var t=Terms(kind); var h=new OptionHolding(1,300,0); var e=Event(t,OptionEventKind.Expire,price:price,time:t.ExpiresAtMarketUtc);
        var closed=OptionAccountingRules.Apply(t,h,null,e,9700,0,0,0);
        Assert.Equal((decimal)expected,closed.CashDelta); Assert.Equal(expected-300m,closed.Holding.RealizedPnl); Assert.True(closed.Holding.Expired); Assert.Equal(0L,closed.Holding.Quantity);
        Assert.Throws<InvalidOperationException>(()=>OptionAccountingRules.Apply(t,closed.Holding,null,e,9700+expected,0,0,0));
        Assert.Throws<InvalidOperationException>(()=>OptionAccountingRules.Apply(t,h,null,e,9700,100,0,1));
    }
    [Fact] public void Stock_holds_reduce_option_buying_power_and_expired_contracts_reject_orders()
    {
        var t=Terms(); var e=Event(t,OptionEventKind.ReserveBuy,Guid.NewGuid(),2,3);
        Assert.Throws<InvalidOperationException>(()=>OptionAccountingRules.Apply(t,OptionHolding.Empty,null,e,1000,500,0,0));
        Assert.Throws<InvalidOperationException>(()=>OptionAccountingRules.Apply(t,OptionHolding.Empty,null,e with {MarketTimeUtc=t.ExpiresAtMarketUtc},1000,0,0,0));
    }
    [Fact] public void Missing_and_stale_marks_are_not_cost_basis_and_zero_is_a_valid_mark()
    {
        var t=Terms(); var expiry=t.ExpiresAtMarketUtc;
        Assert.Null(OptionPortfolioValuation.Value(2,100,600,null,null,null,expiry,T,TimeSpan.FromHours(1)).MarketValue);
        Assert.Null(OptionPortfolioValuation.Value(2,100,600,4.5m,T.AddHours(-2),T,expiry,T,TimeSpan.FromHours(1)).MarketValue);
        Assert.Equal((900m,300m), (OptionPortfolioValuation.Value(2,100,600,4.5m,T,T,expiry,T,TimeSpan.FromHours(1)).MarketValue!.Value,OptionPortfolioValuation.Value(2,100,600,4.5m,T,T,expiry,T,TimeSpan.FromHours(1)).UnrealizedPnl!.Value));
        Assert.Equal(-600m,OptionPortfolioValuation.Value(2,100,600,0m,T,T,expiry,T,TimeSpan.FromHours(1)).UnrealizedPnl);
    }
}
