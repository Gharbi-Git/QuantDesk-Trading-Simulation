using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Api.Academy;
using QuantDesk.Modules.Infrastructure.Persistence;
namespace QuantDesk.IntegrationTests;
public sealed class ProfessionalAssessmentPersistenceTests
{
    [Fact] public async Task Assessment_answers_survive_restart_and_expiry_and_are_owner_scoped(){
        var raw=Environment.GetEnvironmentVariable("QD_TEST_CONNECTION_STRING")??throw new InvalidOperationException("QD_TEST_CONNECTION_STRING required.");var cs=new NpgsqlConnectionStringBuilder(raw);
        if(cs.Database!="quantdesk_test"||cs.Host is not ("127.0.0.1" or "localhost" or "::1"))throw new InvalidOperationException("Local test database only.");
        var owner=Guid.NewGuid();var other=Guid.NewGuid();var options=new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs.ConnectionString).Options;
        await using var db=new QuantDeskDbContext(options);await db.Database.MigrateAsync();
        try{
            foreach(var id in new[]{owner,other})await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO utilisateurs(id,keycloak_subject,username,created_at_utc) VALUES({id},{"assessment-"+id.ToString("N")},{"assessment-"+id.ToString("N")},{DateTime.UtcNow})");
            var store=new ProfessionalAssessmentStore(cs.ConnectionString);var first=await store.Start(owner,new("black-monday-1987",10),default);var id1=first.Brief.Id;
            Assert.Equal(id1,(await store.Start(owner,new("black-monday-1987",15),default)).Brief.Id);
            await Assert.ThrowsAsync<KeyNotFoundException>(()=>store.Read(other,id1,default));
            await Assert.ThrowsAsync<KeyNotFoundException>(()=>store.Answer(other,id1,new(0,0),default));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Submit(owner,id1,default));
            var draft=await store.Answer(owner,id1,new(0,1),default);Assert.Equal(1,draft.Answers[0]!.Value);Assert.Null(draft.Result);
            Assert.Equal(1,(await new ProfessionalAssessmentStore(cs.ConnectionString).Read(owner,id1,default)).Answers[0]!.Value);
            Assert.Empty(await store.History(other,default));
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE qd_education.assessments SET scenario=jsonb_set(scenario, '{{scenario,brief,deadlineUtc}}', to_jsonb(CAST('2020-01-01T00:00:00Z' AS text))) WHERE id={id1}");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Answer(owner,id1,new(1,0),default));
            var submitted=await Task.WhenAll(store.Submit(owner,id1,default),store.Submit(owner,id1,default));
            var result=submitted[0].Result!;Assert.True(result.Expired);Assert.Null(result.FinancialOutcome);Assert.Equal(result.Score,submitted[1].Result!.Score);Assert.Equal(5,result.Corrections.Count(c=>c.Answer is null));
            var next=await store.Start(owner,new("black-monday-1987",15),default);Assert.NotEqual(first.Brief.Profile,next.Brief.Profile);Assert.NotEqual(id1,next.Brief.Id);
            for(int i=0;i<6;i++)await store.Answer(owner,next.Brief.Id,new(i,0),default);
            var full=await store.Submit(owner,next.Brief.Id,default);Assert.NotNull(full.Result!.FinancialOutcome);Assert.Equal(2,(await store.History(owner,default)).Length);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Answer(owner,next.Brief.Id,new(0,1),default));
        }finally{foreach(var id in new[]{owner,other})await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id={id}");}
    }
}
