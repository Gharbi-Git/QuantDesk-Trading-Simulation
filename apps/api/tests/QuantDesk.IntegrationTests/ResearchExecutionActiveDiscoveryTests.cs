using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

[Collection("Research execution coordinator database")]
public sealed class ResearchExecutionActiveDiscoveryTests
{
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Current;
    }

    private static async Task<QuantDeskDbContext> OpenAsync()
    {
        var db = M03PostgreSqlTestDatabase.CreateContext();

        try
        {
            await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db);

            return db;
        }
        catch
        {
            await db.DisposeAsync();

            throw;
        }
    }

    private static ResearchExecutionService Service(
        QuantDeskDbContext db,
        TimeProvider clock) =>
        new(
            db,
            new ZipSourceArchiveReader(),
            clock,
            new[]
            {
                new ApprovedExecutionEnvironment(
                    "python-default",
                    "test-only",
                    "fixture-1",
                    "sha256:" + new string('a', 64),
                    "3.12.0")
            });

    private static JsonElement Body(ExecutionReply reply) =>
        JsonSerializer.SerializeToElement(
            reply.Body,
            ExecutionWire.Json);

    private static ResearchExecution CopyQueued(
        ResearchExecution template,
        DateTime submittedAt) =>
        ResearchExecution.Admit(
            template.OwnerUserId,
            template.ProjectId,
            template.RevisionId,
            template.RevisionNumber,
            template.ArchiveId,
            template.EntryPointFileId,
            template.EntryPointPath,
            Guid.NewGuid().ToString("N")
                + Guid.NewGuid().ToString("N"),
            template.IntentHash,
            template.SpecificationJson,
            submittedAt);

    [Fact]
    public async Task ActiveDiscoveryIsIndependentOfHistoryAndNeverTruncatesSuccess()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        var clock = new TestClock(now);

        var owner = Guid.NewGuid();

        var tag = owner.ToString("N");

        Guid projectId;
        Guid revisionId;

        // ----------------------------------------------------
        // 1. Create an isolated research project.
        // ----------------------------------------------------

        await using (var db = await OpenAsync())
        {
            await using var tx =
                await db.Database.BeginTransactionAsync();

            var user = new Utilisateur
            {
                Id = owner,
                KeycloakSubject = "m05-active-" + tag,
                Username = "m05_" + tag,
                Email = tag + "@example.invalid",
                CreatedAtUtc = now.UtcDateTime
            };

            user.UpdateDisplayName("M05 Active Discovery Test");

            db.Utilisateurs.Add(user);

            await db.SaveChangesAsync();

            var project = ResearchProject.Create(
                owner,
                "Active discovery",
                ResearchProjectTemplate.Blank,
                now.UtcDateTime);

            db.ResearchProjects.Add(project);

            await db.SaveChangesAsync();

            var workspace = WorkspaceSnapshot.Create(
                new[]
                {
                    WorkspaceNode.CreateFile(
                        "main",
                        null,
                        "main.py",
                        "print(42)")
                });

            var archive = new ZipSourceArchiveWriter().Create(
                project.Id,
                workspace,
                now.UtcDateTime);

            db.SourceArchives.Add(archive);

            await db.SaveChangesAsync();

            var revision = project.CreateNextRevision(
                null,
                archive,
                now.UtcDateTime);

            db.WorkspaceRevisions.Add(revision);

            await db.SaveChangesAsync();

            projectId = project.Id;
            revisionId = revision.Id;

            await tx.CommitAsync();
        }

        try
        {
            var intent = new ExecutionIntent(
                projectId,
                revisionId,
                "main",
                null,
                null);

            Guid templateId;
            Guid activeId;

            // ------------------------------------------------
            // 2. Obtain a real terminal result template.
            // ------------------------------------------------

            await using (var db = await OpenAsync())
            {
                var service = Service(db, clock);

                var created = await service.SubmitAsync(
                    owner,
                    intent,
                    "active-template",
                    default);

                Assert.Equal(202, created.Status);

                templateId = Body(created)
                    .GetProperty("executionId")
                    .GetGuid();

                clock.Current = now.AddSeconds(1);

                var cancelled = await service.CancelAsync(
                    owner,
                    templateId,
                    default);

                Assert.Equal(200, cancelled.Status);
            }

            clock.Current = now.AddSeconds(2);

            // ------------------------------------------------
            // 3. Admit the outstanding execution.
            // ------------------------------------------------

            await using (var db = await OpenAsync())
            {
                var created = await Service(db, clock).SubmitAsync(
                    owner,
                    intent,
                    "active-oldest",
                    default);

                Assert.Equal(202, created.Status);

                activeId = Body(created)
                    .GetProperty("executionId")
                    .GetGuid();
            }

            // ------------------------------------------------
            // 4. Create 201 newer terminal history records.
            //
            // Direct fixture construction avoids repeatedly
            // invoking the normal admission quota.
            // Results are based on a real service-generated
            // cancellation result.
            // ------------------------------------------------

            await using (var db = await OpenAsync())
            {
                await using var tx =
                    await db.Database.BeginTransactionAsync();

                var template = await db.ResearchExecutions
                    .AsNoTracking()
                    .SingleAsync(e => e.Id == templateId);

                var active = await db.ResearchExecutions
                    .AsNoTracking()
                    .SingleAsync(e => e.Id == activeId);

                for (var index = 1; index <= 201; index++)
                {
                    var execution = CopyQueued(
                        template,
                        active.SubmittedAtUtc.AddMilliseconds(index));

                    Assert.True(execution.SettleUnclaimed(
                        execution.SubmittedAtUtc.AddMilliseconds(1),
                        true,
                        (resultId, state, completedAt) =>
                        {
                            var result = JsonNode
                                .Parse(template.ResultJson!)!
                                .AsObject();

                            result["executionId"] =
                                execution.Id.ToString("D");

                            result["resultId"] =
                                resultId.ToString("D");

                            result["state"] = state;

                            result["submittedAt"] =
                                ExecutionWire.Utc(
                                    execution.SubmittedAtUtc);

                            result["completedAt"] =
                                ExecutionWire.Utc(completedAt);

                            return result.ToJsonString(
                                ExecutionWire.Json);
                        }));

                    db.ResearchExecutions.Add(execution);
                }

                await db.SaveChangesAsync();

                // Preserve the corresponding durable event
                // sequence for the synthetic terminal rows.

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO research_execution_events
                        (
                            execution_id,
                            sequence,
                            occurred_at_utc,
                            type,
                            payload_json
                        )
                    SELECT
                        e.id,
                        v.sequence,
                        v.occurred_at,
                        v.event_type,
                        v.payload
                    FROM research_executions AS e
                    CROSS JOIN LATERAL (
                        VALUES
                            (
                                1,
                                e.submitted_at_utc,
                                'STATE_CHANGED',
                                jsonb_build_object(
                                    'state', 'QUEUED',
                                    'stateRevision', 1)
                            ),
                            (
                                2,
                                e.completed_at_utc,
                                'RESULT_AVAILABLE',
                                jsonb_build_object(
                                    'resultId', e.result_id)
                            ),
                            (
                                3,
                                e.completed_at_utc,
                                'EXECUTION_COMPLETED',
                                jsonb_build_object(
                                    'state', e.state,
                                    'stateRevision', e.state_revision,
                                    'resultId', e.result_id,
                                    'completedAt',
                                    e.result_json ->> 'completedAt')
                            )
                    ) AS v(
                        sequence,
                        occurred_at,
                        event_type,
                        payload
                    )
                    WHERE e.owner_user_id = {owner}
                        AND e.project_id = {projectId}
                        AND e.submitted_at_utc > {active.SubmittedAtUtc}
                    """);

                await tx.CommitAsync();
            }

            // ------------------------------------------------
            // 5. Verify the old history limit no longer hides
            // the outstanding execution.
            // ------------------------------------------------

            await using (var db = await OpenAsync())
            {
                var service = Service(db, clock);

                var history = await service.HistoryAsync(
                    owner,
                    projectId,
                    200,
                    default);

                Assert.Equal(200, history.Status);

                Assert.Equal(
                    200,
                    Body(history).GetArrayLength());

                Assert.DoesNotContain(
                    Body(history).EnumerateArray(),
                    entry => entry
                        .GetProperty("status")
                        .GetProperty("executionId")
                        .GetGuid() == activeId);

                var active = await service.ActiveAsync(
                    owner,
                    projectId,
                    default);

                Assert.Equal(200, active.Status);

                var discovered = Assert.Single(
                    Body(active).EnumerateArray());

                Assert.Equal(
                    activeId,
                    discovered
                        .GetProperty("status")
                        .GetProperty("executionId")
                        .GetGuid());

                Assert.Equal(
                    "QUEUED",
                    discovered
                        .GetProperty("status")
                        .GetProperty("state")
                        .GetString());

                Assert.Equal(
                    revisionId,
                    discovered
                        .GetProperty("revisionId")
                        .GetGuid());

                Assert.Equal(
                    "main",
                    discovered
                        .GetProperty("entryPointFileId")
                        .GetString());

                Assert.Equal(
                    "main.py",
                    discovered
                        .GetProperty("entryPointPath")
                        .GetString());

                Assert.Equal(
                    404,
                    (await service.ActiveAsync(
                        Guid.NewGuid(),
                        projectId,
                        default)).Status);

                Assert.Equal(
                    404,
                    (await service.ActiveAsync(
                        owner,
                        Guid.NewGuid(),
                        default)).Status);
            }

            // ------------------------------------------------
            // 6. Verify empty discovery after settlement.
            // ------------------------------------------------

            clock.Current = now.AddSeconds(3);

            await using (var db = await OpenAsync())
            {
                var service = Service(db, clock);

                Assert.Equal(
                    200,
                    (await service.CancelAsync(
                        owner,
                        activeId,
                        default)).Status);

                var empty = await service.ActiveAsync(
                    owner,
                    projectId,
                    default);

                Assert.Equal(200, empty.Status);

                Assert.Empty(
                    Body(empty).EnumerateArray());
            }

            // ------------------------------------------------
            // 7. Defensive active-set overflow fixture.
            //
            // Construct rows directly inside the isolated
            // M03 test database, bypassing admission quotas.
            // ------------------------------------------------

            async Task SeedQueuedAsync(
                int count,
                DateTime submittedAt)
            {
                await using var db = await OpenAsync();

                await using var tx =
                    await db.Database.BeginTransactionAsync();

                var template = await db.ResearchExecutions
                    .AsNoTracking()
                    .SingleAsync(e => e.Id == templateId);

                for (var i = 0; i < count; i++)
                {
                    db.ResearchExecutions.Add(
                        CopyQueued(template, submittedAt));
                }

                await db.SaveChangesAsync();

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO research_execution_events
                        (
                            execution_id,
                            sequence,
                            occurred_at_utc,
                            type,
                            payload_json
                        )
                    SELECT
                        id,
                        1,
                        submitted_at_utc,
                        'STATE_CHANGED',
                        jsonb_build_object(
                            'state', 'QUEUED',
                            'stateRevision', 1)
                    FROM research_executions
                    WHERE owner_user_id = {owner}
                        AND project_id = {projectId}
                        AND submitted_at_utc = {submittedAt}
                    """);

                await tx.CommitAsync();
            }

            // Exactly 200 active executions is a complete,
            // successful result, not a truncated response.

            await SeedQueuedAsync(
                200,
                now.AddSeconds(4).UtcDateTime);

            await using (var db = await OpenAsync())
            {
                var exact = await Service(db, clock).ActiveAsync(
                    owner,
                    projectId,
                    default);

                Assert.Equal(200, exact.Status);

                Assert.Equal(
                    200,
                    Body(exact).GetArrayLength());
            }

            // The 201st active execution must cause an
            // explicit failure, never a partial HTTP 200.

            await SeedQueuedAsync(
                1,
                now.AddSeconds(5).UtcDateTime);

            await using (var db = await OpenAsync())
            {
                var overflow = await Service(db, clock).ActiveAsync(
                    owner,
                    projectId,
                    default);

                Assert.Equal(503, overflow.Status);

                Assert.Equal(
                    "CAPACITY_UNAVAILABLE",
                    Body(overflow)
                        .GetProperty("error")
                        .GetProperty("code")
                        .GetString());

                Assert.True(
                    Body(overflow)
                        .GetProperty("error")
                        .GetProperty("retryable")
                        .GetBoolean());
            }
        }
        finally
        {
            // ------------------------------------------------
            // 8. Remove only this isolated test's data.
            // ------------------------------------------------

            await using var db = await OpenAsync();

            await using var tx =
                await db.Database.BeginTransactionAsync();

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM research_execution_events WHERE execution_id IN (SELECT id FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId})");

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId}");

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE research_projects SET current_revision_id = NULL, current_revision_number = 0 WHERE id = {projectId} AND owner_user_id = {owner}");

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM workspace_revisions WHERE project_id = {projectId}");

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM source_archives WHERE project_id = {projectId}");

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM research_projects WHERE id = {projectId} AND owner_user_id = {owner}");

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM utilisateurs WHERE id = {owner}");

            await tx.CommitAsync();
        }
    }
}