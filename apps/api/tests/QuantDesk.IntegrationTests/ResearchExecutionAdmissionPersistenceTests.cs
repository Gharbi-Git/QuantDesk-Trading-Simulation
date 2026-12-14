using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

[Collection("Research execution coordinator database")]
public sealed class ResearchExecutionAdmissionPersistenceTests
{
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Current;
    }
    private static ResearchExecutionService Service(QuantDeskDbContext db, TimeProvider clock) => new(db, new ZipSourceArchiveReader(), clock,
        new[] { new ApprovedExecutionEnvironment("python-default", "test-only", "fixture-1", "sha256:" + new string('a', 64), "3.12.0") });
    private static JsonElement Body(ExecutionReply r) => JsonSerializer.SerializeToElement(r.Body, ExecutionWire.Json);
    private static async Task<QuantDeskDbContext> OpenAsync()
    {
        var db = M03PostgreSqlTestDatabase.CreateContext();
        try { await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
    [Fact]
    public async Task ConcurrentAdmissionReplayOwnershipCancellationAndExpiryAreDurable()
    {
        var now = DateTimeOffset.UtcNow;
        var clock = new TestClock(now);
        var owner = Guid.NewGuid();
        var tag = owner.ToString("N");
        Guid projectId, revisionId;
        await using (var db = await OpenAsync())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var user = new Utilisateur { Id = owner, KeycloakSubject = "m05-" + tag, Username = "m05_" + tag, Email = tag + "@example.invalid", CreatedAtUtc = now.UtcDateTime };
            user.UpdateDisplayName("M05 Admission Test");
            db.Utilisateurs.Add(user); await db.SaveChangesAsync();
            var project = ResearchProject.Create(owner, "Admission test", ResearchProjectTemplate.Blank, now.UtcDateTime);
            db.ResearchProjects.Add(project); await db.SaveChangesAsync();
            var workspace = WorkspaceSnapshot.Create(new[] { WorkspaceNode.CreateFile("main", null, "main.py", "print(42)") });
            var archive = new ZipSourceArchiveWriter().Create(project.Id, workspace, now.UtcDateTime);
            db.SourceArchives.Add(archive); await db.SaveChangesAsync();
            var revision = project.CreateNextRevision(null, archive, now.UtcDateTime);
            db.WorkspaceRevisions.Add(revision); await db.SaveChangesAsync(); await tx.CommitAsync();
            projectId = project.Id; revisionId = revision.Id;
        }
        try
        {
            var intent = new ExecutionIntent(projectId, revisionId, "main", null, null);
            async Task<ExecutionReply> Submit(string key, ExecutionIntent i)
            { await using var db = await OpenAsync(); return await Service(db, clock).SubmitAsync(owner, i, key, default); }
            var replies = await Task.WhenAll(Submit("same-intent", intent), Submit("same-intent", intent));
            Assert.Contains(replies, r => r.Status == 202); Assert.Contains(replies, r => r.Status == 200);
            var id = Body(replies[0]).GetProperty("executionId").GetGuid();
            Assert.Equal(id, Body(replies[1]).GetProperty("executionId").GetGuid());
            Assert.Equal(409, (await Submit("same-intent", intent with { ResourceProfileId = "standard" })).Status);
            Assert.Equal(409, (await Submit("stale-revision", intent with { RevisionId = Guid.NewGuid() })).Status);
            Assert.Equal(422, (await Submit("invalid-entry", intent with { EntryPointFileId = "missing" })).Status);
            var second = await Submit("second-intent", intent); Assert.Equal(202, second.Status);
            var secondId = Body(second).GetProperty("executionId").GetGuid();
            Assert.Equal(429, (await Submit("over-quota", intent)).Status);
            await using (var db = await OpenAsync())
            {
                var service = Service(db, clock);
                Assert.Equal(404, (await service.GetAsync(Guid.NewGuid(), id, default)).Status);
                Assert.Equal(404, (await service.CancelAsync(Guid.NewGuid(), id, default)).Status);
                Assert.Equal(409, (await service.ResultAsync(owner, id, default)).Status);
                clock.Current = now.AddSeconds(1);
                var cancelled = await service.CancelAsync(owner, id, default);
                Assert.Equal("CANCELLED", Body(cancelled).GetProperty("state").GetString());
                var result = Body(await service.ResultAsync(owner, id, default));
                Assert.False(result.GetProperty("process").GetProperty("launched").GetBoolean());
                Assert.Equal("NOT_APPLICABLE", result.GetProperty("output").GetProperty("status").GetString());
                var page = Body(await service.EventsAsync(owner, id, 0, 2, default));
                Assert.True(page.GetProperty("hasMore").GetBoolean());
                var last = Body(await service.EventsAsync(owner, id, 2, 2, default));
                Assert.Equal("EXECUTION_COMPLETED", last.GetProperty("events")[0].GetProperty("type").GetString());
            }
            clock.Current = now.AddSeconds(121);
            await using (var db = await OpenAsync())
            {
                await Service(db, clock).ExpireAsync(default);
            }
            await using (var db = await OpenAsync())
            {
                var service = Service(db, clock);
                Assert.Equal("TIMED_OUT", Body(await service.GetAsync(owner, secondId, default)).GetProperty("state").GetString());
                Assert.Equal("CANCELLED", Body(await service.CancelAsync(owner, id, default)).GetProperty("state").GetString());
                Assert.Equal(2, await db.ResearchExecutions.CountAsync(x => x.OwnerUserId == owner));
            }
        }
        finally
        {
            await using var db = await OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_events WHERE execution_id IN (SELECT id FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE research_projects SET current_revision_id = NULL, current_revision_number = 0 WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM workspace_revisions WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM source_archives WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_projects WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id = {owner}");
            await tx.CommitAsync();
        }
    }
}
