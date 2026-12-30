using QuantDesk.Modules.Simulation;

namespace QuantDesk.UnitTests;
public sealed class SimulationSessionTests
{
    private sealed class NoMatcher : ISimulationMatcher
    { public Task<IReadOnlyList<SimNativeFill>> MatchAsync(IReadOnlyList<SimOrder> resting,SimOrder incoming,CancellationToken ct)=>throw new InvalidOperationException("Unexpected native call."); }
    [Fact] public void Initial_empty_portfolio_and_repeatable_price_path()
    {
        var owner=Guid.NewGuid(); var first=SimulationSession.Create(Guid.NewGuid(),owner,"directional","Solo",42);
        var second=SimulationSession.Create(Guid.NewGuid(),owner,"directional","Solo",42);
        first.Validate(); second.Validate();
        Assert.Equal(10000m,first.Account(owner).Equity); Assert.Equal(0L,first.Account(owner).Shares);
        for(int i=0;i<=30;i++){first.Step=i;second.Step=i;Assert.Equal(first.Reference,second.Reference);}
    }
    [Fact] public async Task Host_only_and_closed_session_rejects_mutation()
    {
        var host=Guid.NewGuid(); var guest=Guid.NewGuid(); var s=SimulationSession.Create(Guid.NewGuid(),host,"inventory","Shared",42);
        s.Join(guest); s.Validate();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>s.ApplyAsync(guest,new(Guid.NewGuid(),s.Version,"start"),new NoMatcher(),default));
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"finish"),new NoMatcher(),default);
        Assert.Equal("Completed",s.State); Assert.Equal(10000m,s.Account(guest).Equity);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"order","Buy",1,100,"Limit"),new NoMatcher(),default));
    }
    private sealed class EmptyPlanMatcher : ISimulationMatcher
    {
        public Task<IReadOnlyList<SimNativeFill>> MatchAsync(IReadOnlyList<SimOrder> resting,SimOrder incoming,CancellationToken ct)
        {
            // Fixture only: an untouched maker ladder cannot cross itself.
            Assert.DoesNotContain(resting,o=>o.Side!=incoming.Side&&(incoming.Side=="Buy"?o.Price<=incoming.Price:o.Price>=incoming.Price));
            return Task.FromResult<IReadOnlyList<SimNativeFill>>(Array.Empty<SimNativeFill>());
        }
    }
    [Fact] public async Task Clock_completes_and_cancels_the_resting_book()
    {
        var owner=Guid.NewGuid(); var s=SimulationSession.Create(Guid.NewGuid(),owner,"execution","Solo",42); var matcher=new EmptyPlanMatcher();
        await s.ApplyAsync(owner,new(Guid.NewGuid(),s.Version,"start"),matcher,default);
        for(int i=0;i<30;i++) await s.ApplyAsync(owner,new(Guid.NewGuid(),s.Version,"advance"),matcher,default);
        Assert.Equal("Completed",s.State); Assert.Equal(30,s.Step); Assert.Empty(s.View(owner).Asks); Assert.Empty(s.View(owner).Bids);
        Assert.Equal(10000m,s.Account(owner).Equity);
    }

    [Fact] public async Task Configurable_capital_and_server_clock_are_fenced_and_complete()
    {
        var host=Guid.NewGuid(); var s=SimulationSession.Create(Guid.NewGuid(),host,"directional","Solo",42,25000m,5,5,"gbm-v1");
        var matcher=new EmptyPlanMatcher(); var now=new DateTimeOffset(2026,12,7,12,0,0,TimeSpan.Zero);
        Assert.Equal(25000m,s.Account(host).Cash); Assert.Equal(5,s.TotalSteps); Assert.Equal(100m,s.Reference);
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"start"),matcher,default,now);
        Assert.Equal<DateTimeOffset?>(now.AddSeconds(5),s.NextStepUtc);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"advance"),matcher,default,now.AddSeconds(4),true));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"advance"),matcher,default,now.AddSeconds(5)));
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"advance"),matcher,default,now.AddSeconds(5),true);
        Assert.Equal(1,s.Step);
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"pause"),matcher,default,now.AddSeconds(6)); Assert.Null(s.NextStepUtc);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"advance"),matcher,default,now.AddSeconds(100),true));
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"resume"),matcher,default,now.AddSeconds(100));
        Assert.Equal<DateTimeOffset?>(now.AddSeconds(105),s.NextStepUtc);
        // Overdue ticks do not catch up multiple elapsed minutes in a single command.
        for(int i=0;i<4;i++) await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"advance"),matcher,default,now.AddSeconds(120+i*5),true);
        Assert.Equal("Completed",s.State); Assert.Equal(5,s.Step); Assert.Null(s.NextStepUtc);
        Assert.Equal(25000m,s.Account(host).Equity); Assert.Empty(s.View(host).Bids); Assert.Empty(s.View(host).Candles);
    }
    [Theory]
    [InlineData("bounded-walk-v1")][InlineData("gbm-v1")][InlineData("log-ou-v1")]
    public void Models_are_seeded_and_open_at_100(string model)
    {
        var owner=Guid.NewGuid(); var a=SimulationSession.Create(Guid.NewGuid(),owner,"inventory","Solo",42,1000m,60,0,model);
        var b=SimulationSession.Create(Guid.NewGuid(),owner,"inventory","Solo",42,1000m,60,0,model);
        Assert.Equal(100m,a.ReferenceAt(0));
        for(int i=0;i<=60;i++){Assert.Equal(a.ReferenceAt(i),b.ReferenceAt(i));Assert.InRange(a.ReferenceAt(i),.10m,9999.90m);}
    }
    [Fact] public void Legacy_snapshot_keeps_manual_clock_and_original_capital()
    {
        var owner=Guid.NewGuid(); var s=SimulationSession.Create(Guid.NewGuid(),owner,"directional","Solo",42);
        var json=System.Text.Json.JsonSerializer.SerializeToNode(s,new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web){IgnoreReadOnlyProperties=true})!.AsObject();
        foreach(var key in new[]{"initialCash","configuredSteps","secondsPerStep","nextStepUtc"})json.Remove(key);
        var read=System.Text.Json.JsonSerializer.Deserialize<SimulationSession>(json.ToJsonString(),new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        read.Validate(); Assert.Equal(10000m,read.InitialCash);Assert.Equal(30,read.TotalSteps);Assert.Equal(0,read.SecondsPerStep);Assert.Null(read.NextStepUtc);
        Assert.False(SimulationSession.ValidConfiguration(99,30,5,"gbm-v1"));Assert.False(SimulationSession.ValidConfiguration(100,61,5,"gbm-v1"));Assert.False(SimulationSession.ValidConfiguration(100,30,1,"gbm-v1"));
    }
    [Fact] public async Task Host_switches_clock_and_steps_while_paused_without_restarting()
    {
        var host=Guid.NewGuid(); var guest=Guid.NewGuid(); var s=SimulationSession.Create(Guid.NewGuid(),host,"directional","Shared",42,25000m,5,5);
        s.Join(guest); var matcher=new EmptyPlanMatcher(); var now=DateTimeOffset.UtcNow;
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"start"),matcher,default,now);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>s.ApplyAsync(guest,new(Guid.NewGuid(),s.Version,"clock",ClockSeconds:0),matcher,default,now));
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"clock",ClockSeconds:0),matcher,default,now);
        Assert.Equal(5,s.SecondsPerStep); Assert.Equal(0,s.View(host).SecondsPerStep); Assert.Null(s.NextStepUtc);
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"advance"),matcher,default,now); Assert.Equal(1,s.Step);
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"clock",ClockSeconds:10),matcher,default,now); Assert.Equal<DateTimeOffset?>(now.AddSeconds(10),s.NextStepUtc);
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"pause"),matcher,default,now);
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"advance"),matcher,default,now); Assert.Equal(2,s.Step); Assert.Equal("Paused",s.State); Assert.Null(s.NextStepUtc);
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"resume"),matcher,default,now); Assert.Equal<DateTimeOffset?>(now.AddSeconds(10),s.NextStepUtc);
        var v=s.Version; await s.ApplyAsync(host,new(Guid.NewGuid(),v,"advance"),matcher,default,now.AddSeconds(10),true);
        Assert.True(s.CanUseClockUpdatedVersion(new(Guid.NewGuid(),v,"order","Buy",1,1,"Limit")));
        Assert.False(s.CanUseClockUpdatedVersion(new(Guid.NewGuid(),v-1,"order")));
        Assert.False(s.CanUseClockUpdatedVersion(new(Guid.NewGuid(),v,"advance")));
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"pause"),matcher,default,now.AddSeconds(11));
        Assert.False(s.CanUseClockUpdatedVersion(new(Guid.NewGuid(),v,"order")));
    }
    [Fact] public void Old_command_receipts_keep_the_same_serialized_shape()
    {
        var id=Guid.NewGuid(); var opts=new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web){IgnoreReadOnlyProperties=true};
        var old=new { requestId=id,expectedVersion=1L,action="pause",side=(string?)null,quantity=(long?)null,price=(decimal?)null,policy=(string?)null,orderId=(Guid?)null };
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(old,new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),System.Text.Json.JsonSerializer.Serialize(new SimulationCommand(id,1,"pause"),opts));
    }
    // Test-only matching fixture; production matching remains the C++ bridge.
    private sealed class ProjectionMatcher : ISimulationMatcher
    {
        public Task<IReadOnlyList<SimNativeFill>> MatchAsync(IReadOnlyList<SimOrder> resting,SimOrder incoming,CancellationToken ct)
        {
            var compatible=resting.Where(o=>o.Side!=incoming.Side&&(incoming.Side=="Buy"?o.Price<=incoming.Price:o.Price>=incoming.Price));
            var ranked=incoming.Side=="Buy"?compatible.OrderBy(o=>o.Price):compatible.OrderByDescending(o=>o.Price);
            var fills=new List<SimNativeFill>(); var remaining=incoming.Quantity;
            foreach(var order in ranked){if(remaining==0)break;Assert.NotEqual(incoming.Owner,order.Owner);var quantity=Math.Min(remaining,order.Open);fills.Add(new(order.Id,quantity,order.Price));remaining-=quantity;}
            return Task.FromResult<IReadOnlyList<SimNativeFill>>(fills);
        }
    }
    [Fact] public async Task Chart_tape_retains_early_public_prints_and_reconciles_with_candle_volume()
    {
        var host=Guid.NewGuid();var s=SimulationSession.Create(Guid.NewGuid(),host,"directional","Solo",42,10000m,60,0);
        var matcher=new ProjectionMatcher();
        await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"start"),matcher,default);
        for(int i=0;i<51;i++){
            var v=s.View(host);
            await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"order","Buy",1,v.Asks[0].Price,"Limit"),matcher,default);
            v=s.View(host);
            await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"order","Sell",1,v.Bids[0].Price,"Limit"),matcher,default);
            await s.ApplyAsync(host,new(Guid.NewGuid(),s.Version,"advance"),matcher,default);
        }
        var result=s.View(host);Assert.Equal(102,result.Tape.Length);Assert.Equal(1L,result.Tape[^1].Sequence);
        Assert.Equal(result.Candles.Sum(c=>c.Volume),result.Tape.Sum(t=>t.Quantity));Assert.Equal(result.Tape.Length,result.Executions.Length);
        Assert.Equal(0L,result.Account.Shares);Assert.Equal(result.Account.Cash,result.Account.Equity);
    }
}
