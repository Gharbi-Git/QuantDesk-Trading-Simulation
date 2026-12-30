
using System.Text;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchWorkspaceHistoryTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private sealed record TestEnvironment(
        QuantDeskDbContext Context,
        ResearchWorkspaceHistoryService Service,
        Guid OwnerId,
        Guid OtherOwnerId);

    private sealed record SavedRevision(
        WorkspaceRevision Revision,
        SourceArchive Archive);

    private static Utilisateur CreateUser()
    {
        var id = Guid.NewGuid();

        var tag = id.ToString("N");

        var user = new Utilisateur
        {
            Id = id,

            KeycloakSubject =
                $"m03-history-{tag}",

            Username =
                $"m03_history_{tag}",

            Email =
                $"m03_history_{tag}@example.invalid",

            CreatedAtUtc = Now
        };

        user.UpdateDisplayName(
            "M03 Workspace History Test");

        return user;
    }

    private static async Task WithDatabaseAsync(
        Func<TestEnvironment, Task> test)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        await using var transaction =
            await context.Database
                .BeginTransactionAsync();

        try
        {
            var owner = CreateUser();

            var otherOwner = CreateUser();

            context.Utilisateurs.AddRange(
                owner,
                otherOwner);

            await context.SaveChangesAsync();

            var service =
                new ResearchWorkspaceHistoryService(
                    context,
                    new ZipSourceArchiveReader());

            await test(
                new TestEnvironment(
                    context,
                    service,
                    owner.Id,
                    otherOwner.Id));
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    private static WorkspaceSnapshot CreateWorkspace(
        string source)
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
                    "analyse_\u00E9.py",
                    "# Pricing \u0394\n"),

                WorkspaceNode.CreateFolder(
                    "empty-folder",
                    "models",
                    "empty_folder")
            });
    }

    private static async Task<ResearchProject>
        CreateProjectAsync(
            TestEnvironment environment,
            Guid? ownerId = null)
    {
        var project = ResearchProject.Create(
            ownerId ?? environment.OwnerId,
            $"History {Guid.NewGuid():N}",
            ResearchProjectTemplate.Blank,
            Now);

        environment.Context.ResearchProjects.Add(
            project);

        await environment.Context.SaveChangesAsync();

        return project;
    }

    private static async Task<SavedRevision>
        AppendRevisionAsync(
            TestEnvironment environment,
            ResearchProject project,
            string source,
            bool corruptArchive = false)
    {
        var timestamp =
            project.UpdatedAtUtc.AddMinutes(1);

        SourceArchive archive;

        if (corruptArchive)
        {
            var bytes = Encoding.UTF8.GetBytes(
                "Invalid ZIP archive.");

            archive =
                SourceArchive.CreateFromValidatedArchive(
                    project.Id,
                    bytes,
                    bytes.LongLength,
                    1,
                    timestamp);
        }
        else
        {
            archive =
                new ZipSourceArchiveWriter().Create(
                    project.Id,
                    CreateWorkspace(source),
                    timestamp);
        }

        environment.Context.SourceArchives.Add(
            archive);

        await environment.Context.SaveChangesAsync();

        var revision =
            project.CreateNextRevision(
                project.CurrentRevisionId,
                archive,
                timestamp);

        environment.Context.WorkspaceRevisions.Add(
            revision);

        await environment.Context.SaveChangesAsync();

        return new SavedRevision(
            revision,
            archive);
    }

    private static async Task<SavedRevision[]>
        SeedRevisionsAsync(
            TestEnvironment environment,
            ResearchProject project,
            int count)
    {
        var revisions = new List<SavedRevision>();

        for (var index = 1;
             index <= count;
             index++)
        {
            revisions.Add(
                await AppendRevisionAsync(
                    environment,
                    project,
                    $"print('revision {index}')\r\n"));
        }

        return revisions.ToArray();
    }

    [Fact]
    public Task UnsavedProjectHasEmptyHistory()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var result =
                await environment.Service.ListOwnedAsync(
                    environment.OwnerId,
                    project.Id);

            Assert.NotNull(result);

            Assert.Equal(
                project.Id,
                result!.ProjectId);

            Assert.Null(result.CurrentRevisionId);

            Assert.Equal(
                0L,
                result.CurrentRevisionNumber);

            Assert.Equal(
                50,
                result.Limit);

            Assert.Empty(result.Items);

            Assert.False(result.HasMore);

            Assert.Null(
                result.NextBeforeRevisionNumber);

            var revision =
                await environment.Service
                    .LoadRevisionOwnedAsync(
                        environment.OwnerId,
                        project.Id,
                        Guid.NewGuid());

            Assert.Null(revision);
        });
    }

    [Fact]
    public Task HistoryIsOrderedAndPaginated()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var saved = await SeedRevisionsAsync(
                environment,
                project,
                3);

            environment.Context.ChangeTracker.Clear();

            var firstPage =
                await environment.Service.ListOwnedAsync(
                    environment.OwnerId,
                    project.Id,
                    limit: 2);

            Assert.NotNull(firstPage);

            Assert.Equal(
                new long[] { 3, 2 },
                firstPage!.Items
                    .Select(item => item.RevisionNumber)
                    .ToArray());

            Assert.Equal(
                saved[2].Revision.Id,
                firstPage.CurrentRevisionId);

            Assert.Equal(
                3L,
                firstPage.CurrentRevisionNumber);

            Assert.True(firstPage.HasMore);

            Assert.Equal(
                2L,
                firstPage.NextBeforeRevisionNumber!.Value);

            var newest = firstPage.Items[0];

            Assert.Equal(
                saved[2].Archive.Id,
                newest.SourceArchiveId);

            Assert.Equal(
                saved[2].Archive.Digest,
                newest.ArchiveDigest);

            Assert.Equal(
                saved[2].Archive.CompressedSizeBytes,
                newest.CompressedSizeBytes);

            Assert.Equal(
                saved[2].Archive.UncompressedSizeBytes,
                newest.UncompressedSizeBytes);

            Assert.Equal(
                saved[2].Archive.EntryCount,
                newest.EntryCount);

            var secondPage =
                await environment.Service.ListOwnedAsync(
                    environment.OwnerId,
                    project.Id,
                    firstPage.NextBeforeRevisionNumber,
                    limit: 2);

            Assert.NotNull(secondPage);

            var oldest =
                Assert.Single(secondPage!.Items);

            Assert.Equal(
                1L,
                oldest.RevisionNumber);

            Assert.Equal(
                saved[0].Revision.Id,
                oldest.Id);

            Assert.False(secondPage.HasMore);

            Assert.Null(
                secondPage.NextBeforeRevisionNumber);

            Assert.Empty(
                environment.Context.ChangeTracker
                    .Entries());
        });
    }

    [Fact]
    public Task CursorRemainsStableWhenNewRevisionIsAdded()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            await SeedRevisionsAsync(
                environment,
                project,
                4);

            var firstPage =
                await environment.Service.ListOwnedAsync(
                    environment.OwnerId,
                    project.Id,
                    limit: 2);

            Assert.NotNull(firstPage);

            Assert.Equal(
                new long[] { 4, 3 },
                firstPage!.Items
                    .Select(item => item.RevisionNumber)
                    .ToArray());

            Assert.Equal(
                3L,
                firstPage.NextBeforeRevisionNumber!.Value);

            await AppendRevisionAsync(
                environment,
                project,
                "print('new revision')\n");

            var secondPage =
                await environment.Service.ListOwnedAsync(
                    environment.OwnerId,
                    project.Id,
                    firstPage.NextBeforeRevisionNumber,
                    limit: 2);

            Assert.NotNull(secondPage);

            Assert.Equal(
                new long[] { 2, 1 },
                secondPage!.Items
                    .Select(item => item.RevisionNumber)
                    .ToArray());

            Assert.Equal(
                5L,
                secondPage.CurrentRevisionNumber);

            Assert.False(secondPage.HasMore);
        });
    }

    [Fact]
    public Task HistoricalWorkspacePreservesOriginalContent()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var saved = await SeedRevisionsAsync(
                environment,
                project,
                3);

            project.Rename(
                "Renamed Research",
                project.UpdatedAtUtc.AddMinutes(1));

            await environment.Context.SaveChangesAsync();

            environment.Context.ChangeTracker.Clear();

            var historical =
                await environment.Service
                    .LoadRevisionOwnedAsync(
                        environment.OwnerId,
                        project.Id,
                        saved[0].Revision.Id);

            Assert.NotNull(historical);

            Assert.Equal(
                1L,
                historical!.Revision.RevisionNumber);

            Assert.Equal(
                saved[0].Revision.Id,
                historical.Revision.Id);

            Assert.Equal(
                saved[0].Archive.Digest,
                historical.Revision.ArchiveDigest);

            Assert.Equal(
                "print('revision 1')\r\n",
                historical.Workspace
                    .GetNode("main").Content);

            Assert.Equal(
                "models/analyse_\u00E9.py",
                historical.Workspace.GetPath("pricing"));

            Assert.Equal(
                "# Pricing \u0394\n",
                historical.Workspace
                    .GetNode("pricing").Content);

            Assert.True(
                historical.Workspace
                    .GetNode("empty-folder").IsFolder);

            Assert.Empty(
                environment.Context.ChangeTracker
                    .Entries());

            var persisted =
                await environment.Context.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(
                        candidate =>
                            candidate.Id == project.Id);

            Assert.Equal(
                saved[2].Revision.Id,
                persisted.CurrentRevisionId);

            Assert.Equal(
                3L,
                persisted.CurrentRevisionNumber);

            Assert.Equal(
                4L,
                persisted.Version);

            Assert.Equal(
                "Renamed Research",
                persisted.Name);
        });
    }

    [Fact]
    public Task CurrentRevisionCanAlsoBeLoadedThroughHistory()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var saved = await SeedRevisionsAsync(
                environment,
                project,
                2);

            environment.Context.ChangeTracker.Clear();

            var historical =
                await environment.Service
                    .LoadRevisionOwnedAsync(
                        environment.OwnerId,
                        project.Id,
                        saved[1].Revision.Id);

            var currentService =
                new ResearchWorkspaceService(
                    environment.Context,
                    new ZipSourceArchiveReader(),
                    new ZipSourceArchiveWriter(),
                    TimeProvider.System);

            var current =
                await currentService.LoadOwnedAsync(
                    environment.OwnerId,
                    project.Id);

            Assert.NotNull(historical);

            Assert.NotNull(current);

            Assert.Equal(
                current!.Revision,
                historical!.Revision);

            Assert.Equal(
                current.Workspace.Nodes.Count,
                historical.Workspace.Nodes.Count);

            foreach (var node in current.Workspace.Nodes)
            {
                var restored =
                    historical.Workspace
                        .GetNode(node.Id);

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
                    current.Workspace.GetPath(node.Id),
                    historical.Workspace.GetPath(node.Id));
            }
        });
    }

    [Theory]
    [InlineData("foreign")]
    [InlineData("missing")]
    [InlineData("deleted")]
    public Task InaccessibleProjectHistoryIsHidden(
        string scenario)
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(
                    environment,
                    scenario == "foreign"
                        ? environment.OtherOwnerId
                        : environment.OwnerId);

            var saved =
                await AppendRevisionAsync(
                    environment,
                    project,
                    "print('private')");

            if (scenario == "deleted")
            {
                project.MarkDeleted(
                    project.UpdatedAtUtc.AddMinutes(1));

                await environment.Context
                    .SaveChangesAsync();
            }

            var projectId = scenario == "missing"
                ? Guid.NewGuid()
                : project.Id;

            var page =
                await environment.Service.ListOwnedAsync(
                    environment.OwnerId,
                    projectId);

            var revision =
                await environment.Service
                    .LoadRevisionOwnedAsync(
                        environment.OwnerId,
                        projectId,
                        saved.Revision.Id);

            Assert.Null(page);

            Assert.Null(revision);
        });
    }

    [Fact]
    public Task RevisionCannotBeLoadedThroughAnotherProject()
    {
        return WithDatabaseAsync(async environment =>
        {
            // Both projects belong to the same owner.
            // Revision membership is still mandatory.

            var first =
                await CreateProjectAsync(environment);

            var second =
                await CreateProjectAsync(environment);

            var firstSaved =
                await AppendRevisionAsync(
                    environment,
                    first,
                    "print('first project')");

            await AppendRevisionAsync(
                environment,
                second,
                "print('second project')");

            var denied =
                await environment.Service
                    .LoadRevisionOwnedAsync(
                        environment.OwnerId,
                        second.Id,
                        firstSaved.Revision.Id);

            Assert.Null(denied);

            var allowed =
                await environment.Service
                    .LoadRevisionOwnedAsync(
                        environment.OwnerId,
                        first.Id,
                        firstSaved.Revision.Id);

            Assert.NotNull(allowed);
        });
    }

    [Fact]
    public Task MissingAndEmptyRevisionIdentifiersReturnNull()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            await AppendRevisionAsync(
                environment,
                project,
                "print('current')");

            foreach (var revisionId in new[]
            {
                Guid.Empty,
                Guid.NewGuid()
            })
            {
                var result =
                    await environment.Service
                        .LoadRevisionOwnedAsync(
                            environment.OwnerId,
                            project.Id,
                            revisionId);

                Assert.Null(result);
            }

            var emptyPage =
                await environment.Service.ListOwnedAsync(
                    environment.OwnerId,
                    project.Id,
                    beforeRevisionNumber: 1);

            Assert.NotNull(emptyPage);

            Assert.Empty(emptyPage!.Items);

            Assert.False(emptyPage.HasMore);
        });
    }

    [Theory]
    [InlineData(0L, 50)]
    [InlineData(-1L, 50)]
    [InlineData(null, 0)]
    [InlineData(null, 101)]
    public Task InvalidPaginationIsRejected(
        long? beforeRevisionNumber,
        int limit)
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            await Assert.ThrowsAsync<
                ArgumentOutOfRangeException>(
                    () => environment.Service.ListOwnedAsync(
                        environment.OwnerId,
                        project.Id,
                        beforeRevisionNumber,
                        limit));
        });
    }

    [Fact]
    public Task HistoryMetadataDoesNotRequireArchiveDecoding()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var saved =
                await AppendRevisionAsync(
                    environment,
                    project,
                    string.Empty,
                    corruptArchive: true);

            environment.Context.ChangeTracker.Clear();

            // The history listing needs metadata only.

            var history =
                await environment.Service.ListOwnedAsync(
                    environment.OwnerId,
                    project.Id);

            Assert.NotNull(history);

            var item =
                Assert.Single(history!.Items);

            Assert.Equal(
                saved.Revision.Id,
                item.Id);

            Assert.Equal(
                saved.Archive.Digest,
                item.ArchiveDigest);

            // The actual workspace load must validate
            // the archive and detect corruption.

            await Assert.ThrowsAsync<InvalidDataException>(
                () => environment.Service
                    .LoadRevisionOwnedAsync(
                        environment.OwnerId,
                        project.Id,
                        saved.Revision.Id));
        });
    }

    [Fact]
    public Task EmptyOwnerIdentifierIsRejected()
    {
        return WithDatabaseAsync(async environment =>
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => environment.Service.ListOwnedAsync(
                    Guid.Empty,
                    Guid.NewGuid()));

            await Assert.ThrowsAsync<ArgumentException>(
                () => environment.Service
                    .LoadRevisionOwnedAsync(
                        Guid.Empty,
                        Guid.NewGuid(),
                        Guid.NewGuid()));
        });
    }

    [Fact]
    public Task HistoryOperationsPropagateCancellation()
    {
        return WithDatabaseAsync(async environment =>
        {
            using var cancellation =
                new CancellationTokenSource();

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    () => environment.Service.ListOwnedAsync(
                        environment.OwnerId,
                        Guid.NewGuid(),
                        cancellationToken:
                            cancellation.Token));

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    () => environment.Service
                        .LoadRevisionOwnedAsync(
                            environment.OwnerId,
                            Guid.NewGuid(),
                            Guid.NewGuid(),
                            cancellation.Token));
        });
    }
}
