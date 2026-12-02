
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using QuantDesk.Api.Research;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Blueprints;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchWorkspaceFinalConcurrencyTests
{
    private const string ChangedSource =
        "# Quantitative research\n"
        + "model_version = 2\n";

    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    // ---------------------------------------------------
    // Test-only synchronization infrastructure
    // ---------------------------------------------------

    private sealed class PauseGate(int participants = 1)
    {
        private readonly TaskCompletionSource<bool> _reached =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource<bool> _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _arrived;

        public int Arrived =>
            Volatile.Read(ref _arrived);

        public async Task PauseAsync(
            CancellationToken cancellationToken)
        {
            var arrived =
                Interlocked.Increment(ref _arrived);

            if (arrived == participants)
            {
                _reached.TrySetResult(true);
            }

            if (arrived > participants)
            {
                throw new InvalidOperationException(
                    "Unexpected synchronization participant.");
            }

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

    // Pause an unchanged save immediately before its
    // final project-state revalidation query.

    private sealed class NoOpRecheckInterceptor(
        PauseGate gate)
        : DbCommandInterceptor
    {
        private int _projectReads;

        public override async ValueTask<
            InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(
                    "FROM research_projects",
                    StringComparison.OrdinalIgnoreCase))
            {
                var count =
                    Interlocked.Increment(
                        ref _projectReads);

                if (count == 2)
                {
                    await gate.PauseAsync(
                        cancellationToken);
                }
            }

            return result;
        }
    }

    // Pause a changed workspace save before its
    // initial archive persistence call.

    private sealed class FirstWriteInterceptor(
        PauseGate gate)
        : SaveChangesInterceptor
    {
        private int _entered;

        public override async ValueTask<
            InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(
                    ref _entered,
                    1) == 0)
            {
                Assert.NotNull(eventData.Context);

                Assert.NotNull(
                    eventData.Context!
                        .Database.CurrentTransaction);

                await gate.PauseAsync(
                    cancellationToken);
            }

            return result;
        }
    }

    // Cancel a workspace save after its source
    // archive has been written inside the transaction,
    // but before that transaction has committed.

    private sealed class CancelAfterArchiveInterceptor(
        CancellationTokenSource cancellation)
        : SaveChangesInterceptor
    {
        private bool _savingArchive;

        public bool ArchiveWritten { get; private set; }

        public override ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            Assert.NotNull(eventData.Context);

            _savingArchive =
                eventData.Context!
                    .ChangeTracker
                    .Entries<SourceArchive>()
                    .Any(entry =>
                        entry.State == EntityState.Added);

            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (_savingArchive && !ArchiveWritten)
            {
                Assert.NotNull(eventData.Context);

                Assert.NotNull(
                    eventData.Context!
                        .Database.CurrentTransaction);

                Assert.True(result > 0);

                ArchiveWritten = true;

                cancellation.Cancel();
            }

            return ValueTask.FromResult(result);
        }
    }

    // ---------------------------------------------------
    // Database and service helpers
    // ---------------------------------------------------

    private static async Task<QuantDeskDbContext>
        CreateInterceptedContextAsync(
            IInterceptor interceptor)
    {
        await using var guarded =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(guarded);

        var connectionString =
            guarded.Database.GetConnectionString()
            ?? throw new InvalidOperationException(
                "Missing M03 test connection string.");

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

    private static WorkspaceSnapshot EmptyWorkspace()
    {
        return WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());
    }

    private static WorkspaceSnapshot ModifiedWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "research-main",
                    null,
                    "main.py",
                    ChangedSource)
            });
    }

    private static async Task<ResearchProjectSnapshot>
        SeedProjectAsync(Guid ownerUserId)
    {
        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var creation =
            new ResearchBlueprintProjectCreationService(
                database,

                new ResearchWorkspaceScaffoldGenerator(
                    new ResearchBlueprintCatalog()),

                new ZipSourceArchiveWriter(),

                TimeProvider.System);

        var result =
            await creation.CreateOwnedAsync(
                ownerUserId,
                new CreateResearchBlueprintProjectRequest(
                    "Final Concurrency Research",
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

    private static async Task<ResearchWorkspaceSnapshot>
        AssertCommittedGraphAsync(
            Guid ownerUserId,
            Guid projectId,
            int expectedRevisions)
    {
        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var revisions =
            await database.WorkspaceRevisions
                .AsNoTracking()
                .Where(revision =>
                    revision.ProjectId == projectId)
                .OrderBy(revision =>
                    revision.RevisionNumber)
                .ToArrayAsync();

        var archives =
            await database.SourceArchives
                .AsNoTracking()
                .Where(archive =>
                    archive.ProjectId == projectId)
                .ToArrayAsync();

        Assert.Equal(
            expectedRevisions,
            revisions.Length);

        Assert.Equal(
            expectedRevisions,
            archives.Length);

        Assert.Equal(
            Enumerable.Range(1, expectedRevisions)
                .Select(number => (long)number)
                .ToArray(),

            revisions.Select(revision =>
                    revision.RevisionNumber)
                .ToArray());

        var referencedArchiveIds =
            revisions.Select(revision =>
                    revision.SourceArchiveId)
                .ToHashSet();

        var archiveIds =
            archives.Select(archive =>
                    archive.Id)
                .ToHashSet();

        Assert.Equal(
            expectedRevisions,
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

        var workspaceService =
            CreateWorkspaceService(database);

        var loaded =
            await workspaceService.LoadOwnedAsync(
                ownerUserId,
                projectId);

        Assert.NotNull(loaded);

        Assert.NotNull(loaded!.Revision);

        Assert.Equal(
            (long)expectedRevisions,
            loaded.Project.CurrentRevisionNumber);

        Assert.Equal(
            revisions[^1].Id,
            loaded.Project.CurrentRevisionId);

        Assert.Equal(
            revisions[^1].Id,
            loaded.Revision!.Id);

        Assert.Equal(
            "1.0",
            loaded.Project.BlueprintVersion);

        return loaded;
    }

    // ---------------------------------------------------
    // Concurrent unchanged saves
    // ---------------------------------------------------

    [Fact]
    public async Task ConcurrentUnchangedSavesCreateNoNewRevisions()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var original =
            await SeedProjectAsync(
                fixture.OwnerId);

        var gate =
            new PauseGate(participants: 2);

        using var timeout =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(60));

        await using var firstDatabase =
            await CreateInterceptedContextAsync(
                new NoOpRecheckInterceptor(gate));

        await using var secondDatabase =
            await CreateInterceptedContextAsync(
                new NoOpRecheckInterceptor(gate));

        var firstService =
            CreateWorkspaceService(firstDatabase);

        var secondService =
            CreateWorkspaceService(secondDatabase);

        var firstTask =
            firstService.SaveOwnedAsync(
                fixture.OwnerId,
                original.Id,
                new SaveResearchWorkspaceRequest(
                    original.CurrentRevisionId,
                    EmptyWorkspace()),
                timeout.Token);

        var secondTask =
            secondService.SaveOwnedAsync(
                fixture.OwnerId,
                original.Id,
                new SaveResearchWorkspaceRequest(
                    original.CurrentRevisionId,
                    EmptyWorkspace()),
                timeout.Token);

        try
        {
            // Both unchanged saves must reach their
            // final state check before either proceeds.

            await gate.WaitUntilReachedAsync(
                timeout.Token);
        }
        finally
        {
            gate.Release();

            await Task.WhenAll(
                firstTask,
                secondTask);
        }

        var results =
            await Task.WhenAll(
                firstTask,
                secondTask);

        Assert.Equal(2, gate.Arrived);

        foreach (var result in results)
        {
            Assert.True(result.IsSuccess);

            Assert.NotNull(result.Receipt);

            Assert.False(
                result.Receipt!.CreatedNewRevision);

            Assert.Equal(
                original,
                result.Receipt.Project);

            Assert.Equal(
                original.CurrentRevisionId,
                result.Receipt.Revision.Id);
        }

        var committed =
            await AssertCommittedGraphAsync(
                fixture.OwnerId,
                original.Id,
                expectedRevisions: 1);

        Assert.Equal(
            original,
            committed.Project);

        Assert.Empty(
            committed.Workspace.Nodes);
    }

    // ---------------------------------------------------
    // Unchanged save versus changed workspace save
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnchangedAndModifiedSavesRespectCommitOrdering(
        bool modifiedSaveWinsFirst)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var original =
            await SeedProjectAsync(
                fixture.OwnerId);

        var gate =
            new PauseGate();

        using var timeout =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(60));

        IInterceptor interceptor =
            modifiedSaveWinsFirst
                ? new NoOpRecheckInterceptor(gate)
                : new FirstWriteInterceptor(gate);

        await using var pausedDatabase =
            await CreateInterceptedContextAsync(
                interceptor);

        await using var competingDatabase =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(
                competingDatabase);

        var pausedService =
            CreateWorkspaceService(
                pausedDatabase);

        var competingService =
            CreateWorkspaceService(
                competingDatabase);

        var unchangedRequest =
            new SaveResearchWorkspaceRequest(
                original.CurrentRevisionId,
                EmptyWorkspace());

        var modifiedRequest =
            new SaveResearchWorkspaceRequest(
                original.CurrentRevisionId,
                ModifiedWorkspace());

        var pausedRequest =
            modifiedSaveWinsFirst
                ? unchangedRequest
                : modifiedRequest;

        var competingRequest =
            modifiedSaveWinsFirst
                ? modifiedRequest
                : unchangedRequest;

        var pausedTask =
            pausedService.SaveOwnedAsync(
                fixture.OwnerId,
                original.Id,
                pausedRequest,
                timeout.Token);

        ResearchWorkspaceSaveResult competingResult;

        try
        {
            await gate.WaitUntilReachedAsync(
                timeout.Token);

            competingResult =
                await competingService.SaveOwnedAsync(
                    fixture.OwnerId,
                    original.Id,
                    competingRequest,
                    timeout.Token);
        }
        finally
        {
            gate.Release();

            await pausedTask;
        }

        var pausedResult =
            await pausedTask;

        Assert.Equal(1, gate.Arrived);

        var modifiedResult =
            modifiedSaveWinsFirst
                ? competingResult
                : pausedResult;

        var unchangedResult =
            modifiedSaveWinsFirst
                ? pausedResult
                : competingResult;

        // The modified workspace must be committed
        // in both orderings.

        Assert.True(
            modifiedResult.IsSuccess);

        Assert.NotNull(
            modifiedResult.Receipt);

        Assert.True(
            modifiedResult.Receipt!
                .CreatedNewRevision);

        Assert.Equal(
            2L,
            modifiedResult.Receipt
                .Revision.RevisionNumber);

        if (modifiedSaveWinsFirst)
        {
            // An unchanged save is no longer valid
            // once its expected revision has changed.

            Assert.False(
                unchangedResult.IsSuccess);

            Assert.True(
                unchangedResult.Status is
                    ResearchWorkspaceSaveStatus.RevisionConflict
                    or ResearchWorkspaceSaveStatus.VersionConflict);

            Assert.Null(
                unchangedResult.Receipt);
        }
        else
        {
            // The unchanged save completed while the
            // original workspace was still current.

            Assert.True(
                unchangedResult.IsSuccess);

            Assert.NotNull(
                unchangedResult.Receipt);

            Assert.False(
                unchangedResult.Receipt!
                    .CreatedNewRevision);

            Assert.Equal(
                original,
                unchangedResult.Receipt.Project);
        }

        var committed =
            await AssertCommittedGraphAsync(
                fixture.OwnerId,
                original.Id,
                expectedRevisions: 2);

        Assert.Equal(
            2L,
            committed.Project.Version);

        Assert.Equal(
            modifiedResult.Receipt.Revision.Id,
            committed.Revision!.Id);

        Assert.Equal(
            ChangedSource,
            Assert.Single(
                committed.Workspace.Nodes).Content);
    }

    // ---------------------------------------------------
    // Cancellation and transaction rollback
    // ---------------------------------------------------

    [Fact]
    public async Task CancellationAfterArchiveWriteRollsBackEntireSave()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var original =
            await SeedProjectAsync(
                fixture.OwnerId);

        using var cancellation =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(60));

        var interceptor =
            new CancelAfterArchiveInterceptor(
                cancellation);

        await using (var database =
            await CreateInterceptedContextAsync(
                interceptor))
        {
            var service =
                CreateWorkspaceService(database);

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    async () =>
                    {
                        await service.SaveOwnedAsync(
                            fixture.OwnerId,
                            original.Id,
                            new SaveResearchWorkspaceRequest(
                                original.CurrentRevisionId,
                                ModifiedWorkspace()),
                            cancellation.Token);
                    });

            // Confirm that cancellation occurred
            // after a successful archive write,
            // rather than before persistence began.

            Assert.True(
                interceptor.ArchiveWritten);

            Assert.True(
                cancellation.IsCancellationRequested);
        }

        // The uncommitted archive must have been
        // rolled back together with the transaction.

        var preserved =
            await AssertCommittedGraphAsync(
                fixture.OwnerId,
                original.Id,
                expectedRevisions: 1);

        Assert.Equal(
            original,
            preserved.Project);

        Assert.Empty(
            preserved.Workspace.Nodes);

        // Verify that a later valid save still works.

        await using (var retryDatabase =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(
                    retryDatabase);

            var retryService =
                CreateWorkspaceService(
                    retryDatabase);

            var retry =
                await retryService.SaveOwnedAsync(
                    fixture.OwnerId,
                    original.Id,
                    new SaveResearchWorkspaceRequest(
                        original.CurrentRevisionId,
                        ModifiedWorkspace()));

            Assert.True(retry.IsSuccess);

            Assert.NotNull(retry.Receipt);

            Assert.True(
                retry.Receipt!.CreatedNewRevision);

            Assert.Equal(
                2L,
                retry.Receipt.Revision.RevisionNumber);
        }

        var committed =
            await AssertCommittedGraphAsync(
                fixture.OwnerId,
                original.Id,
                expectedRevisions: 2);

        Assert.Equal(
            ChangedSource,
            Assert.Single(
                committed.Workspace.Nodes).Content);
    }

    // ---------------------------------------------------
    // Historical restoration through production REST
    // ---------------------------------------------------

    private static string WorkspacePath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}/workspace";
    }

    private static string HistoryPath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}/revisions";
    }

    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus = HttpStatusCode.OK)
        where T : class
    {
        Assert.Equal(
            expectedStatus,
            response.StatusCode);

        var result =
            await response.Content
                .ReadFromJsonAsync<T>();

        Assert.NotNull(result);

        return result!;
    }

    private static async Task<ResearchWorkspaceSaveResponse>
        SaveHttpAsync(
            HttpClient client,
            Guid projectId,
            Guid? expectedRevisionId,
            ResearchWorkspaceContentResponse workspace)
    {
        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var body =
            JsonSerializer.Serialize(
                new
                {
                    expectedRevisionId,
                    workspace
                },
                WebJson);

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Put,
                WorkspacePath(projectId),
                body,
                token);

        return await ReadAsync<
            ResearchWorkspaceSaveResponse>(
                response);
    }

    private static ResearchWorkspaceContentResponse
        CreateHttpWorkspace(string source)
    {
        return new ResearchWorkspaceContentResponse(
            new[]
            {
                new ResearchWorkspaceNodeResponse(
                    "research-main",
                    null,
                    "main.py",
                    "file",
                    source)
            });
    }

    private static async Task<
        HistoricalResearchWorkspaceResponse>
        LoadHistoricalHttpAsync(
            HttpClient client,
            Guid projectId,
            Guid revisionId)
    {
        using var response =
            await client.GetAsync(
                $"{HistoryPath(projectId)}/{revisionId:D}");

        return await ReadAsync<
            HistoricalResearchWorkspaceResponse>(
                response);
    }

    [Fact]
    public async Task HistoricalRestorationCreatesNewImmutableRevision()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var original =
            await SeedProjectAsync(
                fixture.OwnerId);

        const string originalSource =
            "# Initial research model\r\n"
            + "label = \"Σ — تقلب\"\r\n"
            + "model_version = 1\r\n";

        // Revision 2: initial user-authored source.

        var second =
            await SaveHttpAsync(
                client,
                original.Id,
                original.CurrentRevisionId,
                CreateHttpWorkspace(
                    originalSource));

        Assert.True(
            second.CreatedNewRevision);

        Assert.Equal(
            2L,
            second.Revision.RevisionNumber);

        // Revision 3: modified research model.

        var third =
            await SaveHttpAsync(
                client,
                original.Id,
                second.Revision.Id,
                CreateHttpWorkspace(
                    ChangedSource));

        Assert.True(
            third.CreatedNewRevision);

        Assert.Equal(
            3L,
            third.Revision.RevisionNumber);

        // Retrieve historical revision 2 through
        // the production history endpoint.

        var historical =
            await LoadHistoricalHttpAsync(
                client,
                original.Id,
                second.Revision.Id);

        Assert.Equal(
            second.Revision,
            historical.Revision);

        Assert.Equal(
            originalSource,
            Assert.Single(
                historical.Workspace.Nodes).Content);

        // Restore the historical workspace using
        // the CURRENT revision as the expected revision.
        //
        // This is an ordinary workspace save.

        var restored =
            await SaveHttpAsync(
                client,
                original.Id,
                third.Revision.Id,
                historical.Workspace);

        Assert.True(
            restored.CreatedNewRevision);

        Assert.Equal(
            4L,
            restored.Revision.RevisionNumber);

        Assert.Equal(
            4L,
            restored.Project.Version);

        Assert.NotEqual(
            second.Revision.Id,
            restored.Revision.Id);

        Assert.NotEqual(
            third.Revision.Id,
            restored.Revision.Id);

        Assert.Equal(
            original.Template.ToString()
                .ToLowerInvariant(),
            restored.Project.Template);

        Assert.Equal(
            "1.0",
            restored.Project.BlueprintVersion);

        // The current workspace must contain the
        // exact source from revision 2.

        using var currentResponse =
            await client.GetAsync(
                WorkspacePath(original.Id));

        var current =
            await ReadAsync<
                ResearchWorkspaceResponse>(
                    currentResponse);

        Assert.Equal(
            restored.Project,
            current.Project);

        Assert.Equal(
            restored.Revision,
            current.Revision);

        Assert.Equal(
            historical.Workspace.Nodes.ToArray(),
            current.Workspace.Nodes.ToArray());

        // Revision 3 remains independently accessible.

        var retainedThird =
            await LoadHistoricalHttpAsync(
                client,
                original.Id,
                third.Revision.Id);

        Assert.Equal(
            third.Revision,
            retainedThird.Revision);

        Assert.Equal(
            ChangedSource,
            Assert.Single(
                retainedThird.Workspace.Nodes).Content);

        // Revision 2 also remains unchanged.

        var retainedSecond =
            await LoadHistoricalHttpAsync(
                client,
                original.Id,
                second.Revision.Id);

        Assert.Equal(
            second.Revision,
            retainedSecond.Revision);

        Assert.Equal(
            historical.Workspace.Nodes.ToArray(),
            retainedSecond.Workspace.Nodes.ToArray());

        // Repeating an identical restoration with
        // the current revision must be a no-op.

        var repeated =
            await SaveHttpAsync(
                client,
                original.Id,
                restored.Revision.Id,
                historical.Workspace);

        Assert.False(
            repeated.CreatedNewRevision);

        Assert.Equal(
            restored.Project,
            repeated.Project);

        Assert.Equal(
            restored.Revision,
            repeated.Revision);

        // History remains contiguous.

        using var historyResponse =
            await client.GetAsync(
                HistoryPath(original.Id));

        var history =
            await ReadAsync<
                ResearchWorkspaceHistoryResponse>(
                    historyResponse);

        Assert.Equal(
            new long[] { 4, 3, 2, 1 },
            history.Items
                .Select(item =>
                    item.RevisionNumber)
                .ToArray());

        Assert.Equal(
            restored.Revision.Id,
            history.CurrentRevisionId);

        Assert.False(history.HasMore);

        // Independently verify PostgreSQL state.

        var committed =
            await AssertCommittedGraphAsync(
                fixture.OwnerId,
                original.Id,
                expectedRevisions: 4);

        Assert.Equal(
            4L,
            committed.Project.Version);

        Assert.Equal(
            originalSource,
            Assert.Single(
                committed.Workspace.Nodes).Content);
    }
}
