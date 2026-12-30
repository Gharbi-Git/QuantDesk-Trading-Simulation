
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Blueprints;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchBlueprintProjectCreationTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return new DateTimeOffset(Now);
        }
    }

    private static ResearchBlueprintProjectCreationService
        CreateService(QuantDeskDbContext context)
    {
        return new ResearchBlueprintProjectCreationService(
            context,
            new ResearchWorkspaceScaffoldGenerator(
                new ResearchBlueprintCatalog()),
            new ZipSourceArchiveWriter(),
            new TestClock());
    }

    private static async Task WithOwnerAsync(
        Func<Guid, Task> test)
    {
        var ownerId = Guid.NewGuid();

        var tag = ownerId.ToString("N");

        await using (var context =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(context);

            var user = new Utilisateur
            {
                Id = ownerId,
                KeycloakSubject = $"m03-blueprint-create-{tag}",
                Username = $"m03_bp_create_{tag}",
                Email = $"m03_bp_create_{tag}@example.invalid",
                CreatedAtUtc = Now
            };

            user.UpdateDisplayName(
                "M03 Blueprint Creation Test");

            context.Utilisateurs.Add(user);

            await context.SaveChangesAsync();
        }

        try
        {
            await test(ownerId);
        }
        finally
        {
            await CleanupOwnerAsync(ownerId);
        }
    }

    private static async Task CleanupOwnerAsync(
        Guid ownerId)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        // Remove current revision pointers before
        // deleting immutable revisions.

        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE research_projects
            SET current_revision_id = NULL,
                current_revision_number = 0
            WHERE owner_user_id = {ownerId}
            """);

        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DELETE FROM workspace_revisions
            WHERE project_id IN (
                SELECT id
                FROM research_projects
                WHERE owner_user_id = {ownerId}
            )
            """);

        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DELETE FROM source_archives
            WHERE project_id IN (
                SELECT id
                FROM research_projects
                WHERE owner_user_id = {ownerId}
            )
            """);

        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DELETE FROM research_projects
            WHERE owner_user_id = {ownerId}
            """);

        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DELETE FROM utilisateurs
            WHERE id = {ownerId}
            """);

        await transaction.CommitAsync();

        Assert.False(
            await context.ResearchProjects
                .AsNoTracking()
                .AnyAsync(project =>
                    project.OwnerUserId == ownerId));

        Assert.False(
            await context.Utilisateurs
                .AsNoTracking()
                .AnyAsync(user =>
                    user.Id == ownerId));
    }

    private static async Task<ResearchProject>
        GetOnlyProjectAsync(Guid ownerId)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        return await context.ResearchProjects
            .AsNoTracking()
            .SingleAsync(project =>
                project.OwnerUserId == ownerId);
    }

    private static void AssertSameWorkspace(
        WorkspaceSnapshot expected,
        WorkspaceSnapshot actual)
    {
        Assert.Equal(
            expected.Nodes.Count,
            actual.Nodes.Count);

        foreach (var node in expected.Nodes)
        {
            var restored =
                actual.GetNode(node.Id);

            Assert.Equal(
                node.ParentId,
                restored.ParentId);

            Assert.Equal(
                node.Name,
                restored.Name);

            Assert.Equal(
                node.Kind,
                restored.Kind);

            Assert.Equal(
                node.Content,
                restored.Content);

            Assert.Equal(
                expected.GetPath(node.Id),
                actual.GetPath(node.Id));
        }
    }

    [Theory]
    [InlineData("blank", 0)]
    [InlineData("exploratory", 6)]
    [InlineData("modular", 13)]
    [InlineData("experiment", 10)]
    [InlineData("pipeline", 10)]
    public Task CreationPersistsCompleteInitialWorkspace(
        string identifier,
        int expectedNodeCount)
    {
        return WithOwnerAsync(async ownerId =>
        {
            await using (var context =
                M03PostgreSqlTestDatabase.CreateContext())
            {
                await M03PostgreSqlTestDatabase
                    .VerifyDatabaseAsync(context);

                var result =
                    await CreateService(context)
                        .CreateOwnedAsync(
                            ownerId,
                            new CreateResearchBlueprintProjectRequest(
                                "Research Project",
                                identifier,
                                "1.0"));

                Assert.Equal(
                    ResearchProjectCommandStatus.Success,
                    result.Status);

                Assert.Empty(
                    context.ChangeTracker.Entries());
            }

            // Use a separate database context to
            // verify committed, rather than tracked, data.

            await using var verification =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(verification);

            var project =
                await verification.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.OwnerUserId == ownerId);

            var selection =
                ResearchBlueprintSelection.Create(
                    identifier,
                    "1.0");

            Assert.Equal(
                selection.Template,
                project.Template);

            Assert.Equal(
                "1.0",
                project.BlueprintVersion);

            Assert.NotNull(project.CurrentRevisionId);

            Assert.Equal(
                1L,
                project.CurrentRevisionNumber);

            Assert.Equal(
                1L,
                project.Version);

            Assert.Equal(
                Now,
                project.CreatedAtUtc);

            var revision =
                await verification.WorkspaceRevisions
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.ProjectId == project.Id);

            Assert.Equal(
                project.CurrentRevisionId,
                revision.Id);

            Assert.Equal(
                1L,
                revision.RevisionNumber);

            var archive =
                await verification.SourceArchives
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.ProjectId == project.Id);

            Assert.Equal(
                revision.SourceArchiveId,
                archive.Id);

            Assert.Equal(
                expectedNodeCount + 1,
                archive.EntryCount);

            Assert.True(
                archive.VerifyIntegrity());

            var workspaceService =
                new ResearchWorkspaceService(
                    verification,
                    new ZipSourceArchiveReader(),
                    new ZipSourceArchiveWriter(),
                    new TestClock());

            var loaded =
                await workspaceService.LoadOwnedAsync(
                    ownerId,
                    project.Id);

            Assert.NotNull(loaded);

            Assert.NotNull(loaded!.Revision);

            Assert.Equal(
                revision.Id,
                loaded.Revision!.Id);

            Assert.Equal(
                expectedNodeCount,
                loaded.Workspace.Nodes.Count);

            var expected =
                new ResearchWorkspaceScaffoldGenerator(
                    new ResearchBlueprintCatalog())
                    .Generate(selection);

            AssertSameWorkspace(
                expected,
                loaded.Workspace);

            // Initial scaffold creation must also
            // integrate with revision history.

            var historyService =
                new ResearchWorkspaceHistoryService(
                    verification,
                    new ZipSourceArchiveReader());

            var history =
                await historyService.ListOwnedAsync(
                    ownerId,
                    project.Id);

            Assert.NotNull(history);

            var historyItem =
                Assert.Single(history!.Items);

            Assert.Equal(
                revision.Id,
                historyItem.Id);

            Assert.False(history.HasMore);
        });
    }

    [Fact]
    public Task DuplicateNameDoesNotCreateOrphanRecords()
    {
        return WithOwnerAsync(async ownerId =>
        {
            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(context);

            var service = CreateService(context);

            var first =
                await service.CreateOwnedAsync(
                    ownerId,
                    new CreateResearchBlueprintProjectRequest(
                        "Volatility Research",
                        "modular",
                        "1.0"));

            Assert.Equal(
                ResearchProjectCommandStatus.Success,
                first.Status);

            var duplicate =
                await service.CreateOwnedAsync(
                    ownerId,
                    new CreateResearchBlueprintProjectRequest(
                        "volatility research",
                        "experiment",
                        "1.0"));

            Assert.Equal(
                ResearchProjectCommandStatus.NameConflict,
                duplicate.Status);

            Assert.Empty(
                context.ChangeTracker.Entries());

            await using var verification =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(verification);

            var project =
                await verification.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.OwnerUserId == ownerId);

            Assert.Equal(
                ResearchProjectTemplate.Modular,
                project.Template);

            Assert.Equal(
                1,
                await verification.WorkspaceRevisions
                    .CountAsync(candidate =>
                        candidate.ProjectId == project.Id));

            Assert.Equal(
                1,
                await verification.SourceArchives
                    .CountAsync(candidate =>
                        candidate.ProjectId == project.Id));
        });
    }

    [Fact]
    public Task DifferentOwnersCanUseTheSameProjectName()
    {
        return WithOwnerAsync(firstOwner =>
            WithOwnerAsync(async secondOwner =>
            {
                await using var context =
                    M03PostgreSqlTestDatabase.CreateContext();

                await M03PostgreSqlTestDatabase
                    .VerifyDatabaseAsync(context);

                var service = CreateService(context);

                var request =
                    new CreateResearchBlueprintProjectRequest(
                        "Shared Name",
                        "blank",
                        "1.0");

                var first =
                    await service.CreateOwnedAsync(
                        firstOwner,
                        request);

                var second =
                    await service.CreateOwnedAsync(
                        secondOwner,
                        request);

                Assert.Equal(
                    ResearchProjectCommandStatus.Success,
                    first.Status);

                Assert.Equal(
                    ResearchProjectCommandStatus.Success,
                    second.Status);

                var firstProject =
                    await GetOnlyProjectAsync(firstOwner);

                var secondProject =
                    await GetOnlyProjectAsync(secondOwner);

                Assert.NotEqual(
                    firstProject.Id,
                    secondProject.Id);

                Assert.NotEqual(
                    firstProject.CurrentRevisionId,
                    secondProject.CurrentRevisionId);

                Assert.Equal(
                    firstProject.Name,
                    secondProject.Name);
            }));
    }

    [Theory]
    [InlineData("", "blank", "1.0")]
    [InlineData("Research", "momentum", "1.0")]
    [InlineData("Research", "options", "1.0")]
    [InlineData("Research", "unknown", "1.0")]
    [InlineData("Research", "modular", "2.0")]
    [InlineData("Research", "modular", null)]
    public Task InvalidCreationRequestsAreRejected(
        string? name,
        string? identifier,
        string? version)
    {
        return WithOwnerAsync(async ownerId =>
        {
            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(context);

            var result =
                await CreateService(context)
                    .CreateOwnedAsync(
                        ownerId,
                        new CreateResearchBlueprintProjectRequest(
                            name,
                            identifier,
                            version));

            Assert.Equal(
                ResearchProjectCommandStatus.InvalidInput,
                result.Status);

            Assert.False(
                await context.ResearchProjects
                    .AnyAsync(project =>
                        project.OwnerUserId == ownerId));

            Assert.Empty(
                context.ChangeTracker.Entries());
        });
    }

    private sealed class InjectedCreationFailureException
        : Exception
    {
        public InjectedCreationFailureException()
            : base("Injected initial revision persistence failure.")
        {
        }
    }

    private sealed class RejectInitialRevisionInterceptor
        : SaveChangesInterceptor
    {
        public Guid? ProjectId { get; private set; }

        public Guid? ArchiveId { get; private set; }

        public Guid? RevisionId { get; private set; }

        public override ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            var context = eventData.Context;

            if (context is not null)
            {
                var revision =
                    context.ChangeTracker
                        .Entries<WorkspaceRevision>()
                        .FirstOrDefault(entry =>
                            entry.State == EntityState.Added);

                if (revision is not null)
                {
                    ProjectId =
                        revision.Entity.ProjectId;

                    ArchiveId =
                        revision.Entity.SourceArchiveId;

                    RevisionId =
                        revision.Entity.Id;

                    throw new InjectedCreationFailureException();
                }
            }

            return base.SavingChangesAsync(
                eventData,
                result,
                cancellationToken);
        }
    }

    [Fact]
    public Task RevisionFailureRollsBackEntireProjectCreation()
    {
        return WithOwnerAsync(async ownerId =>
        {
            var interceptor =
                new RejectInitialRevisionInterceptor();

            string connectionString;

            await using (var guarded =
                M03PostgreSqlTestDatabase.CreateContext())
            {
                await M03PostgreSqlTestDatabase
                    .VerifyDatabaseAsync(guarded);

                connectionString =
                    guarded.Database.GetConnectionString()
                    ?? throw new InvalidOperationException(
                        "Missing test connection string.");
            }

            var options =
                new DbContextOptionsBuilder<QuantDeskDbContext>()
                    .UseNpgsql(connectionString)
                    .AddInterceptors(interceptor)
                    .Options;

            await using (var failingContext =
                new QuantDeskDbContext(options))
            {
                await M03PostgreSqlTestDatabase
                    .VerifyDatabaseAsync(failingContext);

                await Assert.ThrowsAsync<
                    InjectedCreationFailureException>(
                    () => CreateService(failingContext)
                        .CreateOwnedAsync(
                            ownerId,
                            new CreateResearchBlueprintProjectRequest(
                                "Rollback Test",
                                "modular",
                                "1.0")));

                Assert.Empty(
                    failingContext.ChangeTracker.Entries());
            }

            Assert.NotNull(interceptor.ProjectId);
            Assert.NotNull(interceptor.ArchiveId);
            Assert.NotNull(interceptor.RevisionId);

            await using var verification =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(verification);

            Assert.False(
                await verification.ResearchProjects
                    .AnyAsync(project =>
                        project.Id == interceptor.ProjectId!.Value));

            Assert.False(
                await verification.SourceArchives
                    .AnyAsync(archive =>
                        archive.Id == interceptor.ArchiveId!.Value));

            Assert.False(
                await verification.WorkspaceRevisions
                    .AnyAsync(revision =>
                        revision.Id == interceptor.RevisionId!.Value));
        });
    }

    [Fact]
    public Task PreCancelledCreationDoesNotPersistAnything()
    {
        return WithOwnerAsync(async ownerId =>
        {
            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(context);

            using var cancellation =
                new CancellationTokenSource();

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    () => CreateService(context)
                        .CreateOwnedAsync(
                            ownerId,
                            new CreateResearchBlueprintProjectRequest(
                                "Cancelled Research",
                                "modular",
                                "1.0"),
                            cancellation.Token));

            Assert.False(
                await context.ResearchProjects
                    .AnyAsync(project =>
                        project.OwnerUserId == ownerId));
        });
    }

    [Fact]
    public Task EmptyOwnerIdentifierIsRejected()
    {
        return WithOwnerAsync(async ownerId =>
        {
            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(context);

            await Assert.ThrowsAsync<ArgumentException>(
                () => CreateService(context)
                    .CreateOwnedAsync(
                        Guid.Empty,
                        new CreateResearchBlueprintProjectRequest(
                            "Research",
                            "blank",
                            "1.0")));

            Assert.False(
                await context.ResearchProjects
                    .AnyAsync(project =>
                        project.OwnerUserId == ownerId));
        });
    }

    [Fact]
    public Task CreationRejectsUnrelatedPendingChanges()
    {
        return WithOwnerAsync(async ownerId =>
        {
            await using var context =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(context);

            var pending = ResearchProject.Create(
                ownerId,
                "Unrelated Pending Project",
                ResearchProjectTemplate.Blank,
                Now);

            context.ResearchProjects.Add(pending);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => CreateService(context)
                    .CreateOwnedAsync(
                        ownerId,
                        new CreateResearchBlueprintProjectRequest(
                            "New Research",
                            "modular",
                            "1.0")));

            Assert.Equal(
                EntityState.Added,
                context.Entry(pending).State);

            await using var verification =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(verification);

            Assert.False(
                await verification.ResearchProjects
                    .AnyAsync(project =>
                        project.OwnerUserId == ownerId));
        });
    }
}
