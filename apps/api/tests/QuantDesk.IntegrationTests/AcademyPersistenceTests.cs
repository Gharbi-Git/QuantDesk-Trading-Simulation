using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Api.Academy;
using QuantDesk.Modules.Infrastructure.Persistence;
namespace QuantDesk.IntegrationTests;
public sealed class AcademyPersistenceTests
{
    [Fact] public async Task Daily_replay_grading_ownership_progress_and_historical_decisions(){
        var raw=Environment.GetEnvironmentVariable("QD_TEST_CONNECTION_STRING")??throw new InvalidOperationException("QD_TEST_CONNECTION_STRING required.");var cs=new NpgsqlConnectionStringBuilder(raw);
        if(cs.Database!="quantdesk_test"||cs.Host is not ("127.0.0.1" or "localhost" or "::1"))throw new InvalidOperationException("Local test database only.");
        var owner=Guid.NewGuid();var other=Guid.NewGuid();var options=new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs.ConnectionString).Options;
        await using var db=new QuantDeskDbContext(options);await db.Database.MigrateAsync();
        try{
            foreach(var id in new[]{owner,other})await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO utilisateurs(id,keycloak_subject,username,created_at_utc) VALUES({id},{"academy-"+id.ToString("N")},{"academy-"+id.ToString("N")},{DateTime.UtcNow})");
            var store=new AcademyStore(cs.ConnectionString);var daily=new AcademyStart("daily");var pair=await Task.WhenAll(store.Start(owner,daily,default),store.Start(owner,daily,default));Assert.Equal(pair[0].Id,pair[1].Id);Assert.Equal(5,pair[0].Total);
            await Assert.ThrowsAsync<KeyNotFoundException>(()=>store.Read(other,pair[0].Id,default));
            var v=await store.Start(owner,new("video",Video:"bonds-v1"),default);Assert.NotNull(v.Current);Assert.Empty(v.Answers);
            var answered=await store.Answer(owner,v.Id,new(0,"Raises it"),default);Assert.Null(answered.Current);Assert.Equal(0,answered.Score);
            var replay=await new AcademyStore(cs.ConnectionString).Answer(owner,v.Id,new(0,"Raises it"),default);Assert.Single(replay.Answers);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Answer(owner,v.Id,new(0,"Lowers it"),default));
            var review=await store.Start(owner,new("review",SourceRun:v.Id),default);var corrected=await store.Answer(owner,review.Id,new(0,"Lowers it"),default);Assert.Equal(1,corrected.Score);
            await store.Mark(owner,new("lesson","bondPricing",true),default);await store.Mark(owner,new("card","bondPricing",false),default);
            var idempotency=Guid.NewGuid();var result=await store.Decide(owner,new(idempotency,50),default);Assert.Equal(50,result.Exposure);Assert.Equal(result.Id,(await store.Decide(owner,new(idempotency,50),default)).Id);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.Decide(owner,new(idempotency,100),default));
            var progress=await store.Progress(owner,default);Assert.Equal(2L,progress.Answered);Assert.Equal(1L,progress.Correct);Assert.Equal(1,progress.Streak);Assert.Equal(1L,progress.Episodes);Assert.Equal(2,progress.Activity.Length);
            Assert.All(progress.Activity,a=>Assert.Equal(DateTimeKind.Utc,a.UpdatedAtUtc.Kind));
            await store.Mark(owner,new("card","compoundInterest",true),default);
            var scoped=await store.Start(owner,new("practice",LessonIds:["compoundInterest","duration"]),default);
            Assert.Equal(2,scoped.Total);Assert.Equal("Course review",scoped.Topic);Assert.Equal("compoundInterest",scoped.Current!.Lesson);
            var next=await store.Answer(owner,scoped.Id,new(0,"$1,210"),default);Assert.Equal(1,next.Score);Assert.Equal("duration",next.Current!.Lesson);
            Assert.Contains((await store.Progress(owner,default)).Activity,a=>a.Item=="compoundInterest"&&a.Rating);
            Assert.Empty(await store.Episodes(other,default));Assert.Equal(0L,(await store.Progress(other,default)).Answered);
        }finally{foreach(var id in new[]{owner,other})await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id={id}");}
    }
}
