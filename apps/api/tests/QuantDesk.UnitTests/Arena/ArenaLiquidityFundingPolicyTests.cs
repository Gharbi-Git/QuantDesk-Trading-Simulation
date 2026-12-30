using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.UnitTests.Arena;

public sealed class ArenaLiquidityFundingPolicyTests
{
    private static ArenaLiquidityFundingPolicy Valid()=>new("maker-v1","AAPL",100000m,500,100m);
    [Fact] public void ValidAndExactNativeAmounts()
    {
        Valid().Validate();
        (Valid() with {OpeningCash=922337203685477.58m,OpeningQuantity=1,OpeningPrice=ArenaLiquidityFundingPolicy.NativeMoneyMax}).Validate();
    }
    [Fact] public void RejectsInvalidCashAndPricePrecision()
    {
        Assert.Throws<ArgumentException>(()=>(Valid() with {OpeningCash=0m}).Validate());
        Assert.Throws<ArgumentException>(()=>(Valid() with {OpeningCash=1.001m}).Validate());
        Assert.Throws<ArgumentException>(()=>(Valid() with {OpeningPrice=1.00001m}).Validate());
        Assert.Throws<ArgumentException>(()=>(Valid() with {OpeningPrice=0m}).Validate());
    }
    [Fact] public void RejectsInventoryAndNativeRangeOverflow()
    {
        Assert.Throws<ArgumentException>(()=>(Valid() with {OpeningQuantity=0}).Validate());
        Assert.Throws<ArgumentException>(()=>(Valid() with {OpeningQuantity=1_000_000_001}).Validate());
        Assert.Throws<ArgumentException>(()=>(Valid() with {OpeningCash=922337203685477.59m}).Validate());
        Assert.Throws<ArgumentException>(()=>(Valid() with {OpeningQuantity=2,OpeningPrice=ArenaLiquidityFundingPolicy.NativeMoneyMax}).Validate());
    }
    [Fact] public void RejectsNonCanonicalConfiguration()
    {
        Assert.Throws<ArgumentException>(()=>(Valid() with {Version=" maker-v1"}).Validate());
        Assert.Throws<ArgumentException>(()=>(Valid() with {InstrumentId=""}).Validate());
        Assert.Throws<ArgumentException>(()=>(Valid() with {InstrumentId=new string('A',129)}).Validate());
    }
}
