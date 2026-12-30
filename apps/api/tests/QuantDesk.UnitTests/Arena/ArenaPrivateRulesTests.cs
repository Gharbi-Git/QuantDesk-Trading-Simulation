using QuantDesk.Modules.Arena.Application;

namespace QuantDesk.UnitTests.Arena;

public sealed class ArenaPrivateRulesTests
{
    [Fact] public void CatalogContainsNineDistinctReviewedPresets()
    {
        var presets = ArenaPrivateRules.Catalog();
        Assert.Equal(9,presets.Length);
        Assert.Equal(9,presets.Select(p=>p.Version).Distinct().Count());
        Assert.All(presets,p=> { Assert.Contains(p.StartingCash,new[]{5000m,10000m,25000m}); Assert.Contains(p.TradingDuration.TotalMinutes,new[]{5d,10d,15d}); });
    }
    [Fact] public void DefaultVersionAndTermsStayCompatible()
    {
        var d=ArenaPrivateRules.Default(); var p=ArenaPrivateRules.Catalog().Single(x=>x.Version==d.Version);
        Assert.Equal("arena-pvp-local-v1",p.Version); Assert.Equal(10000m,p.StartingCash); Assert.Equal(TimeSpan.FromMinutes(5),p.TradingDuration);
    }
    [Fact] public void UnknownAndForgedVersionsAreNotReviewed()
    {
        Assert.False(ArenaPrivateRules.Contains(null)); Assert.False(ArenaPrivateRules.Contains("arena-pvp-private-v1-60m-999999")); Assert.True(ArenaPrivateRules.Contains(ArenaPrivateRules.DefaultVersion));
    }
    [Fact] public void ReviewedPresetsFitCurrentNativeCommandBudget()
    {
        var policy=new ArenaMarketPolicy(100,10000,8500,11500,12,1,5,5,2,2,20,500,1000,25,2);
        var start=DateTimeOffset.UnixEpoch;
        Assert.All(ArenaPrivateRules.Catalog(),p=> { var end=start+p.TradingDuration; long ticks=1L+policy.StepAt(start,end,end.AddTicks(-1)); Assert.True(1+4L*policy.Levels*ticks+256<=2048); });
    }
}
