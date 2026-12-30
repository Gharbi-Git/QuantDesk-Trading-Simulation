
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Blueprints;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchWorkspaceMetadataConcurrencyTests
{
    private const string OriginalName =
        "Original Quantitative Research";

    private const string RenamedName =
        "Renamed Quantitative Research";

    private const string UpdatedSource =
        "# Updated quantitative research\n"
        + "model_version = 2\n";

    // Pause the designated operation before it can acquire
    // the project row lock (workspace) or persist its tracked
    // metadata mutation (rename/delete). The competing
    // operation must be able to commit before release.

    private sealed class PausedWriteGate
    {
        private readonly TaskCompletionSource<bool> _reached =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource<bool> _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task PauseAsync(
            CancellationToken cancellationToken)
        {
            _reached.TrySetResult(true);

            await _released.Task.WaitAsync(
                TimeSpan.FromSeconds(40),
                cancellationToken);
        }

        public Task WaitUntilReachedAsync(
            CancellationToken cancellationToken)
        {
            return _reached.Task.WaitAsync(
                TimeSpan.FromSeconds(20),
                cancellationToken);
        }

        public void Release()
        {
            _released.TrySetResult(true);
        }
    }

    private sealed class PausedProjectLockInterceptor(
        PausedWriteGate gate)
        : DbCommandInterceptor
    {
        private int _entered;

        public override async ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(
                    "FROM research_projects",
                    StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains(
                    "FOR UPDATE",
                    StringComparison.OrdinalIgnoreCase)
                && Interlocked.Exchange(ref _entered, 1) == 0)
            {
                Assert.NotNull(eventData.Context?.Database.CurrentTransaction);

                await gate.PauseAsync(cancellationToken);
            }

            // Resume the actual locking query, not a simulated result.
            return result;
        }
    }

    private sealed class PausedMetadataWriteInterceptor(
        PausedWriteGate gate)
        : SaveChangesInterceptor
    {
        private int _entered;

        public override async ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _entered, 1) == 0)
            {
                Assert.NotNull(eventData.Context);

                // Metadata writes may use EF Core's implicit transaction.
                await gate.PauseAsync(cancellationToken);
            }

            return result;
        }
    }

    private static async Task<QuantDeskDbContext>
        CreatePausedContextAsync(
            PausedWriteGate gate,
            bool pauseWorkspaceBeforeLock)
    {
        await using var guarded =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(guarded);

        var connectionString =
            guarded.Database.GetConnectionString()
            ?? throw new InvalidOperationException(
                "Missing M03 test connection string.");

        IInterceptor interceptor = pauseWorkspaceBeforeLock
            ? new PausedProjectLockInterceptor(gate)
            : new PausedMetadataWriteInterceptor(gate);

        var options =
            new DbContextOptionsBuilder<QuantDeskDbContext>()
                .UseNpgsql(connectionString)
                .AddInterceptors(interceptor)
                .Options;

        var database =
            new QuantDeskDbContext(options);

        try
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            return database;
        }
        catch
        {
            await database.DisposeAsync();

            throw;
        }
    }

    private static ResearchBlueprintProjectCreationService
        CreateBlueprintService(
            QuantDeskDbContext database)
    {
        return new ResearchBlueprintProjectCreationService(
            database,

            new ResearchWorkspaceScaffoldGenerator(
                new ResearchBlueprintCatalog()),

            new ZipSourceArchiveWriter(),

            TimeProvider.System);
    }

    private static ResearchWorkspaceService
        CreateWorkspaceService(
            QuantDeskDbContext database)
    {
        return new ResearchWorkspaceService(
            database,
            new ZipSourceArchiveReader(),
            new ZipSourceArchiveWriter(),
            TimeProvider.System);
    }

    private static ResearchProjectService
        CreateProjectService(
            QuantDeskDbContext database)
    {
        return new ResearchProjectService(
            database,
            TimeProvider.System);
    }

    private static WorkspaceSnapshot CreateUpdatedWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "research-main",
                    null,
                    "main.py",
                    UpdatedSource)
            });
    }

    private static async Task<ResearchProjectSnapshot>
        SeedProjectAsync(Guid ownerUserId)
    {
        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var service =
            CreateBlueprintService(database);

        var result =
            await service.CreateOwnedAsync(
                ownerUserId,
                new CreateResearchBlueprintProjectRequest(
                    OriginalName,
                    "blank",
                    "1.0"));

        Assert.True(result.IsSuccess);

        var project =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.OwnerUserId == ownerUserId);

        Assert.Equal(1L, project.Version);

        Assert.Equal(
            1L,
            project.CurrentRevisionNumber);

        Assert.NotNull(
            project.CurrentRevisionId);

        return ResearchProjectSnapshot.FromProject(
            project);
    }

    private static Task<ResearchProjectCommandResult>
        MutateProjectAsync(
            ResearchProjectService service,
            Guid ownerUserId,
            ResearchProjectSnapshot original,
            bool delete,
            CancellationToken cancellationToken)
    {
        if (delete)
        {
            return service.DeleteOwnedAsync(
                ownerUserId,
                original.Id,
                new DeleteResearchProjectRequest(
                    original.Version),
                cancellationToken);
        }

        return service.RenameOwnedAsync(
            ownerUserId,
            original.Id,
            new RenameResearchProjectRequest(
                RenamedName,
                original.Version),
            cancellationToken);
    }

    private static async Task<(
        TPaused Paused,
        TCompeting Competing)>
        ExecuteOrderedRaceAsync<TPaused, TCompeting>(
            PausedWriteGate gate,
            Func<CancellationToken, Task<TPaused>>
                pausedOperation,
            Func<CancellationToken, Task<TCompeting>>
                competingOperation,
            CancellationToken cancellationToken)
    {
        var pausedTask =
            pausedOperation(cancellationToken);

        TCompeting competingResult;

        try
        {
            // Ensure the paused operation has already
            // loaded and validated the original state.

            await gate.WaitUntilReachedAsync(
                cancellationToken);

            // The competing operation must complete
            // before the paused writer is released.

            competingResult =
                await competingOperation(
                    cancellationToken);
        }
        finally
        {
            // Always release and observe the paused
            // task before disposing either DbContext.

            gate.Release();

            await pausedTask;
        }

        return (
            await pausedTask,
            competingResult);
    }

    private static async Task AssertFinalStateAsync(
        Guid ownerUserId,
        ResearchProjectSnapshot original,
        bool workspaceWon,
        bool delete)
    {
        await using var verification =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(verification);

        var project =
            await verification.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == original.Id);

        Assert.Equal(
            ownerUserId,
            project.OwnerUserId);

        // Exactly one competing operation may
        // advance the project concurrency version.

        Assert.Equal(
            original.Version + 1,
            project.Version);

        Assert.Equal(
            original.Template,
            project.Template);

        Assert.Equal(
            original.BlueprintVersion,
            project.BlueprintVersion);

        Assert.Equal(
            original.CreatedAtUtc,
            project.CreatedAtUtc);

        Assert.True(
            project.UpdatedAtUtc >=
            original.UpdatedAtUtc);

        var expectedDeleted =
            !workspaceWon && delete;

        var expectedName =
            !workspaceWon && !delete
                ? RenamedName
                : OriginalName;

        Assert.Equal(
            expectedDeleted,
            project.IsDeleted);

        Assert.Equal(
            expectedDeleted,
            project.DeletedAtUtc.HasValue);

        Assert.Equal(
            expectedName,
            project.Name);

        var expectedRevisionNumber =
            workspaceWon ? 2L : 1L;

        Assert.Equal(
            expectedRevisionNumber,
            project.CurrentRevisionNumber);

        var revisions =
            await verification.WorkspaceRevisions
                .AsNoTracking()
                .Where(revision =>
                    revision.ProjectId == original.Id)
                .OrderBy(revision =>
                    revision.RevisionNumber)
                .ToArrayAsync();

        var archives =
            await verification.SourceArchives
                .AsNoTracking()
                .Where(archive =>
                    archive.ProjectId == original.Id)
                .ToArrayAsync();

        Assert.Equal(
            checked((int)expectedRevisionNumber),
            revisions.Length);

        Assert.Equal(
            revisions.Length,
            archives.Length);

        Assert.Equal(
            revisions[^1].Id,
            project.CurrentRevisionId);

        Assert.Equal(
            original.CurrentRevisionId,
            revisions[0].Id);

        Assert.Equal(
            1L,
            revisions[0].RevisionNumber);

        // Every committed archive must be referenced
        // by exactly one committed revision.

        var archiveIds =
            archives.Select(archive =>
                archive.Id)
                .ToHashSet();

        var referencedArchiveIds =
            revisions.Select(revision =>
                revision.SourceArchiveId)
                .ToHashSet();

        Assert.Equal(
            revisions.Length,
            referencedArchiveIds.Count);

        Assert.True(
            archiveIds.SetEquals(
                referencedArchiveIds));

        var reader =
            new ZipSourceArchiveReader();

        foreach (var archive in archives)
        {
            Assert.True(
                archive.VerifyIntegrity());

            Assert.NotNull(
                reader.Read(archive));
        }

        // The initial blank workspace must remain
        // immutable, including after soft deletion.

        var originalArchive =
            Assert.Single(
                archives,
                archive =>
                    archive.Id ==
                    revisions[0].SourceArchiveId);

        var originalWorkspace =
            reader.Read(originalArchive);

        Assert.Empty(
            originalWorkspace.Nodes);

        var workspaceService =
            CreateWorkspaceService(verification);

        var historyService =
            new ResearchWorkspaceHistoryService(
                verification,
                new ZipSourceArchiveReader());

        var current =
            await workspaceService.LoadOwnedAsync(
                ownerUserId,
                original.Id);

        if (expectedDeleted)
        {
            // The database retains the archive,
            // but the owner can no longer access
            // the deleted project's workspace.

            Assert.Null(current);

            Assert.Null(
                await historyService.ListOwnedAsync(
                    ownerUserId,
                    original.Id));

            Assert.Null(
                await historyService.LoadRevisionOwnedAsync(
                    ownerUserId,
                    original.Id,
                    original.CurrentRevisionId!.Value));

            return;
        }

        Assert.NotNull(current);

        Assert.NotNull(current!.Revision);

        Assert.Equal(
            project.Version,
            current.Project.Version);

        Assert.Equal(
            project.CurrentRevisionId,
            current.Revision!.Id);

        Assert.Equal(
            expectedName,
            current.Project.Name);

        if (workspaceWon)
        {
            Assert.Equal(
                2L,
                revisions[1].RevisionNumber);

            Assert.NotEqual(
                original.CurrentRevisionId,
                project.CurrentRevisionId);

            var node =
                Assert.Single(
                    current.Workspace.Nodes);

            Assert.Equal(
                "research-main",
                node.Id);

            Assert.Equal(
                "main.py",
                node.Name);

            Assert.Equal(
                UpdatedSource,
                node.Content);
        }
        else
        {
            Assert.Equal(
                original.CurrentRevisionId,
                project.CurrentRevisionId);

            Assert.Empty(
                current.Workspace.Nodes);
        }

        var history =
            await historyService.ListOwnedAsync(
                ownerUserId,
                original.Id);

        Assert.NotNull(history);

        Assert.Equal(
            checked((int)expectedRevisionNumber),
            history!.Items.Count);

        Assert.Equal(
            project.CurrentRevisionId,
            history.CurrentRevisionId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MetadataMutationWinningRejectsStaleWorkspaceSave(
        bool delete)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var original =
            await SeedProjectAsync(
                fixture.OwnerId);

        var gate =
            new PausedWriteGate();

        using var timeout =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(60));

        // Pause after the workspace has validated the original state,
        // but before SELECT FOR UPDATE locks the project row.
        // The rename/delete can therefore acquire and commit first.

        await using var saveDatabase =
            await CreatePausedContextAsync(
                gate,
                pauseWorkspaceBeforeLock: true);

        await using var metadataDatabase =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(
                metadataDatabase);

        var workspaceService =
            CreateWorkspaceService(saveDatabase);

        var projectService =
            CreateProjectService(metadataDatabase);

        var workspace =
            CreateUpdatedWorkspace();

        var results =
            await ExecuteOrderedRaceAsync(
                gate,

                cancellationToken =>
                    workspaceService.SaveOwnedAsync(
                        fixture.OwnerId,
                        original.Id,
                        new SaveResearchWorkspaceRequest(
                            original.CurrentRevisionId,
                            workspace),
                        cancellationToken),

                cancellationToken =>
                    MutateProjectAsync(
                        projectService,
                        fixture.OwnerId,
                        original,
                        delete,
                        cancellationToken),

                timeout.Token);

        var saveResult =
            results.Paused;

        var metadataResult =
            results.Competing;

        // The rename or deletion must win.

        Assert.True(
            metadataResult.IsSuccess);

        // The stale workspace save must not
        // overwrite the newer project version.

        Assert.False(
            saveResult.IsSuccess);

        // A soft-deleted project is excluded by the owned, active
        // row-lock predicate and is therefore no longer accessible.
        // Rename keeps the project accessible but advances its version.
        Assert.Equal(
            delete
                ? ResearchWorkspaceSaveStatus.NotFound
                : ResearchWorkspaceSaveStatus.VersionConflict,
            saveResult.Status);

        Assert.Null(
            saveResult.Receipt);

        // The lock/revalidation rejects the stale save before inserts.
        // Verify the exact original graph, counts, integrity and winner.

        await AssertFinalStateAsync(
            fixture.OwnerId,
            original,
            workspaceWon: false,
            delete: delete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceSaveWinningRejectsStaleMetadataMutation(
        bool delete)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var original =
            await SeedProjectAsync(
                fixture.OwnerId);

        var gate =
            new PausedWriteGate();

        using var timeout =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(60));

        // Pause the rename or deletion after it
        // has loaded and modified the original
        // tracked project entity.

        await using var metadataDatabase =
            await CreatePausedContextAsync(
                gate,
                pauseWorkspaceBeforeLock: false);

        await using var saveDatabase =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(saveDatabase);

        var projectService =
            CreateProjectService(metadataDatabase);

        var workspaceService =
            CreateWorkspaceService(saveDatabase);

        var workspace =
            CreateUpdatedWorkspace();

        var results =
            await ExecuteOrderedRaceAsync(
                gate,

                cancellationToken =>
                    MutateProjectAsync(
                        projectService,
                        fixture.OwnerId,
                        original,
                        delete,
                        cancellationToken),

                cancellationToken =>
                    workspaceService.SaveOwnedAsync(
                        fixture.OwnerId,
                        original.Id,
                        new SaveResearchWorkspaceRequest(
                            original.CurrentRevisionId,
                            workspace),
                        cancellationToken),

                timeout.Token);

        var metadataResult =
            results.Paused;

        var saveResult =
            results.Competing;

        // The workspace save must win.

        Assert.True(
            saveResult.IsSuccess);

        Assert.NotNull(
            saveResult.Receipt);

        Assert.True(
            saveResult.Receipt!.CreatedNewRevision);

        Assert.Equal(
            2L,
            saveResult.Receipt.Revision.RevisionNumber);

        Assert.Equal(
            2L,
            saveResult.Receipt.Project.Version);

        // The stale metadata mutation must fail
        // rather than modify or delete the project.

        Assert.False(
            metadataResult.IsSuccess);

        Assert.Equal(
            ResearchProjectCommandStatus.VersionConflict,
            metadataResult.Status);

        await AssertFinalStateAsync(
            fixture.OwnerId,
            original,
            workspaceWon: true,
            delete: delete);
    }
}
