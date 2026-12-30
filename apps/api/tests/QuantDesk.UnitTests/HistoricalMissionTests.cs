using QuantDesk.Modules.Academy;
namespace QuantDesk.UnitTests;
public sealed class HistoricalMissionTests
{
    [Fact] public void Every_event_generates_bounded_scenarios_and_consistent_counterfactuals(){
        Assert.Equal(10,HistoricalMissions.Events.Distinct().Count());
        foreach(var e in HistoricalMissions.Events){
            var values=new HashSet<decimal>();
            for(var seed=1;seed<=40;seed++){
                var s=HistoricalMissions.Create(e,seed);var b=s.Brief;values.Add(b.Capital);
                Assert.InRange(b.Capital,50000m,200000m);Assert.InRange(b.CashNeed,b.Capital*.15m,b.Capital*.60m);
                var r=HistoricalMissions.Evaluate(s,50);var c=r.Comparisons;
                Assert.Equal(new[]{0,50,100},c.Select(x=>x.Allocation));Assert.Equal(b.Capital,c[0].FinalValue);Assert.Equal(0m,c[0].CashGap);
                Assert.Equal(b.CashNeed,c[2].CashGap);Assert.InRange(Math.Abs(c[1].FinalValue-(c[0].FinalValue+c[2].FinalValue)/2),0m,.01m);
                Assert.All(c,x=>Assert.InRange(x.SnapshotDrawdownPercent,0m,100m));
                Assert.Equal(c,HistoricalMissions.Evaluate(s,100).Comparisons);
                Assert.True(c[2].StressValue<b.Capital);
            }
            Assert.True(values.Count>1);
        }
        Assert.Throws<ArgumentException>(()=>HistoricalMissions.Create("unknown"));
        Assert.Throws<ArgumentException>(()=>HistoricalMissions.Evaluate(HistoricalMissions.Create("rates-2022"),51));
    }
    [Fact] public void Three_distinct_profiles_per_event_and_deadline(){
        var now=new DateTimeOffset(2026,12,9,0,0,0,TimeSpan.Zero);
        foreach(var e in HistoricalMissions.Events){
            var generated=HistoricalMissions.ProfileIds.Select(p=>HistoricalMissions.CreateForProfile(e,p,10,now,42)).ToArray();
            Assert.Equal(3,generated.Select(s=>s.Brief.MissionTitle).Distinct().Count());
            Assert.Equal(3,generated.Select(s=>s.Brief.Role).Distinct().Count());
            Assert.True(generated[0].Brief.CashNeed>=generated[0].Brief.Capital*.55m);
            Assert.NotNull(generated[1].Brief.DrawdownBudget);Assert.Equal(50,generated[2].Brief.MinimumExposure);
            foreach(var s in generated){Assert.Equal(now.AddMinutes(10),s.Brief.DeadlineUtc);Assert.False(HistoricalMissions.Expired(s.Brief,now.AddSeconds(599)));Assert.True(HistoricalMissions.Expired(s.Brief,now.AddMinutes(10)));var r=HistoricalMissions.Evaluate(s,25);Assert.Equal(new[]{0,25,50,75,100},r.Comparisons.Select(x=>x.Allocation));Assert.All(r.Comparisons,x=>Assert.NotNull(x.MeetsMandate));}
            Assert.False(HistoricalMissions.Evaluate(generated[2],0).Comparisons[0].MeetsMandate!.Value);
        }
        Assert.Throws<ArgumentException>(()=>HistoricalMissions.CreateForProfile("rates-2022","liquidity",20,now));
        Assert.Throws<ArgumentException>(()=>HistoricalMissions.CreateForProfile("rates-2022","bad",10,now));
        Assert.False(HistoricalMissions.Expired(HistoricalMissions.Create("rates-2022").Brief,now));
    }
    [Fact] public void Fixed_rate_and_equity_models_match_independent_values(){
        var b=new MissionBrief(Guid.NewGuid(),"rates-2022","manager","bonds","bond",100000m,30000m,10,2m,1);
        var r=HistoricalMissions.Evaluate(new(b,200m,100m,0m),50);
        var expected=(decimal)Math.Pow(1.02/1.03,10)*100000m;
        Assert.InRange(Math.Abs(r.Comparisons[2].FinalValue-expected),0m,.01m);
        var e=b with {Kind="equity"};var q=HistoricalMissions.Evaluate(new(e,20m,25m,0m),50);
        Assert.Equal(90000m,q.Comparisons[1].StressValue);Assert.Equal(100000m,q.Comparisons[1].FinalValue);Assert.Equal(10m,q.Comparisons[1].SnapshotDrawdownPercent);
    }
}
