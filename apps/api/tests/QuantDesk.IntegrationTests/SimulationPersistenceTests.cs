using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Api.Simulation;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.Simulation;

namespace QuantDesk.IntegrationTests;
public sealed class SimulationPersistenceTests
{
    [Fact] public async Task Native_partial_fill_recovery_authorization_and_shared_session_accounting()
    {
        var raw=Environment.GetEnvironmentVariable("QD_TEST_CONNECTION_STRING")??throw new InvalidOperationException("QD_TEST_CONNECTION_STRING required.");
        var cs=new NpgsqlConnectionStringBuilder(raw);
        if(cs.Database!="quantdesk_test"||cs.Host is not ("127.0.0.1" or "localhost" or "::1")) throw new InvalidOperationException("Local test database only.");
        var native=Environment.GetEnvironmentVariable("QD_SIM_TEST_NATIVE");
        if(string.IsNullOrEmpty(native))
        {
            for(DirectoryInfo? dir=new DirectoryInfo(AppContext.BaseDirectory);dir!=null;dir=dir.Parent)
            {
                var candidate=Path.Combine(dir.FullName,"engines","out","build","simulation-bridge","Debug","qd_simulation_match.exe");
                if(File.Exists(candidate)){native=candidate;break;}
            }
        }
        if(string.IsNullOrEmpty(native)||!File.Exists(native)) throw new InvalidOperationException("Build the native bridge using scripts/Build-SimulationNative.ps1 before validation.");
        var matcher=new NativeSimulationMatcher(native); var store=new SimulationStore(cs.ConnectionString,matcher);
        var options=new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var host=Guid.NewGuid(); var guest=Guid.NewGuid(); var outsider=Guid.NewGuid(); var id=Guid.NewGuid();
        var personal=CompteTrading.OpenPersonal(host,10000m); var autoId=Guid.NewGuid();
        await using var db=new QuantDeskDbContext(options); await db.Database.MigrateAsync();
        try
        {
            foreach(var user in new[]{host,guest,outsider})
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO utilisateurs(id,keycloak_subject,username,created_at_utc) VALUES({user},{"sim-"+user.ToString("N")},{"sim-"+user.ToString("N")},{DateTime.UtcNow})");
            db.ComptesTrading.Add(personal); await db.SaveChangesAsync();
            var create=new CreateSimulation(id,"directional","Shared",42);
            var v=await store.Create(host,create,default);
            Assert.Equal(v.Id,(await store.Create(host,create,default)).Id);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Create(host,create with {Seed=43},default));
            await Assert.ThrowsAsync<KeyNotFoundException>(()=>store.Read(outsider,id,default));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,id,new(Guid.NewGuid(),v.Version,"start"),default));
            var joined=await store.Join(guest,id,default); Assert.Equal(2,joined.Participants);
            Assert.Equal(joined.Version,(await store.Join(guest,id,default)).Version);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Join(outsider,id,default));
            v=await store.Read(host,id,default);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(guest,id,new(Guid.NewGuid(),v.Version,"start"),default));
            v=await store.Apply(host,id,new(Guid.NewGuid(),v.Version,"start"),default);
            Assert.Equal(100.05m,v.Asks[0].Price); Assert.Equal(99.95m,v.Bids[0].Price);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,id,new(Guid.NewGuid(),v.Version,"order","Sell",1,100,"Limit"),default));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,id,new(Guid.NewGuid(),v.Version,"order","Buy",1000,100,"Limit"),default));
            var buy=new SimulationCommand(Guid.NewGuid(),v.Version,"order","Buy",30,100.05m,"Limit");
            v=await store.Apply(host,id,buy,default);
            Assert.Equal(20L,v.Account.Shares); Assert.Equal(7999m,v.Account.Cash); Assert.Equal(1000.5m,v.Account.ReservedCash); Assert.Equal(6998.5m,v.Account.AvailableCash);
            Assert.Equal(20L,Assert.Single(v.Candles).Volume); Assert.Equal(100.05m,v.Candles[0].Open);
            Assert.Equal(10L,Assert.Single(v.Orders).Open); Assert.Equal("Partially filled",v.Orders[0].Status); Assert.Equal(9999m,v.Account.Equity);
            // A new store and new process reconstruct from durable state, not an in-memory book.
            store=new SimulationStore(cs.ConnectionString,new NativeSimulationMatcher(native));
            var replay=await store.Apply(host,id,buy,default); Assert.Equal(v.Version,replay.Version); Assert.Single(replay.Executions);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,id,buy with {Quantity=31},default));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,id,new(Guid.NewGuid(),v.Version-1,"cancel-all"),default));
            // Guest sees public depth, but not another trader's order history or holdings.
            var gv=await store.Read(guest,id,default); Assert.Empty(gv.Orders); Assert.Equal(10000m,gv.Account.Cash);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(guest,id,new(Guid.NewGuid(),gv.Version,"cancel",OrderId:v.Orders[0].Id),default));
            // Whole self-cross is rejected; no partial state mutation or command receipt.
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,id,new(Guid.NewGuid(),v.Version,"order","Sell",1,100.05m,"Limit"),default));
            v=await store.Apply(host,id,new(Guid.NewGuid(),v.Version,"cancel",OrderId:v.Orders[0].Id),default); Assert.Equal(0m,v.Account.ReservedCash);
            v=await store.Apply(host,id,new(Guid.NewGuid(),v.Version,"order","Sell",10,99.95m,"ProtectedMarket"),default);
            Assert.Equal(8998.5m,v.Account.Cash); Assert.Equal(10L,v.Account.Shares); Assert.Equal(-1m,v.Account.RealizedPnl); Assert.Equal(-.5m,v.Account.UnrealizedPnl); Assert.Equal(9998.5m,v.Account.Equity);
            // A real participant-to-participant crossing uses the same native book and price-time rules.
            v=await store.Apply(host,id,new(Guid.NewGuid(),v.Version,"order","Sell",5,100.04m,"Limit"),default);
            Assert.Equal(5L,v.Account.ReservedShares);
            gv=await store.Apply(guest,id,new(Guid.NewGuid(),v.Version,"order","Buy",5,100.04m,"ProtectedMarket"),default);
            Assert.Equal(5L,gv.Account.Shares); Assert.Equal(9499.8m,gv.Account.Cash);
            v=await store.Read(host,id,default); Assert.Equal(5L,v.Account.Shares); Assert.Equal(9498.7m,v.Account.Cash); Assert.Equal(0L,v.Account.ReservedShares);
            // Two concurrent commands with one version: exactly one commits.
            var expected=v.Version;
            async Task<bool> Try(SimulationCommand cmd) {try {await store.Apply(host,id,cmd,default);return true;}catch(InvalidOperationException){return false;}}
            var results=await Task.WhenAll(Try(new(Guid.NewGuid(),expected,"pause")),Try(new(Guid.NewGuid(),expected,"pause")));
            Assert.Single(results.Where(x=>x));
            v=await store.Read(host,id,default); Assert.Equal("Paused",v.State);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,id,new(Guid.NewGuid(),v.Version,"order","Buy",1,100,"Limit"),default));
            v=await store.Apply(host,id,new(Guid.NewGuid(),v.Version,"resume"),default);
            v=await store.Apply(host,id,new(Guid.NewGuid(),v.Version,"advance"),default); Assert.Equal(1,v.Step);
            v=await store.Apply(host,id,new(Guid.NewGuid(),v.Version,"order","Buy",1,1m,"Limit"),default); Assert.Equal(1m,v.Account.ReservedCash);
            v=await store.Apply(host,id,new(Guid.NewGuid(),v.Version,"finish"),default); Assert.Equal("Completed",v.State); Assert.Empty(v.Bids);Assert.Empty(v.Asks);Assert.Equal(0m,v.Account.ReservedCash);
            Assert.Equal(v.Account.TotalPnl,v.Account.RealizedPnl+v.Account.UnrealizedPnl);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,id,new(Guid.NewGuid(),v.Version,"order","Buy",1,100,"Limit"),default));
            // Reuse the same transactional path as the server clock without wall-clock sleeps.
            var automatic=new CreateSimulation(autoId,"directional","Solo",42,25000m,5,5,"gbm-v1");
            var av=await store.Create(host,automatic,default);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Create(host,automatic with {InitialCash=26000m},default));
            av=await store.Apply(host,autoId,new(Guid.NewGuid(),av.Version,"start"),default);
            Assert.Equal(25000m,av.Account.Equity); Assert.NotNull(av.NextStepUtc);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,autoId,new(Guid.NewGuid(),av.Version,"advance"),default));
            // Backdate only this isolated test fixture's clock; the next tick is due immediately.
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE qd_simulation.sessions SET snapshot=jsonb_set(snapshot,'{{nextStepUtc}}',to_jsonb({DateTimeOffset.UtcNow.AddSeconds(-30).ToString("O")}::text)) WHERE id={autoId}");
            var dueVersion=av.Version;
            var tickResults=await Task.WhenAll(store.AdvanceDue(autoId,host,dueVersion,default),store.AdvanceDue(autoId,host,dueVersion,default));
            Assert.All(tickResults,result=>Assert.Equal(1,result.Step));
            av=await new SimulationStore(cs.ConnectionString,new NativeSimulationMatcher(native)).Read(host,autoId,default);
            Assert.Equal(1,av.Step); Assert.Equal(dueVersion+1,av.Version); Assert.Equal(25000m,av.Account.Equity);
            // An order observed before the automatic tick is revalidated under the latest row lock.
            var oldQuote=new SimulationCommand(Guid.NewGuid(),dueVersion,"order","Buy",1,1m,"Limit");
            av=await store.Apply(host,autoId,oldQuote,default); Assert.Equal(1m,av.Account.ReservedCash); Assert.Equal(1,av.Step);
            Assert.Equal(av.Version,(await store.Apply(host,autoId,oldQuote,default)).Version);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Apply(host,autoId,new(Guid.NewGuid(),dueVersion,"order","Buy",1,1m,"Limit"),default));
            av=await store.Apply(host,autoId,new(Guid.NewGuid(),av.Version,"clock",ClockSeconds:0),default); Assert.Null(av.NextStepUtc); Assert.Equal(0,av.SecondsPerStep);
            Assert.Equal(av.Version,(await store.Create(host,automatic,default)).Version);
            av=await store.Apply(host,autoId,new(Guid.NewGuid(),av.Version,"advance"),default); Assert.Equal(2,av.Step);
            av=await store.Apply(host,autoId,new(Guid.NewGuid(),av.Version,"pause"),default); Assert.Null(av.NextStepUtc);
            av=await store.Apply(host,autoId,new(Guid.NewGuid(),av.Version,"advance"),default); Assert.Equal(3,av.Step); Assert.Equal("Paused",av.State);
            av=await store.Apply(host,autoId,new(Guid.NewGuid(),av.Version,"clock",ClockSeconds:10),default); Assert.Null(av.NextStepUtc);
            av=await store.Apply(host,autoId,new(Guid.NewGuid(),av.Version,"resume"),default); Assert.NotNull(av.NextStepUtc); Assert.Equal(10,av.SecondsPerStep);
            av=await store.Apply(host,autoId,new(Guid.NewGuid(),av.Version,"finish"),default); Assert.Equal("Completed",av.State);
            await using var check=new QuantDeskDbContext(options);
            Assert.Equal(10000m,await check.ComptesTrading.Where(x=>x.Id==personal.Id).Select(x=>x.CashBalance).SingleAsync());
        }
        finally
        {
            await using var cleanup=new QuantDeskDbContext(options); await using var tx=await cleanup.Database.BeginTransactionAsync();
            await cleanup.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_simulation.sessions WHERE id={id} OR id={autoId}");
            await cleanup.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM cash_journal WHERE compte_trading_id={personal.Id}");
            await cleanup.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM positions_action WHERE compte_trading_id={personal.Id}");
            await cleanup.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM portefeuilles WHERE compte_trading_id={personal.Id}");
            await cleanup.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM comptes_trading WHERE \"Id\"={personal.Id}");
            foreach(var user in new[]{host,guest,outsider}) await cleanup.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id={user}");
            await tx.CommitAsync();
        }
    }
}
