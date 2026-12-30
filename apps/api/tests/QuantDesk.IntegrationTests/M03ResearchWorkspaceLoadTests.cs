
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

public sealed class M03ResearchWorkspaceLoadTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private sealed record TestEnvironment(
        QuantDeskDbContext Context,
        ResearchWorkspaceService Service,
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
                $"m03-workspace-{tag}",

            Username =
                $"m03_workspace_{tag}",

            Email =
                $"m03_workspace_{tag}@example.invalid",

            CreatedAtUtc = Now
        };

        user.UpdateDisplayName(
            "M03 Workspace Test");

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
                new ResearchWorkspaceService(
                    context,
                    new ZipSourceArchiveReader(),
                    new ZipSourceArchiveWriter(),
                    TimeProvider.System);

            var environment =
                new TestEnvironment(
                    context,
                    service,
                    owner.Id,
                    otherOwner.Id);

            await test(environment);
        }
        finally
        {
            // All writes remain inside the isolated
            // test transaction.

            await transaction.RollbackAsync();
        }
    }

    private static WorkspaceSnapshot CreateWorkspace(
        string mainContent = "print('QuantDesk')\r\n")
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.py",
                    mainContent),

                WorkspaceNode.CreateFolder(
                    "models",
                    null,
                    "models"),

                WorkspaceNode.CreateFile(
                    "pricing",
                    "models",
                    "analyse_\u00E9.py",
                    "# Pricing \u2014 \u0394, \u03C3\n" +
                    "def price():\n    return 100.0\n"),

                WorkspaceNode.CreateFolder(
                    "empty-folder",
                    "models",
                    "empty_folder"),

                WorkspaceNode.CreateFile(
                    "empty-file",
                    null,
                    "empty.py",
                    string.Empty)
            });
    }

    private static async Task<ResearchProject>
        CreateProjectAsync(
            TestEnvironment environment,
            Guid? ownerId = null)
    {
        var project = ResearchProject.Create(
            ownerId ?? environment.OwnerId,
            $"Workspace {Guid.NewGuid():N}",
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
            WorkspaceSnapshot workspace)
    {
        var timestamp =
            project.UpdatedAtUtc.AddMinutes(1);

        var archive =
            new ZipSourceArchiveWriter().Create(
                project.Id,
                workspace,
                timestamp);

        // The archive must exist before the
        // workspace revision can reference it.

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

        // Save the revision and updated project
        // pointer inside the same test transaction.

        await environment.Context.SaveChangesAsync();

        return new SavedRevision(
            revision,
            archive);
    }

    private static void AssertSameWorkspace(
        WorkspaceSnapshot expected,
        WorkspaceSnapshot actual)
    {
        Assert.Equal(
            expected.Nodes.Count,
            actual.Nodes.Count);

        foreach (var expectedNode in expected.Nodes)
        {
            var actualNode =
                actual.GetNode(expectedNode.Id);

            Assert.Equal(
                expectedNode.Id,
                actualNode.Id);

            Assert.Equal(
                expectedNode.ParentId,
                actualNode.ParentId);

            Assert.Equal(
                expectedNode.Name,
                actualNode.Name);

            Assert.Equal(
                expectedNode.Kind,
                actualNode.Kind);

            Assert.Equal(
                expectedNode.Content,
                actualNode.Content);

            Assert.Equal(
                expected.GetPath(expectedNode.Id),
                actual.GetPath(actualNode.Id));
        }
    }

    [Fact]
    public Task UnsavedOwnedProjectReturnsEmptyWorkspace()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            environment.Context.ChangeTracker.Clear();

            var result =
                await environment.Service.LoadOwnedAsync(
                    environment.OwnerId,
                    project.Id);

            Assert.NotNull(result);

            Assert.Equal(
                project.Id,
                result!.Project.Id);

            Assert.Equal(
                project.Name,
                result.Project.Name);

            Assert.False(result.HasRevision);

            Assert.Null(result.Revision);

            Assert.Null(
                result.Project.CurrentRevisionId);

            Assert.Equal(
                0L,
                result.Project.CurrentRevisionNumber);

            Assert.Equal(
                0L,
                result.Project.Version);

            Assert.Empty(result.Workspace.Nodes);

            Assert.False(
                await environment.Context.SourceArchives
                    .AnyAsync(
                        archive =>
                            archive.ProjectId == project.Id));

            Assert.False(
                await environment.Context.WorkspaceRevisions
                    .AnyAsync(
                        revision =>
                            revision.ProjectId == project.Id));
        });
    }

    [Fact]
    public Task SavedEmptyWorkspaceRetainsRevision()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var emptyWorkspace =
                WorkspaceSnapshot.Create(
                    Array.Empty<WorkspaceNode>());

            var saved = await AppendRevisionAsync(
                environment,
                project,
                emptyWorkspace);

            environment.Context.ChangeTracker.Clear();

            var result =
                await environment.Service.LoadOwnedAsync(
                    environment.OwnerId,
                    project.Id);

            Assert.NotNull(result);

            Assert.True(result!.HasRevision);

            Assert.NotNull(result.Revision);

            Assert.Empty(result.Workspace.Nodes);

            Assert.Equal(
                saved.Revision.Id,
                result.Revision!.Id);

            Assert.Equal(
                1L,
                result.Revision.RevisionNumber);

            Assert.Equal(
                saved.Archive.Id,
                result.Revision.SourceArchiveId);

            Assert.Equal(
                1,
                result.Revision.EntryCount);
        });
    }

    [Fact]
    public Task SavedWorkspaceIsReconstructedFromPostgreSql()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var expected =
                CreateWorkspace();

            var saved = await AppendRevisionAsync(
                environment,
                project,
                expected);

            environment.Context.ChangeTracker.Clear();

            var result =
                await environment.Service.LoadOwnedAsync(
                    environment.OwnerId,
                    project.Id);

            Assert.NotNull(result);

            Assert.NotNull(result!.Revision);

            AssertSameWorkspace(
                expected,
                result.Workspace);

            Assert.Equal(
                project.Id,
                result.Project.Id);

            Assert.Equal(
                project.Version,
                result.Project.Version);

            Assert.Equal(
                saved.Revision.Id,
                result.Revision!.Id);

            Assert.Equal(
                saved.Revision.Id,
                result.Project.CurrentRevisionId);

            Assert.Equal(
                saved.Revision.RevisionNumber,
                result.Project.CurrentRevisionNumber);

            Assert.Equal(
                saved.Archive.Id,
                result.Revision.SourceArchiveId);

            Assert.Equal(
                saved.Archive.Digest,
                result.Revision.ArchiveDigest);

            Assert.Equal(
                saved.Archive.CompressedSizeBytes,
                result.Revision.CompressedSizeBytes);

            Assert.Equal(
                saved.Archive.UncompressedSizeBytes,
                result.Revision.UncompressedSizeBytes);

            Assert.Equal(
                saved.Archive.EntryCount,
                result.Revision.EntryCount);

            Assert.Equal(
                saved.Revision.CreatedAtUtc,
                result.Revision.CreatedAtUtc);

            // Loading must not leave tracked
            // research entities or pending writes.

            Assert.Empty(
                environment.Context.ChangeTracker
                    .Entries());

            Assert.False(
                environment.Context.ChangeTracker
                    .HasChanges());
        });
    }

    [Fact]
    public Task LoadingReturnsCurrentRevisionNotPreviousRevision()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var firstWorkspace =
                CreateWorkspace("print('revision 1')\n");

            var first = await AppendRevisionAsync(
                environment,
                project,
                firstWorkspace);

            var secondWorkspace =
                CreateWorkspace("print('revision 2')\n");

            var second = await AppendRevisionAsync(
                environment,
                project,
                secondWorkspace);

            environment.Context.ChangeTracker.Clear();

            var result =
                await environment.Service.LoadOwnedAsync(
                    environment.OwnerId,
                    project.Id);

            Assert.NotNull(result);

            Assert.NotNull(result!.Revision);

            Assert.Equal(
                2L,
                result.Revision!.RevisionNumber);

            Assert.Equal(
                second.Revision.Id,
                result.Revision.Id);

            Assert.Equal(
                second.Archive.Id,
                result.Revision.SourceArchiveId);

            Assert.Equal(
                "print('revision 2')\n",
                result.Workspace.GetNode("main").Content);

            AssertSameWorkspace(
                secondWorkspace,
                result.Workspace);

            // The previous revision and archive
            // must remain independently persisted.

            var previousArchive =
                await environment.Context.SourceArchives
                    .AsNoTracking()
                    .SingleAsync(
                        archive =>
                            archive.Id == first.Archive.Id &&
                            archive.ProjectId == project.Id);

            var previousWorkspace =
                new ZipSourceArchiveReader().Read(
                    previousArchive);

            AssertSameWorkspace(
                firstWorkspace,
                previousWorkspace);

            Assert.Equal(
                2,
                await environment.Context.WorkspaceRevisions
                    .CountAsync(
                        revision =>
                            revision.ProjectId == project.Id));

            Assert.Equal(
                2,
                await environment.Context.SourceArchives
                    .CountAsync(
                        archive =>
                            archive.ProjectId == project.Id));
        });
    }

    [Fact]
    public Task ForeignOwnedWorkspaceIsNotAccessible()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project = await CreateProjectAsync(
                environment,
                environment.OtherOwnerId);

            await AppendRevisionAsync(
                environment,
                project,
                CreateWorkspace());

            environment.Context.ChangeTracker.Clear();

            var denied =
                await environment.Service.LoadOwnedAsync(
                    environment.OwnerId,
                    project.Id);

            Assert.Null(denied);

            // The actual owner can still load it.

            var allowed =
                await environment.Service.LoadOwnedAsync(
                    environment.OtherOwnerId,
                    project.Id);

            Assert.NotNull(allowed);

            Assert.True(allowed!.HasRevision);

            Assert.Equal(
                "print('QuantDesk')\r\n",
                allowed.Workspace.GetNode("main").Content);
        });
    }

    [Fact]
    public Task NonexistentProjectReturnsNull()
    {
        return WithDatabaseAsync(async environment =>
        {
            var result =
                await environment.Service.LoadOwnedAsync(
                    environment.OwnerId,
                    Guid.NewGuid());

            Assert.Null(result);
        });
    }

    [Fact]
    public Task SoftDeletedWorkspaceIsNotAccessible()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var saved = await AppendRevisionAsync(
                environment,
                project,
                CreateWorkspace());

            project.MarkDeleted(
                project.UpdatedAtUtc.AddMinutes(1));

            await environment.Context.SaveChangesAsync();

            environment.Context.ChangeTracker.Clear();

            var result =
                await environment.Service.LoadOwnedAsync(
                    environment.OwnerId,
                    project.Id);

            Assert.Null(result);

            // Soft deletion hides the project but
            // does not remove its immutable history.

            Assert.True(
                await environment.Context.WorkspaceRevisions
                    .AnyAsync(
                        revision =>
                            revision.Id == saved.Revision.Id &&
                            revision.ProjectId == project.Id));

            Assert.True(
                await environment.Context.SourceArchives
                    .AnyAsync(
                        archive =>
                            archive.Id == saved.Archive.Id &&
                            archive.ProjectId == project.Id));
        });
    }

    [Fact]
    public Task InvalidStoredArchivePropagatesIntegrityFailure()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            var timestamp =
                project.UpdatedAtUtc.AddMinutes(1);

            // Construct an intentionally invalid ZIP
            // with valid domain metadata and SHA-256.

            var invalidBytes = Encoding.UTF8.GetBytes(
                "This is not a valid ZIP source archive.");

            var invalidArchive =
                SourceArchive.CreateFromValidatedArchive(
                    project.Id,
                    invalidBytes,
                    invalidBytes.LongLength,
                    1,
                    timestamp);

            Assert.True(
                invalidArchive.VerifyIntegrity());

            environment.Context.SourceArchives.Add(
                invalidArchive);

            await environment.Context.SaveChangesAsync();

            var revision =
                project.CreateNextRevision(
                    null,
                    invalidArchive,
                    timestamp);

            environment.Context.WorkspaceRevisions.Add(
                revision);

            await environment.Context.SaveChangesAsync();

            environment.Context.ChangeTracker.Clear();

            // Foreign owners must not reach
            // the archive reconstruction operation.

            var denied =
                await environment.Service.LoadOwnedAsync(
                    environment.OtherOwnerId,
                    project.Id);

            Assert.Null(denied);

            // For the authorized owner, corruption
            // is an integrity failure, not an empty
            // workspace or ordinary not-found result.

            await Assert.ThrowsAsync<InvalidDataException>(
                () =>
                    environment.Service.LoadOwnedAsync(
                        environment.OwnerId,
                        project.Id));
        });
    }

    [Fact]
    public Task EmptyOwnerIdentifierIsRejected()
    {
        return WithDatabaseAsync(async environment =>
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () =>
                    environment.Service.LoadOwnedAsync(
                        Guid.Empty,
                        Guid.NewGuid()));
        });
    }

    [Fact]
    public Task EmptyProjectIdentifierReturnsNull()
    {
        return WithDatabaseAsync(async environment =>
        {
            var result =
                await environment.Service.LoadOwnedAsync(
                    environment.OwnerId,
                    Guid.Empty);

            Assert.Null(result);
        });
    }

    [Fact]
    public Task CancelledLoadPropagatesCancellation()
    {
        return WithDatabaseAsync(async environment =>
        {
            var project =
                await CreateProjectAsync(environment);

            using var cancellation =
                new CancellationTokenSource();

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    () =>
                        environment.Service.LoadOwnedAsync(
                            environment.OwnerId,
                            project.Id,
                            cancellation.Token));
        });
    }
}
