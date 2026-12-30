
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchWorkspaceSaveTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private sealed record TestEnvironment(
        Guid OwnerId,
        Guid OtherOwnerId,
        Guid ProjectId,
        string ConnectionString);

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return new DateTimeOffset(
                Now.AddMinutes(1));
        }
    }

    // This test-only interceptor injects a failure
    // after the archive has been inserted but
    // before the workspace revision is saved.

    private sealed class RevisionFailureInterceptor
        : SaveChangesInterceptor
    {
        public bool FailureTriggered { get; private set; }

        public override ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not null &&
                eventData.Context.ChangeTracker
                    .Entries<WorkspaceRevision>()
                    .Any(entry =>
                        entry.State == EntityState.Added))
            {
                FailureTriggered = true;

                throw new InvalidOperationException(
                    "Injected workspace revision save failure.");
            }

            return base.SavingChangesAsync(
                eventData,
                result,
                cancellationToken);
        }
    }

    private static Utilisateur CreateUser()
    {
        var id = Guid.NewGuid();
        var tag = id.ToString("N");

        var user = new Utilisateur
        {
            Id = id,
            KeycloakSubject = $"m03-save-{tag}",
            Username = $"m03_save_{tag}",
            Email = $"m03_save_{tag}@example.invalid",
            CreatedAtUtc = Now
        };

        user.UpdateDisplayName(
            "M03 Workspace Save Test");

        return user;
    }

    private static ResearchWorkspaceService CreateService(
        QuantDeskDbContext context)
    {
        return new ResearchWorkspaceService(
            context,
            new ZipSourceArchiveReader(),
            new ZipSourceArchiveWriter(),
            new TestClock());
    }

    private static WorkspaceSnapshot CreateWorkspace(
        string source = "print('QuantDesk')\r\n")
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.py",
                    source),

                WorkspaceNode.CreateFolder(
                    "models",
                    null,
                    "models"),

                WorkspaceNode.CreateFile(
                    "pricing",
                    "models",
                    "pricing.py",
                    "def price():\n    return 100.0\n"),

                WorkspaceNode.CreateFolder(
                    "empty-folder",
                    "models",
                    "empty_folder")
            });
    }

    private static async Task WithProjectAsync(
        Func<TestEnvironment, Task> test)
    {
        TestEnvironment environment;

        await using (var context =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(context);

            var connectionString =
                context.Database.GetConnectionString()
                ?? throw new InvalidOperationException(
                    "Missing M03 test connection string.");

            await using var transaction =
                await context.Database
                    .BeginTransactionAsync();

            var owner = CreateUser();
            var otherOwner = CreateUser();

            context.Utilisateurs.AddRange(
                owner,
                otherOwner);

            await context.SaveChangesAsync();

            var project = ResearchProject.Create(
                owner.Id,
                $"Save Test {Guid.NewGuid():N}",
                ResearchProjectTemplate.Blank,
                Now);

            context.ResearchProjects.Add(project);

            await context.SaveChangesAsync();

            await transaction.CommitAsync();

            environment = new TestEnvironment(
                owner.Id,
                otherOwner.Id,
                project.Id,
                connectionString);
        }

        try
        {
            await test(environment);
        }
        finally
        {
            await CleanupAsync(environment);
        }
    }

    private static async Task CleanupAsync(
        TestEnvironment environment)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        await using var transaction =
            await context.Database
                .BeginTransactionAsync();

        // Break the project-to-current-revision
        // reference before deleting test history.

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE research_projects
                SET current_revision_id = NULL,
                    current_revision_number = 0
                WHERE id = {environment.ProjectId}
                  AND owner_user_id = {environment.OwnerId}
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM workspace_revisions
                WHERE project_id = {environment.ProjectId}
                  AND EXISTS (
                      SELECT 1
                      FROM research_projects
                      WHERE id = {environment.ProjectId}
                        AND owner_user_id = {environment.OwnerId}
                  )
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM source_archives
                WHERE project_id = {environment.ProjectId}
                  AND EXISTS (
                      SELECT 1
                      FROM research_projects
                      WHERE id = {environment.ProjectId}
                        AND owner_user_id = {environment.OwnerId}
                  )
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM research_projects
                WHERE id = {environment.ProjectId}
                  AND owner_user_id = {environment.OwnerId}
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM utilisateurs
                WHERE id = {environment.OwnerId}
                   OR id = {environment.OtherOwnerId}
                """);

        await transaction.CommitAsync();

        Assert.False(
            await context.ResearchProjects.AnyAsync(
                project =>
                    project.Id == environment.ProjectId));

        Assert.False(
            await context.SourceArchives.AnyAsync(
                archive =>
                    archive.ProjectId == environment.ProjectId));

        Assert.False(
            await context.WorkspaceRevisions.AnyAsync(
                revision =>
                    revision.ProjectId == environment.ProjectId));

        Assert.False(
            await context.Utilisateurs.AnyAsync(
                user =>
                    user.Id == environment.OwnerId ||
                    user.Id == environment.OtherOwnerId));
    }

    private static async Task<ResearchWorkspaceSaveReceipt>
        SaveAsync(
            TestEnvironment environment,
            WorkspaceSnapshot workspace,
            Guid? expectedRevisionId = null)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        var service = CreateService(context);

        var result = await service.SaveOwnedAsync(
            environment.OwnerId,
            environment.ProjectId,
            new SaveResearchWorkspaceRequest(
                expectedRevisionId,
                workspace));

        Assert.Equal(
            ResearchWorkspaceSaveStatus.Success,
            result.Status);

        Assert.NotNull(result.Receipt);

        return result.Receipt!;
    }

    private static async Task AssertStoredCountsAsync(
        TestEnvironment environment,
        int expectedCount)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        Assert.Equal(
            expectedCount,
            await context.SourceArchives.CountAsync(
                archive =>
                    archive.ProjectId == environment.ProjectId));

        Assert.Equal(
            expectedCount,
            await context.WorkspaceRevisions.CountAsync(
                revision =>
                    revision.ProjectId == environment.ProjectId));
    }

    private static async Task AssertProjectUnsavedAsync(
        TestEnvironment environment)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        var project = await context.ResearchProjects
            .AsNoTracking()
            .SingleAsync(
                candidate =>
                    candidate.Id == environment.ProjectId);

        Assert.Null(project.CurrentRevisionId);

        Assert.Equal(
            0L,
            project.CurrentRevisionNumber);

        Assert.Equal(
            0L,
            project.Version);

        await AssertStoredCountsAsync(
            environment,
            0);
    }

    [Fact]
    public Task FirstSaveCreatesCommittedRevision()
    {
        return WithProjectAsync(async environment =>
        {
            var expected = CreateWorkspace();

            var receipt = await SaveAsync(
                environment,
                expected);

            Assert.True(receipt.CreatedNewRevision);

            Assert.Equal(
                1L,
                receipt.Project.Version);

            Assert.Equal(
                1L,
                receipt.Revision.RevisionNumber);

            Assert.Equal(
                receipt.Revision.Id,
                receipt.Project.CurrentRevisionId);

            Assert.Equal(
                receipt.Revision.RevisionNumber,
                receipt.Project.CurrentRevisionNumber);

            Assert.Equal(
                "1.0",
                receipt.Revision.FormatVersion);

            await AssertStoredCountsAsync(
                environment,
                1);

            // Read using an independent context after
            // the save transaction has committed.

            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            var loaded = await CreateService(context)
                .LoadOwnedAsync(
                    environment.OwnerId,
                    environment.ProjectId);

            Assert.NotNull(loaded);

            Assert.Equal(
                receipt.Project,
                loaded!.Project);

            Assert.Equal(
                receipt.Revision,
                loaded.Revision);

            foreach (var node in expected.Nodes)
            {
                var restored =
                    loaded.Workspace.GetNode(node.Id);

                Assert.Equal(node.Name, restored.Name);
                Assert.Equal(node.Kind, restored.Kind);
                Assert.Equal(node.ParentId, restored.ParentId);
                Assert.Equal(node.Content, restored.Content);

                Assert.Equal(
                    expected.GetPath(node.Id),
                    loaded.Workspace.GetPath(node.Id));
            }
        });
    }

    [Fact]
    public Task ModifiedWorkspaceCreatesNextRevision()
    {
        return WithProjectAsync(async environment =>
        {
            var first = await SaveAsync(
                environment,
                CreateWorkspace("print('first')\n"));

            var second = await SaveAsync(
                environment,
                CreateWorkspace("print('second')\n"),
                first.Revision.Id);

            Assert.True(second.CreatedNewRevision);

            Assert.Equal(
                2L,
                second.Revision.RevisionNumber);

            Assert.Equal(
                2L,
                second.Project.Version);

            Assert.NotEqual(
                first.Revision.Id,
                second.Revision.Id);

            Assert.NotEqual(
                first.Revision.SourceArchiveId,
                second.Revision.SourceArchiveId);

            Assert.NotEqual(
                first.Revision.ArchiveDigest,
                second.Revision.ArchiveDigest);

            await AssertStoredCountsAsync(
                environment,
                2);

            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            var previousArchive =
                await context.SourceArchives
                    .AsNoTracking()
                    .SingleAsync(
                        archive =>
                            archive.ProjectId ==
                                environment.ProjectId &&
                            archive.Id ==
                                first.Revision.SourceArchiveId);

            var previousWorkspace =
                new ZipSourceArchiveReader()
                    .Read(previousArchive);

            Assert.Equal(
                "print('first')\n",
                previousWorkspace.GetNode("main").Content);

            var current = await CreateService(context)
                .LoadOwnedAsync(
                    environment.OwnerId,
                    environment.ProjectId);

            Assert.NotNull(current);

            Assert.Equal(
                second.Revision.Id,
                current!.Revision!.Id);

            Assert.Equal(
                "print('second')\n",
                current.Workspace.GetNode("main").Content);
        });
    }

    [Fact]
    public Task IdenticalReorderedWorkspaceDoesNotCreateRevision()
    {
        return WithProjectAsync(async environment =>
        {
            var workspace = CreateWorkspace();

            var first = await SaveAsync(
                environment,
                workspace);

            var reordered =
                WorkspaceSnapshot.Create(
                    workspace.Nodes.Reverse());

            var repeated = await SaveAsync(
                environment,
                reordered,
                first.Revision.Id);

            Assert.False(
                repeated.CreatedNewRevision);

            Assert.Equal(
                first.Project,
                repeated.Project);

            Assert.Equal(
                first.Revision,
                repeated.Revision);

            await AssertStoredCountsAsync(
                environment,
                1);
        });
    }

    [Fact]
    public Task FirstEmptySaveCreatesRevision()
    {
        return WithProjectAsync(async environment =>
        {
            var workspace =
                WorkspaceSnapshot.Create(
                    Array.Empty<WorkspaceNode>());

            var first = await SaveAsync(
                environment,
                workspace);

            Assert.True(first.CreatedNewRevision);

            Assert.Equal(
                1,
                first.Revision.EntryCount);

            var repeated = await SaveAsync(
                environment,
                workspace,
                first.Revision.Id);

            Assert.False(
                repeated.CreatedNewRevision);

            Assert.Equal(
                first.Revision.Id,
                repeated.Revision.Id);

            await AssertStoredCountsAsync(
                environment,
                1);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task StaleSaveIsRejectedEvenForIdenticalContent(
        bool useNullRevision)
    {
        return WithProjectAsync(async environment =>
        {
            var first = await SaveAsync(
                environment,
                CreateWorkspace("print('first')"));

            var currentWorkspace =
                CreateWorkspace("print('current')");

            await SaveAsync(
                environment,
                currentWorkspace,
                first.Revision.Id);

            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            Guid? staleRevisionId = useNullRevision
                ? null
                : first.Revision.Id;

            var result = await CreateService(context)
                .SaveOwnedAsync(
                    environment.OwnerId,
                    environment.ProjectId,
                    new SaveResearchWorkspaceRequest(
                        staleRevisionId,
                        currentWorkspace));

            Assert.Equal(
                ResearchWorkspaceSaveStatus.RevisionConflict,
                result.Status);

            Assert.Null(result.Receipt);

            await AssertStoredCountsAsync(
                environment,
                2);
        });
    }

    [Fact]
    public Task NonNullExpectedRevisionCannotSaveUnsavedProject()
    {
        return WithProjectAsync(async environment =>
        {
            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            var result = await CreateService(context)
                .SaveOwnedAsync(
                    environment.OwnerId,
                    environment.ProjectId,
                    new SaveResearchWorkspaceRequest(
                        Guid.NewGuid(),
                        CreateWorkspace()));

            Assert.Equal(
                ResearchWorkspaceSaveStatus.RevisionConflict,
                result.Status);

            await AssertProjectUnsavedAsync(
                environment);
        });
    }

    [Theory]
    [InlineData("foreign")]
    [InlineData("missing")]
    [InlineData("deleted")]
    public Task InaccessibleProjectCannotBeSaved(
        string scenario)
    {
        return WithProjectAsync(async environment =>
        {
            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            var ownerId = scenario == "foreign"
                ? environment.OtherOwnerId
                : environment.OwnerId;

            var projectId = scenario == "missing"
                ? Guid.NewGuid()
                : environment.ProjectId;

            if (scenario == "deleted")
            {
                var project =
                    await context.ResearchProjects
                        .SingleAsync(candidate =>
                            candidate.Id ==
                                environment.ProjectId);

                project.MarkDeleted(
                    Now.AddMinutes(1));

                await context.SaveChangesAsync();
            }

            var result = await CreateService(context)
                .SaveOwnedAsync(
                    ownerId,
                    projectId,
                    new SaveResearchWorkspaceRequest(
                        null,
                        CreateWorkspace()));

            Assert.Equal(
                ResearchWorkspaceSaveStatus.NotFound,
                result.Status);

            Assert.Null(result.Receipt);

            await AssertStoredCountsAsync(
                environment,
                0);
        });
    }

    [Theory]
    [InlineData("missing-request")]
    [InlineData("empty-revision-id")]
    [InlineData("missing-workspace")]
    public Task InvalidRequestIsRejected(
        string scenario)
    {
        return WithProjectAsync(async environment =>
        {
            SaveResearchWorkspaceRequest request =
                scenario switch
                {
                    "missing-request" => null!,

                    "empty-revision-id" =>
                        new SaveResearchWorkspaceRequest(
                            Guid.Empty,
                            CreateWorkspace()),

                    "missing-workspace" =>
                        new SaveResearchWorkspaceRequest(
                            null,
                            null!),

                    _ => throw new ArgumentOutOfRangeException(
                        nameof(scenario))
                };

            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            var result = await CreateService(context)
                .SaveOwnedAsync(
                    environment.OwnerId,
                    environment.ProjectId,
                    request);

            Assert.Equal(
                ResearchWorkspaceSaveStatus.InvalidInput,
                result.Status);

            Assert.Null(result.Receipt);

            await AssertProjectUnsavedAsync(
                environment);
        });
    }

    [Fact]
    public Task ArchiveLimitViolationDoesNotPersistAnything()
    {
        return WithProjectAsync(async environment =>
        {
            var fileSize =
                checked((int)WorkspaceLimits.MaxFileBytes);

            var fileCount = checked(
                (int)(WorkspaceLimits.MaxSourceContentBytes /
                      fileSize));

            var content =
                new string('a', fileSize);

            var nodes = Enumerable.Range(0, fileCount)
                .Select(index =>
                    WorkspaceNode.CreateFile(
                        $"file-{index}",
                        null,
                        $"file_{index}.py",
                        content))
                .ToArray();

            var workspace =
                WorkspaceSnapshot.Create(nodes);

            // Source bytes reach the logical quota.
            // Adding the manifest exceeds the physical
            // expanded archive budget.

            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            var result = await CreateService(context)
                .SaveOwnedAsync(
                    environment.OwnerId,
                    environment.ProjectId,
                    new SaveResearchWorkspaceRequest(
                        null,
                        workspace));

            Assert.Equal(
                ResearchWorkspaceSaveStatus.ArchiveLimitExceeded,
                result.Status);

            Assert.Null(result.Receipt);

            await AssertProjectUnsavedAsync(
                environment);
        });
    }

    [Fact]
    public Task FailureAfterArchiveInsertRollsBackTransaction()
    {
        return WithProjectAsync(async environment =>
        {
            var interceptor =
                new RevisionFailureInterceptor();

            var options =
                new DbContextOptionsBuilder<QuantDeskDbContext>()
                    .UseNpgsql(
                        environment.ConnectionString)
                    .AddInterceptors(interceptor)
                    .Options;

            await using (var context =
                new QuantDeskDbContext(options))
            {
                await M03PostgreSqlTestDatabase
                    .VerifyDatabaseAsync(context);

                var exception =
                    await Assert.ThrowsAsync<
                        InvalidOperationException>(
                        () => CreateService(context)
                            .SaveOwnedAsync(
                                environment.OwnerId,
                                environment.ProjectId,
                                new SaveResearchWorkspaceRequest(
                                    null,
                                    CreateWorkspace())));

                Assert.Equal(
                    "Injected workspace revision save failure.",
                    exception.Message);

                Assert.True(
                    interceptor.FailureTriggered);
            }

            // A separate connection must not see
            // the archive inserted before failure.

            await AssertProjectUnsavedAsync(
                environment);
        });
    }

    [Fact]
    public Task CancelledSavePropagatesCancellation()
    {
        return WithProjectAsync(async environment =>
        {
            using var cancellation =
                new CancellationTokenSource();

            cancellation.Cancel();

            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                () => CreateService(context)
                    .SaveOwnedAsync(
                        environment.OwnerId,
                        environment.ProjectId,
                        new SaveResearchWorkspaceRequest(
                            null,
                            CreateWorkspace()),
                        cancellation.Token));

            await AssertProjectUnsavedAsync(
                environment);
        });
    }

    [Fact]
    public Task EmptyOwnerIdentifierIsRejected()
    {
        return WithProjectAsync(async environment =>
        {
            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            await Assert.ThrowsAsync<ArgumentException>(
                () => CreateService(context)
                    .SaveOwnedAsync(
                        Guid.Empty,
                        environment.ProjectId,
                        new SaveResearchWorkspaceRequest(
                            null,
                            CreateWorkspace())));

            await AssertProjectUnsavedAsync(
                environment);
        });
    }
}
