
using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Blueprints;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchDatasetAttachmentConcurrencyTests
{
    private const string DatasetId =
        "equities-aapl";

    private const string DatasetVersion =
        "v2026-12-01";

    private const string EntryPointId =
        "dataset-concurrency-main";

    private const string Source =
        "print('dataset concurrency research')\n";

    // ---------------------------------------------------
    // Controlled dataset authorization
    // ---------------------------------------------------

    private sealed class AllowedResolver(
        QuantDeskDbContext database,
        Guid allowedOwnerId,
        Guid allowedProjectId)
        : IResearchDatasetAccessResolver
    {
        public Task<ResearchDatasetAccessResolution?>
            ResolveAuthorizedAsync(
                Guid ownerUserId,
                Guid projectId,
                string datasetId,
                string datasetVersion,
                DatasetFormat format,
                CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Authorization must happen outside
            // the attachment mutation transaction.

            Assert.Null(
                database.Database.CurrentTransaction);

            var allowed =
                ownerUserId == allowedOwnerId &&
                projectId == allowedProjectId &&
                datasetId == DatasetId &&
                datasetVersion == DatasetVersion &&
                format is DatasetFormat.Csv or DatasetFormat.Parquet;

            return Task.FromResult<
                ResearchDatasetAccessResolution?>(
                    allowed
                        ? new ResearchDatasetAccessResolution(
                            ownerUserId,
                            projectId,
                            datasetId,
                            datasetVersion,
                            format)
                        : null);
        }
    }

    // ---------------------------------------------------
    // Test-only synchronization infrastructure
    // ---------------------------------------------------

    private sealed class PauseGate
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

    // Pause an attachment mutation before persistence,
    // after its project row lock has been acquired.

    private sealed class AttachmentWritePause(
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
            Assert.NotNull(eventData.Context);

            var database =
                eventData.Context!;

            var mutatingAttachment =
                database.ChangeTracker
                    .Entries<DatasetAttachment>()
                    .Any(entry =>
                        entry.State == EntityState.Added ||
                        entry.State == EntityState.Deleted);

            if (mutatingAttachment &&
                Interlocked.Exchange(ref _entered, 1) == 0)
            {
                Assert.NotNull(
                    database.Database.CurrentTransaction);

                await gate.PauseAsync(
                    cancellationToken);
            }

            return result;
        }
    }

    // Pause an attachment operation before it
    // acquires its project row lock.

    private sealed class AttachmentLockPause(
        PauseGate gate)
        : DbCommandInterceptor
    {
        private int _entered;

        public override async ValueTask<
            InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(
                    "FOR NO KEY UPDATE",
                    StringComparison.OrdinalIgnoreCase)
                &&
                Interlocked.Exchange(ref _entered, 1) == 0)
            {
                Assert.NotNull(
                    eventData.Context?
                        .Database.CurrentTransaction);

                await gate.PauseAsync(
                    cancellationToken);
            }

            return result;
        }
    }

    // ---------------------------------------------------
    // PostgreSQL helpers
    // ---------------------------------------------------

    private static async Task<QuantDeskDbContext>
        CreateContextAsync(
            IInterceptor? interceptor = null)
    {
        var database =
            M03PostgreSqlTestDatabase.CreateContext();

        try
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            if (interceptor is null)
            {
                return database;
            }

            var connectionString =
                database.Database.GetConnectionString()
                ?? throw new InvalidOperationException(
                    "Missing M03 test connection string.");

            await database.DisposeAsync();

            var options =
                new DbContextOptionsBuilder<QuantDeskDbContext>()
                    .UseNpgsql(connectionString)
                    .AddInterceptors(interceptor)
                    .Options;

            database =
                new QuantDeskDbContext(options);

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

    private static async Task<int> OpenAndGetBackendPidAsync(
        QuantDeskDbContext database,
        CancellationToken cancellationToken)
    {
        await database.Database.OpenConnectionAsync(
            cancellationToken);

        return await database.Database
            .SqlQueryRaw<int>(
                """
                SELECT pg_backend_pid() AS "Value"
                """)
            .SingleAsync(cancellationToken);
    }

    private static async Task WaitForDatabaseBlockingAsync(
        QuantDeskDbContext observer,
        int blockingPid,
        int waitingPid,
        Task competingOperation,
        CancellationToken cancellationToken)
    {
        var elapsed =
            Stopwatch.StartNew();

        while (elapsed.Elapsed < TimeSpan.FromSeconds(15))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (competingOperation.IsCompleted)
            {
                await competingOperation;

                throw new InvalidOperationException(
                    "The competing operation completed without waiting for the expected project lock.");
            }

            var isBlocked =
                await observer.Database
                    .SqlQuery<bool>(
                        $"""
                        SELECT
                            {blockingPid} =
                            ANY(pg_blocking_pids({waitingPid}))
                            AS "Value"
                        """)
                    .SingleAsync(cancellationToken);

            if (isBlocked)
            {
                return;
            }

            await Task.Delay(
                TimeSpan.FromMilliseconds(50),
                cancellationToken);
        }

        throw new TimeoutException(
            "PostgreSQL did not report the expected project lock wait.");
    }

    // ---------------------------------------------------
    // Application service helpers
    // ---------------------------------------------------

    private static IResearchDatasetAttachmentService
        CreateService(
            QuantDeskDbContext database,
            Guid ownerUserId,
            Guid projectId)
    {
        return new ResearchDatasetAttachmentService(
            new ResearchDatasetAttachmentReader(database),

            new ResearchDatasetAttachmentWriter(
                database,

                new AllowedResolver(
                    database,
                    ownerUserId,
                    projectId),

                TimeProvider.System));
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

    private static CreateResearchDatasetAttachmentRequest
        CreateRequest(
            string alias,
            DatasetFormat format = DatasetFormat.Csv)
    {
        return new CreateResearchDatasetAttachmentRequest(
            DatasetId,
            DatasetVersion,
            alias,
            format);
    }

    private static Task<ResearchDatasetAttachmentCommandResult>
        AttachAsync(
            QuantDeskDbContext database,
            Guid ownerUserId,
            Guid projectId,
            string alias,
            CancellationToken cancellationToken = default,
            DatasetFormat format = DatasetFormat.Csv)
    {
        return CreateService(
                database,
                ownerUserId,
                projectId)
            .CreateOwnedAsync(
                ownerUserId,
                projectId,
                CreateRequest(alias, format),
                cancellationToken);
    }

    private static Task<ResearchDatasetAttachmentCommandResult>
        RemoveAsync(
            QuantDeskDbContext database,
            Guid ownerUserId,
            Guid projectId,
            Guid attachmentId,
            CancellationToken cancellationToken)
    {
        return CreateService(
                database,
                ownerUserId,
                projectId)
            .DeleteOwnedAsync(
                ownerUserId,
                projectId,
                attachmentId,
                cancellationToken);
    }

    private static ResearchDatasetAttachmentSnapshot
        AssertSuccess(
            ResearchDatasetAttachmentCommandResult result)
    {
        Assert.True(
            result.IsSuccess,
            $"Attachment command failed: {result.Status}");

        Assert.NotNull(result.Attachment);

        return result.Attachment!;
    }

    private static void AssertFailure(
        ResearchDatasetAttachmentCommandResult result,
        ResearchDatasetAttachmentCommandStatus expectedStatus)
    {
        Assert.False(result.IsSuccess);

        Assert.Equal(
            expectedStatus,
            result.Status);

        Assert.Null(result.Attachment);
    }

    private static async Task<ResearchProjectSnapshot>
        SeedProjectAsync(
            Guid ownerUserId,
            string name = "Dataset Concurrency Research")
    {
        await using var database =
            await CreateContextAsync();

        var service =
            new ResearchBlueprintProjectCreationService(
                database,

                new ResearchWorkspaceScaffoldGenerator(
                    new ResearchBlueprintCatalog()),

                new ZipSourceArchiveWriter(),

                TimeProvider.System);

        var created =
            await service.CreateOwnedAsync(
                ownerUserId,
                new CreateResearchBlueprintProjectRequest(
                    name,
                    "blank",
                    "1.0"));

        Assert.True(created.IsSuccess);

        var project =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.OwnerUserId == ownerUserId &&
                    candidate.Name == name);

        var workspace =
            WorkspaceSnapshot.Create(
                new[]
                {
                    WorkspaceNode.CreateFile(
                        EntryPointId,
                        null,
                        "main.py",
                        Source)
                });

        var saved =
            await CreateWorkspaceService(database)
                .SaveOwnedAsync(
                    ownerUserId,
                    project.Id,
                    new SaveResearchWorkspaceRequest(
                        project.CurrentRevisionId,
                        workspace));

        Assert.True(saved.IsSuccess);

        Assert.NotNull(saved.Receipt);

        Assert.Equal(
            2L,
            saved.Receipt!.Project.CurrentRevisionNumber);

        return saved.Receipt.Project;
    }

    private static async Task<
        ResearchDatasetAttachmentSnapshot[]>
        SeedAttachmentsAsync(
            Guid ownerUserId,
            Guid projectId,
            int count)
    {
        await using var database =
            await CreateContextAsync();

        var items =
            new List<ResearchDatasetAttachmentSnapshot>();

        for (var index = 1; index <= count; index++)
        {
            var created =
                AssertSuccess(
                    await AttachAsync(
                        database,
                        ownerUserId,
                        projectId,
                        $"prices_{index:D2}"));

            items.Add(created);
        }

        return items.ToArray();
    }

    private static async Task<bool> DeleteProjectAsync(
        QuantDeskDbContext database,
        Guid ownerUserId,
        ResearchProjectSnapshot project,
        CancellationToken cancellationToken)
    {
        var service =
            new ResearchProjectService(
                database,
                TimeProvider.System);

        var result =
            await service.DeleteOwnedAsync(
                ownerUserId,
                project.Id,
                new DeleteResearchProjectRequest(
                    project.Version),
                cancellationToken);

        Assert.True(
            result.IsSuccess,
            $"Project deletion failed: {result.Status}");

        return result.IsSuccess;
    }

    // ---------------------------------------------------
    // Controlled concurrent execution
    // ---------------------------------------------------

    private static async Task<(TFirst First, TSecond Second)>
        RunPausedAsync<TFirst, TSecond>(
            Func<
                QuantDeskDbContext,
                CancellationToken,
                Task<TFirst>> firstOperation,

            Func<
                QuantDeskDbContext,
                CancellationToken,
                Task<TSecond>> secondOperation,

            bool pauseBeforeLock,
            bool expectBlocking)
    {
        var gate =
            new PauseGate();

        using var timeout =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(60));

        IInterceptor interceptor =
            pauseBeforeLock

                ? new AttachmentLockPause(gate)

                : new AttachmentWritePause(gate);

        await using var firstDatabase =
            await CreateContextAsync(interceptor);

        await using var secondDatabase =
            await CreateContextAsync();

        await using var observer =
            await CreateContextAsync();

        var firstPid =
            await OpenAndGetBackendPidAsync(
                firstDatabase,
                timeout.Token);

        var secondPid =
            await OpenAndGetBackendPidAsync(
                secondDatabase,
                timeout.Token);

        Assert.NotEqual(
            firstPid,
            secondPid);

        var firstTask =
            firstOperation(
                firstDatabase,
                timeout.Token);

        Task<TSecond>? secondTask = null;

        try
        {
            await gate.WaitUntilReachedAsync(
                timeout.Token);

            secondTask =
                secondOperation(
                    secondDatabase,
                    timeout.Token);

            if (expectBlocking)
            {
                // Confirm actual PostgreSQL blocking
                // while the first operation is paused.

                await WaitForDatabaseBlockingAsync(
                    observer,
                    blockingPid: firstPid,
                    waitingPid: secondPid,
                    competingOperation: secondTask,
                    cancellationToken: timeout.Token);

                Assert.False(
                    secondTask.IsCompleted);
            }
            else
            {
                // The second operation must complete
                // before the paused operation resumes.

                await secondTask.WaitAsync(
                    TimeSpan.FromSeconds(15),
                    timeout.Token);
            }

            Assert.False(
                firstTask.IsCompleted);
        }
        finally
        {
            // Always release the paused transaction
            // and observe both tasks before disposal.

            gate.Release();

            await Task.WhenAll(
                firstTask,
                (Task?)secondTask ?? Task.CompletedTask);
        }

        Assert.Null(
            firstDatabase.Database.CurrentTransaction);

        Assert.Null(
            secondDatabase.Database.CurrentTransaction);

        Assert.Empty(
            firstDatabase.ChangeTracker
                .Entries<DatasetAttachment>());

        Assert.Empty(
            secondDatabase.ChangeTracker
                .Entries<DatasetAttachment>());

        return (
            await firstTask,
            await secondTask!);
    }

    // ---------------------------------------------------
    // Independent committed-state verification
    // ---------------------------------------------------

    private static async Task<
        ResearchDatasetAttachmentSnapshot[]>
        VerifyCommittedStateAsync(
            Guid ownerUserId,
            ResearchProjectSnapshot original,
            int expectedAttachments,
            bool deleted = false,
            int expectedConfigurations = 0)
    {
        await using var database =
            await CreateContextAsync();

        var persisted =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(project =>
                    project.Id == original.Id);

        Assert.Equal(
            ownerUserId,
            persisted.OwnerUserId);

        var snapshot =
            ResearchProjectSnapshot.FromProject(
                persisted);

        if (deleted)
        {
            Assert.True(persisted.IsDeleted);

            Assert.NotNull(persisted.DeletedAtUtc);

            Assert.True(
                persisted.UpdatedAtUtc >=
                original.UpdatedAtUtc);

            Assert.Equal(
                original with
                {
                    Version = original.Version + 1,

                    UpdatedAtUtc =
                        persisted.UpdatedAtUtc,

                    DeletedAtUtc =
                        persisted.DeletedAtUtc
                },

                snapshot);
        }
        else
        {
            Assert.Equal(
                original,
                snapshot);
        }

        var attachments =
            await database.DatasetAttachments
                .AsNoTracking()
                .Where(attachment =>
                    attachment.ProjectId == original.Id)
                .OrderBy(attachment =>
                    attachment.Alias)
                .ThenBy(attachment =>
                    attachment.Id)
                .ToArrayAsync();

        var items =
            attachments
                .Select(
                    ResearchDatasetAttachmentSnapshot
                        .FromAttachment)
                .ToArray();

        Assert.Equal(
            expectedAttachments,
            items.Length);

        Assert.Equal(
            expectedAttachments,

            items.Select(item => item.Alias)
                .Distinct(StringComparer.Ordinal)
                .Count());

        Assert.Equal(
            expectedAttachments,

            items.Select(item => item.Id)
                .Distinct()
                .Count());

        Assert.All(
            items,
            item =>
            {
                Assert.Equal(
                    original.Id,
                    item.ProjectId);

                Assert.Equal(
                    DatasetId,
                    item.DatasetId);

                Assert.Equal(
                    DatasetVersion,
                    item.DatasetVersion);
            });

        Assert.Equal(
            expectedConfigurations,

            await database.RunConfigurations
                .CountAsync(configuration =>
                    configuration.ProjectId == original.Id));

        var revisions =
            await database.WorkspaceRevisions
                .AsNoTracking()
                .Where(revision =>
                    revision.ProjectId == original.Id)
                .OrderBy(revision =>
                    revision.RevisionNumber)
                .ToArrayAsync();

        var archives =
            await database.SourceArchives
                .AsNoTracking()
                .Where(archive =>
                    archive.ProjectId == original.Id)
                .ToArrayAsync();

        Assert.Equal(
            original.CurrentRevisionNumber,
            (long)revisions.Length);

        Assert.Equal(
            original.CurrentRevisionNumber,
            (long)archives.Length);

        Assert.Equal(
            original.CurrentRevisionId,
            revisions[^1].Id);

        Assert.True(
            archives.Select(archive => archive.Id)
                .ToHashSet()
                .SetEquals(
                    revisions.Select(revision =>
                        revision.SourceArchiveId)));

        Assert.All(
            archives,
            archive =>
                Assert.True(archive.VerifyIntegrity()));

        var currentArchive =
            Assert.Single(
                archives,
                archive =>
                    archive.Id ==
                    revisions[^1].SourceArchiveId);

        var workspace =
            new ZipSourceArchiveReader()
                .Read(currentArchive);

        Assert.Equal(
            Source,
            Assert.Single(workspace.Nodes).Content);

        var reader =
            new ResearchDatasetAttachmentReader(
                database);

        var list =
            await reader.ListOwnedAsync(
                ownerUserId,
                original.Id);

        if (deleted)
        {
            Assert.Null(list);
        }
        else
        {
            Assert.NotNull(list);

            Assert.Equal(
                items,
                list!.Items.ToArray());
        }

        return items;
    }

    // ---------------------------------------------------
    // Concurrent creation: capacity and alias uniqueness
    // ---------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentCreationsPreserveCollectionInvariants(
        bool testCapacity)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var ownerId =
            fixture.OwnerId;

        var project =
            await SeedProjectAsync(ownerId);

        if (testCapacity)
        {
            await SeedAttachmentsAsync(
                ownerId,
                project.Id,
                count: 31);
        }

        var firstAlias =
            testCapacity
                ? "candidate_a"
                : "shared_prices";

        var secondAlias =
            testCapacity
                ? "candidate_b"
                : "shared_prices";

        var results =
            await RunPausedAsync(
                (database, cancellationToken) =>
                    AttachAsync(
                        database,
                        ownerId,
                        project.Id,
                        firstAlias,
                        cancellationToken),

                (database, cancellationToken) =>
                    AttachAsync(
                        database,
                        ownerId,
                        project.Id,
                        secondAlias,
                        cancellationToken,
                        DatasetFormat.Parquet),

                pauseBeforeLock: false,
                expectBlocking: true);

        var winner =
            AssertSuccess(results.First);

        AssertFailure(
            results.Second,

            testCapacity

                ? ResearchDatasetAttachmentCommandStatus
                    .LimitExceeded

                : ResearchDatasetAttachmentCommandStatus
                    .AliasConflict);

        var items =
            await VerifyCommittedStateAsync(
                ownerId,
                project,
                testCapacity ? 32 : 1);

        Assert.Contains(winner, items);

        Assert.Equal(
            DatasetFormat.Csv,
            winner.Format);

        Assert.Single(
            items,
            item => item.Alias == firstAlias);

        if (testCapacity)
        {
            Assert.DoesNotContain(
                items,
                item => item.Alias == secondAlias);
        }
    }

    // ---------------------------------------------------
    // Concurrent deletion of the same attachment
    // ---------------------------------------------------

    [Fact]
    public async Task ConcurrentRemovalsDeleteAttachmentOnlyOnce()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var ownerId =
            fixture.OwnerId;

        var project =
            await SeedProjectAsync(ownerId);

        var seeded =
            await SeedAttachmentsAsync(
                ownerId,
                project.Id,
                count: 2);

        var target =
            seeded[0];

        var retained =
            seeded[1];

        var results =
            await RunPausedAsync(
                (database, cancellationToken) =>
                    RemoveAsync(
                        database,
                        ownerId,
                        project.Id,
                        target.Id,
                        cancellationToken),

                (database, cancellationToken) =>
                    RemoveAsync(
                        database,
                        ownerId,
                        project.Id,
                        target.Id,
                        cancellationToken),

                pauseBeforeLock: false,
                expectBlocking: true);

        Assert.Equal(
            target,
            AssertSuccess(results.First));

        AssertFailure(
            results.Second,
            ResearchDatasetAttachmentCommandStatus
                .AttachmentNotFound);

        var items =
            await VerifyCommittedStateAsync(
                ownerId,
                project,
                expectedAttachments: 1);

        Assert.Equal(
            retained,
            Assert.Single(items));
    }

    // ---------------------------------------------------
    // Creation versus deletion at maximum capacity
    // ---------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreationAndRemovalRespectCapacityOrdering(
        bool removalFirst)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var ownerId =
            fixture.OwnerId;

        var project =
            await SeedProjectAsync(ownerId);

        var seeded =
            await SeedAttachmentsAsync(
                ownerId,
                project.Id,
                count: 32);

        var original =
            seeded[0];

        // When removalFirst is true:
        // removal holds the project lock and creation waits.
        //
        // Otherwise:
        // removal pauses before acquiring its lock,
        // so creation evaluates the full collection first.

        var results =
            await RunPausedAsync(
                (database, cancellationToken) =>
                    RemoveAsync(
                        database,
                        ownerId,
                        project.Id,
                        original.Id,
                        cancellationToken),

                (database, cancellationToken) =>
                    AttachAsync(
                        database,
                        ownerId,
                        project.Id,
                        "replacement_prices",
                        cancellationToken),

                pauseBeforeLock: !removalFirst,
                expectBlocking: removalFirst);

        Assert.Equal(
            original,
            AssertSuccess(results.First));

        if (removalFirst)
        {
            var replacement =
                AssertSuccess(results.Second);

            Assert.NotEqual(
                original.Id,
                replacement.Id);

            var items =
                await VerifyCommittedStateAsync(
                    ownerId,
                    project,
                    expectedAttachments: 32);

            Assert.Contains(replacement, items);

            Assert.DoesNotContain(
                items,
                item => item.Id == original.Id);

            foreach (var retained in seeded.Skip(1))
            {
                Assert.Contains(retained, items);
            }
        }
        else
        {
            AssertFailure(
                results.Second,
                ResearchDatasetAttachmentCommandStatus
                    .LimitExceeded);

            var items =
                await VerifyCommittedStateAsync(
                    ownerId,
                    project,
                    expectedAttachments: 31);

            Assert.DoesNotContain(
                items,
                item =>
                    item.Alias == "replacement_prices");

            Assert.Equal(
                seeded.Skip(1).ToArray(),
                items);

            // A later retry now has available capacity.

            await using var retryDatabase =
                await CreateContextAsync();

            var retried =
                AssertSuccess(
                    await AttachAsync(
                        retryDatabase,
                        ownerId,
                        project.Id,
                        "replacement_prices"));

            Assert.NotEqual(
                original.Id,
                retried.Id);

            await VerifyCommittedStateAsync(
                ownerId,
                project,
                expectedAttachments: 32);
        }
    }

    // ---------------------------------------------------
    // Independent project synchronization
    // ---------------------------------------------------

    [Fact]
    public async Task AttachmentsInDifferentProjectsProgressIndependently()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var ownerId =
            fixture.OwnerId;

        var firstProject =
            await SeedProjectAsync(
                ownerId,
                "Independent Dataset Project A");

        var secondProject =
            await SeedProjectAsync(
                ownerId,
                "Independent Dataset Project B");

        var results =
            await RunPausedAsync(
                (database, cancellationToken) =>
                    AttachAsync(
                        database,
                        ownerId,
                        firstProject.Id,
                        "shared_prices",
                        cancellationToken),

                (database, cancellationToken) =>
                    AttachAsync(
                        database,
                        ownerId,
                        secondProject.Id,
                        "shared_prices",
                        cancellationToken),

                pauseBeforeLock: false,
                expectBlocking: false);

        var first =
            AssertSuccess(results.First);

        var second =
            AssertSuccess(results.Second);

        Assert.NotEqual(
            first.Id,
            second.Id);

        Assert.Equal(
            first.Alias,
            second.Alias);

        Assert.Equal(
            firstProject.Id,
            first.ProjectId);

        Assert.Equal(
            secondProject.Id,
            second.ProjectId);

        Assert.Equal(
            first,

            Assert.Single(
                await VerifyCommittedStateAsync(
                    ownerId,
                    firstProject,
                    expectedAttachments: 1)));

        Assert.Equal(
            second,

            Assert.Single(
                await VerifyCommittedStateAsync(
                    ownerId,
                    secondProject,
                    expectedAttachments: 1)));
    }

    // ---------------------------------------------------
    // Attachment mutations versus project deletion
    // ---------------------------------------------------

    [Theory]

    // Creation commits first.
    [InlineData(false, true)]

    // Project deletion commits before creation.
    [InlineData(false, false)]

    // Attachment removal commits first.
    [InlineData(true, true)]

    // Project deletion commits before removal.
    [InlineData(true, false)]

    public async Task AttachmentMutationsRespectProjectDeletionOrdering(
        bool removeAttachment,
        bool attachmentFirst)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var ownerId =
            fixture.OwnerId;

        var project =
            await SeedProjectAsync(ownerId);

        var original =
            removeAttachment

                ? Assert.Single(
                    await SeedAttachmentsAsync(
                        ownerId,
                        project.Id,
                        count: 1))

                : null;

        var results =
            await RunPausedAsync(
                (database, cancellationToken) =>
                    original is null

                        ? AttachAsync(
                            database,
                            ownerId,
                            project.Id,
                            "candidate_prices",
                            cancellationToken)

                        : RemoveAsync(
                            database,
                            ownerId,
                            project.Id,
                            original.Id,
                            cancellationToken),

                (database, cancellationToken) =>
                    DeleteProjectAsync(
                        database,
                        ownerId,
                        project,
                        cancellationToken),

                pauseBeforeLock: !attachmentFirst,
                expectBlocking: attachmentFirst);

        Assert.True(results.Second);

        ResearchDatasetAttachmentSnapshot? expected;

        if (attachmentFirst)
        {
            var successful =
                AssertSuccess(results.First);

            if (removeAttachment)
            {
                Assert.Equal(
                    original,
                    successful);

                expected = null;
            }
            else
            {
                expected = successful;

                Assert.Equal(
                    "candidate_prices",
                    successful.Alias);
            }
        }
        else
        {
            // Once project deletion commits,
            // further attachment mutations must fail.

            AssertFailure(
                results.First,
                ResearchDatasetAttachmentCommandStatus
                    .ProjectNotFound);

            expected = original;
        }

        var items =
            await VerifyCommittedStateAsync(
                ownerId,
                project,
                expectedAttachments: expected is null ? 0 : 1,
                deleted: true);

        if (expected is null)
        {
            Assert.Empty(items);
        }
        else
        {
            Assert.Equal(
                expected,
                Assert.Single(items));
        }

        // Verify that new detail reads deny access,
        // including when the reference remains stored.

        if (expected is not null)
        {
            await using var database =
                await CreateContextAsync();

            var reader =
                new ResearchDatasetAttachmentReader(
                    database);

            Assert.Null(
                await reader.GetOwnedAsync(
                    ownerId,
                    project.Id,
                    expected.Id));
        }
    }

    // ---------------------------------------------------
    // Shared locking with Run Configuration Management
    // ---------------------------------------------------

    [Fact]
    public async Task AttachmentAndConfigurationMutationsShareProjectLock()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var ownerId =
            fixture.OwnerId;

        var project =
            await SeedProjectAsync(ownerId);

        var results =
            await RunPausedAsync(
                (database, cancellationToken) =>
                    AttachAsync(
                        database,
                        ownerId,
                        project.Id,
                        "aapl_prices",
                        cancellationToken),

                (database, cancellationToken) =>
                {
                    var workspaceService =
                        CreateWorkspaceService(database);

                    var writer =
                        new ResearchRunConfigurationWriter(
                            database,
                            workspaceService,
                            TimeProvider.System);

                    return writer.CreateOwnedAsync(
                        ownerId,
                        project.Id,

                        new CreateResearchRunConfigurationRequest(
                            "Concurrent Equity Research",
                            EntryPointId,
                            ResearchExecutionMode.Research,
                            project.CurrentRevisionId!.Value,
                            "python-default",
                            "cpu-small",
                            "{\"seed\":42}"),

                        cancellationToken);
                },

                pauseBeforeLock: false,
                expectBlocking: true);

        var attachment =
            AssertSuccess(results.First);

        Assert.True(
            results.Second.IsSuccess);

        Assert.NotNull(
            results.Second.Configuration);

        var configuration =
            results.Second.Configuration!;

        Assert.Equal(
            0L,
            configuration.Version);

        Assert.Equal(
            project.Id,
            configuration.ProjectId);

        Assert.Equal(
            EntryPointId,
            configuration.EntryPointFileId);

        var items =
            await VerifyCommittedStateAsync(
                ownerId,
                project,
                expectedAttachments: 1,
                expectedConfigurations: 1);

        Assert.Equal(
            attachment,
            Assert.Single(items));

        // Independently verify the committed
        // run configuration and its entry point.

        await using var verification =
            await CreateContextAsync();

        var reader =
            new ResearchRunConfigurationReader(
                verification,
                CreateWorkspaceService(verification));

        var loaded =
            await reader.GetOwnedAsync(
                ownerId,
                project.Id,
                configuration.Id);

        Assert.NotNull(loaded);

        Assert.Equal(
            configuration,
            loaded!.Configuration);

        Assert.True(
            loaded.EntryPoint.IsAvailable);

        Assert.Equal(
            "main.py",
            loaded.EntryPoint.Path);

        Assert.Equal(
            project.CurrentRevisionId,
            loaded.WorkspaceRevisionId);
    }
}
