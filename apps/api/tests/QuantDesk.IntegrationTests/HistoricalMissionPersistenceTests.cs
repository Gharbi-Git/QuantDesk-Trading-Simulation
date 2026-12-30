using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Api.Academy;
using QuantDesk.Modules.Infrastructure.Persistence;
namespace QuantDesk.IntegrationTests;
public sealed class HistoricalMissionPersistenceTests
{
    [Fact] public async Task Missions_are_private_durable_and_commit_once(){
        var raw=Environment.GetEnvironmentVariable("QD_TEST_CONNECTION_STRING")??throw new InvalidOperationException("QD_TEST_CONNECTION_STRING required.");var cs=new NpgsqlConnectionStringBuilder(raw);
        if(cs.Database!="quantdesk_test"||cs.Host is not ("127.0.0.1" or "localhost" or "::1"))throw new InvalidOperationException("Local test database only.");
        var owner=Guid.NewGuid();var other=Guid.NewGuid();var options=new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs.ConnectionString).Options;
        await using var db=new QuantDeskDbContext(options);await db.Database.MigrateAsync();
        try{
            foreach(var id in new[]{owner,other})await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO utilisateurs(id,keycloak_subject,username,created_at_utc) VALUES({id},{"mission-"+id.ToString("N")},{"mission-"+id.ToString("N")},{DateTime.UtcNow})");
            var store=new HistoricalMissionStore(cs.ConnectionString);var brief=await store.Start(owner,new("pandemic-2020"),default);
            var before=Assert.Single(await store.History(owner,default));Assert.Equal(brief,before.Brief);Assert.Null(before.Report);
            Assert.Empty(await store.History(other,default));await Assert.ThrowsAsync<KeyNotFoundException>(()=>store.Commit(other,brief.Id,new(50),default));
            var pair=await Task.WhenAll(store.Commit(owner,brief.Id,new(50),default),store.Commit(owner,brief.Id,new(50),default));Assert.Equal(pair[0].Comparisons,pair[1].Comparisons);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Commit(owner,brief.Id,new(100),default));
            var restored=Assert.Single(await new HistoricalMissionStore(cs.ConnectionString).History(owner,default));Assert.Equal(50,restored.Report!.Allocation);
            Assert.Equal(1L,(await new AcademyStore(cs.ConnectionString).Progress(owner,default)).Episodes);
            Assert.Empty(await new AcademyStore(cs.ConnectionString).Episodes(owner,default));
            var timed=await store.Start(owner,new("tunisia-2011","risk-budget",10),default);
            Assert.NotNull(timed.DeadlineUtc);Assert.Equal("risk-budget",timed.Profile);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE qd_education.missions SET scenario=jsonb_set(scenario, '{{brief,deadlineUtc}}', to_jsonb(CAST('2020-01-01T00:00:00Z' AS text))) WHERE id={timed.Id}");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Commit(owner,timed.Id,new(25),default));
            Assert.Null((await store.History(owner,default)).Single(h=>h.Brief.Id==timed.Id).Report);

        }finally{foreach(var id in new[]{owner,other})await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id={id}");}
    }
}
