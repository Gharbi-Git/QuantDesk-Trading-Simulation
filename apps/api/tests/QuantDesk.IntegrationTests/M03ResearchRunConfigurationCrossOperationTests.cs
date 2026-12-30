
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

public sealed class M03ResearchRunConfigurationCrossOperationTests
{
    private const string EntryPointId = "research-main";

    private const string OriginalSource =
        "print('quantitative research')\n";

    private const string OriginalConfigurationName =
        "Original Research";

    private const string UpdatedConfigurationName =
        "Updated Research";

    // ---------------------------------------------------
    // Test-only synchronization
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

    // Pause a configuration mutation before its
    // first write, after the parent project lock
    // has already been acquired.

    private sealed class ConfigurationWritePause(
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

            var database = eventData.Context!;

            var mutatingConfiguration =
                database.ChangeTracker
                    .Entries<RunConfiguration>()
                    .Any(entry =>
                        entry.State == EntityState.Added ||
                        entry.State == EntityState.Modified);

            if (mutatingConfiguration &&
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

    // Pause a configuration mutation immediately
    // before it attempts to acquire the parent lock.

    private sealed class ConfigurationLockPause(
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
    // Database and fixture infrastructure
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

    private static async Task WithFixtureAsync(
        Func<M03ResearchHttpFixture, Task> test)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        try
        {
            await test(fixture);
        }
        finally
        {
            // Remove configuration records before
            // the shared fixture removes projects.

            await using var database =
                await CreateContextAsync();

            var ownerId = fixture.OwnerId;
            var otherOwnerId = fixture.OtherOwnerId;

            await database.RunConfigurations
                .Where(configuration =>
                    database.ResearchProjects.Any(project =>
                        project.Id == configuration.ProjectId &&
                        (
                            project.OwnerUserId == ownerId ||
                            project.OwnerUserId == otherOwnerId
                        )))
                .ExecuteDeleteAsync();
        }
    }

    // Keep the database connection open so that
    // the test can identify the exact PostgreSQL
    // backend process used by each transaction.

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

    // Confirm an actual database lock wait rather
    // than assuming that a running task is blocked.
    //
    // The observation query runs using a third
    // independent PostgreSQL database connection.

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
                // Propagate a real operation failure
                // rather than replacing it with a timeout.

                await competingOperation;

                throw new InvalidOperationException(
                    "The competing operation completed without waiting for the project lock.");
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

    private static IResearchRunConfigurationService
        CreateConfigurationService(
            QuantDeskDbContext database)
    {
        var workspaceService =
            CreateWorkspaceService(database);

        return new ResearchRunConfigurationService(
            new ResearchRunConfigurationReader(
                database,
                workspaceService),

            new ResearchRunConfigurationWriter(
                database,
                workspaceService,
                TimeProvider.System));
    }

    private static WorkspaceSnapshot OriginalWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    EntryPointId,
                    null,
                    "main.py",
                    OriginalSource)
            });
    }

    private static WorkspaceSnapshot EmptyWorkspace()
    {
        return WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());
    }

    private static async Task<ResearchProjectSnapshot>
        SeedProjectAsync(Guid ownerUserId)
    {
        await using var database =
            await CreateContextAsync();

        var creation =
            new ResearchBlueprintProjectCreationService(
                database,

                new ResearchWorkspaceScaffoldGenerator(
                    new ResearchBlueprintCatalog()),

                new ZipSourceArchiveWriter(),

                TimeProvider.System);

        var created =
            await creation.CreateOwnedAsync(
                ownerUserId,
                new CreateResearchBlueprintProjectRequest(
                    "Cross Operation Research",
                    "blank",
                    "1.0"));

        Assert.True(created.IsSuccess);

        var project =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.OwnerUserId == ownerUserId);

        var saved =
            await CreateWorkspaceService(database)
                .SaveOwnedAsync(
                    ownerUserId,
                    project.Id,
                    new SaveResearchWorkspaceRequest(
                        project.CurrentRevisionId,
                        OriginalWorkspace()));

        Assert.True(saved.IsSuccess);

        Assert.NotNull(saved.Receipt);

        Assert.Equal(
            2L,
            saved.Receipt!.Project.CurrentRevisionNumber);

        return saved.Receipt.Project;
    }

    private static CreateResearchRunConfigurationRequest
        CreateRequest(
            ResearchProjectSnapshot project,
            string name)
    {
        return new CreateResearchRunConfigurationRequest(
            name,
            EntryPointId,
            ResearchExecutionMode.Research,
            project.CurrentRevisionId!.Value,
            "python-default",
            "cpu-small",
            "{\"seed\":42}");
    }

    private static async Task<ResearchRunConfigurationSnapshot>
        SeedConfigurationAsync(
            Guid ownerUserId,
            ResearchProjectSnapshot project)
    {
        await using var database =
            await CreateContextAsync();

        var result =
            await CreateConfigurationService(database)
                .CreateOwnedAsync(
                    ownerUserId,
                    project.Id,
                    CreateRequest(
                        project,
                        OriginalConfigurationName));

        Assert.True(result.IsSuccess);

        Assert.NotNull(result.Configuration);

        return result.Configuration!;
    }

    private static Task<ResearchRunConfigurationCommandResult>
        MutateConfigurationAsync(
            IResearchRunConfigurationService service,
            Guid ownerUserId,
            ResearchProjectSnapshot project,
            ResearchRunConfigurationSnapshot? original,
            CancellationToken cancellationToken)
    {
        if (original is null)
        {
            return service.CreateOwnedAsync(
                ownerUserId,
                project.Id,
                CreateRequest(
                    project,
                    UpdatedConfigurationName),
                cancellationToken);
        }

        var request =
            new UpdateResearchRunConfigurationRequest(
                UpdatedConfigurationName,
                original.EntryPointFileId,
                ResearchExecutionMode.Simulation,
                project.CurrentRevisionId!.Value,
                original.Version,
                original.EnvironmentProfileId,
                original.ResourceProfileId,
                "{\"seed\":100}");

        return service.UpdateOwnedAsync(
            ownerUserId,
            project.Id,
            original.Id,
            request,
            cancellationToken);
    }

    private static async Task MutateProjectAsync(
        QuantDeskDbContext database,
        Guid ownerUserId,
        ResearchProjectSnapshot original,
        bool deleteProject,
        CancellationToken cancellationToken)
    {
        if (deleteProject)
        {
            var service =
                new ResearchProjectService(
                    database,
                    TimeProvider.System);

            var deleted =
                await service.DeleteOwnedAsync(
                    ownerUserId,
                    original.Id,
                    new DeleteResearchProjectRequest(
                        original.Version),
                    cancellationToken);

            Assert.True(
                deleted.IsSuccess,
                $"Project deletion failed: {deleted.Status}");

            return;
        }

        // The new workspace deliberately removes
        // the configuration's Python entry point.

        var saved =
            await CreateWorkspaceService(database)
                .SaveOwnedAsync(
                    ownerUserId,
                    original.Id,
                    new SaveResearchWorkspaceRequest(
                        original.CurrentRevisionId,
                        EmptyWorkspace()),
                    cancellationToken);

        Assert.True(
            saved.IsSuccess,
            $"Workspace save failed: {saved.Status}");

        Assert.NotNull(saved.Receipt);

        Assert.True(
            saved.Receipt!.CreatedNewRevision);

        Assert.Equal(
            original.CurrentRevisionNumber + 1,
            saved.Receipt.Revision.RevisionNumber);
    }

    // ---------------------------------------------------
    // Independent verification of committed state
    // ---------------------------------------------------

    private static async Task VerifyCommittedStateAsync(
        Guid ownerUserId,
        ResearchProjectSnapshot originalProject,
        ResearchRunConfigurationSnapshot? originalConfiguration,
        ResearchRunConfigurationCommandResult configurationResult,
        bool configurationFirst,
        bool deleteProject)
    {
        await using var database =
            await CreateContextAsync();

        var project =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == originalProject.Id);

        Assert.Equal(
            ownerUserId,
            project.OwnerUserId);

        Assert.Equal(
            originalProject.Name,
            project.Name);

        Assert.Equal(
            originalProject.Template,
            project.Template);

        Assert.Equal(
            originalProject.BlueprintVersion,
            project.BlueprintVersion);

        Assert.Equal(
            originalProject.CreatedAtUtc,
            project.CreatedAtUtc);

        // Only the workspace save or project deletion
        // may increment the project concurrency version.

        Assert.Equal(
            originalProject.Version + 1,
            project.Version);

        Assert.True(
            project.UpdatedAtUtc >=
            originalProject.UpdatedAtUtc);

        Assert.Equal(
            deleteProject,
            project.IsDeleted);

        Assert.Equal(
            deleteProject,
            project.DeletedAtUtc.HasValue);

        var expectedRevisionCount =
            deleteProject ? 2 : 3;

        Assert.Equal(
            (long)expectedRevisionCount,
            project.CurrentRevisionNumber);

        var revisions =
            await database.WorkspaceRevisions
                .AsNoTracking()
                .Where(revision =>
                    revision.ProjectId == project.Id)
                .OrderBy(revision =>
                    revision.RevisionNumber)
                .ToArrayAsync();

        var archives =
            await database.SourceArchives
                .AsNoTracking()
                .Where(archive =>
                    archive.ProjectId == project.Id)
                .ToArrayAsync();

        Assert.Equal(
            expectedRevisionCount,
            revisions.Length);

        Assert.Equal(
            expectedRevisionCount,
            archives.Length);

        Assert.Equal(
            Enumerable.Range(1, expectedRevisionCount)
                .Select(number => (long)number)
                .ToArray(),

            revisions.Select(revision =>
                    revision.RevisionNumber)
                .ToArray());

        Assert.Equal(
            revisions[^1].Id,
            project.CurrentRevisionId);

        Assert.Equal(
            originalProject.CurrentRevisionId,
            revisions[1].Id);

        var archiveIds =
            archives.Select(archive =>
                    archive.Id)
                .ToHashSet();

        var referencedIds =
            revisions.Select(revision =>
                    revision.SourceArchiveId)
                .ToHashSet();

        Assert.Equal(
            expectedRevisionCount,
            referencedIds.Count);

        Assert.True(
            archiveIds.SetEquals(referencedIds));

        var archiveReader =
            new ZipSourceArchiveReader();

        foreach (var archive in archives)
        {
            Assert.True(
                archive.VerifyIntegrity());

            Assert.NotNull(
                archiveReader.Read(archive));
        }

        // Verify that the original Python source
        // remains present in immutable revision 2.

        var originalArchive =
            Assert.Single(
                archives,
                archive =>
                    archive.Id ==
                    revisions[1].SourceArchiveId);

        var historicalWorkspace =
            archiveReader.Read(originalArchive);

        Assert.Equal(
            OriginalSource,
            Assert.Single(
                historicalWorkspace.Nodes).Content);

        // Inspect the final configuration state.

        ResearchRunConfigurationSnapshot?
            expectedConfiguration;

        if (configurationFirst)
        {
            Assert.True(
                configurationResult.IsSuccess);

            Assert.NotNull(
                configurationResult.Configuration);

            expectedConfiguration =
                configurationResult.Configuration!;

            Assert.Equal(
                UpdatedConfigurationName,
                expectedConfiguration.Name);

            Assert.Equal(
                EntryPointId,
                expectedConfiguration.EntryPointFileId);

            if (originalConfiguration is null)
            {
                Assert.Equal(
                    0L,
                    expectedConfiguration.Version);

                Assert.Equal(
                    ResearchExecutionMode.Research,
                    expectedConfiguration.Mode);

                Assert.Equal(
                    "{\"seed\":42}",
                    expectedConfiguration.ParametersJson);
            }
            else
            {
                Assert.Equal(
                    originalConfiguration.Id,
                    expectedConfiguration.Id);

                Assert.Equal(
                    originalConfiguration.Version + 1,
                    expectedConfiguration.Version);

                Assert.Equal(
                    originalConfiguration.CreatedAtUtc,
                    expectedConfiguration.CreatedAtUtc);

                Assert.Equal(
                    ResearchExecutionMode.Simulation,
                    expectedConfiguration.Mode);

                Assert.Equal(
                    "{\"seed\":100}",
                    expectedConfiguration.ParametersJson);
            }
        }
        else
        {
            Assert.False(
                configurationResult.IsSuccess);

            Assert.Null(
                configurationResult.Configuration);

            Assert.Equal(
                deleteProject

                    ? ResearchRunConfigurationCommandStatus
                        .ProjectNotFound

                    : ResearchRunConfigurationCommandStatus
                        .WorkspaceRevisionConflict,

                configurationResult.Status);

            // A rejected creation leaves no record.
            // A rejected update preserves its old record.

            expectedConfiguration =
                originalConfiguration;
        }

        var persistedConfigurations =
            await database.RunConfigurations
                .AsNoTracking()
                .Where(configuration =>
                    configuration.ProjectId == project.Id)
                .ToArrayAsync();

        if (expectedConfiguration is null)
        {
            Assert.Empty(
                persistedConfigurations);
        }
        else
        {
            var persisted =
                Assert.Single(
                    persistedConfigurations);

            Assert.Equal(
                expectedConfiguration,

                ResearchRunConfigurationSnapshot
                    .FromConfiguration(persisted));
        }

        Assert.Equal(
            0,
            await database.DatasetAttachments
                .CountAsync(attachment =>
                    attachment.ProjectId == project.Id));

        var configurationService =
            CreateConfigurationService(database);

        var workspaceService =
            CreateWorkspaceService(database);

        var currentWorkspace =
            await workspaceService.LoadOwnedAsync(
                ownerUserId,
                project.Id);

        var configurationList =
            await configurationService.ListOwnedAsync(
                ownerUserId,
                project.Id);

        if (deleteProject)
        {
            // Soft deletion preserves persisted
            // configurations and workspace history
            // but removes access to the project.

            Assert.Equal(
                originalProject.CurrentRevisionId,
                project.CurrentRevisionId);

            Assert.Null(currentWorkspace);

            Assert.Null(configurationList);

            if (expectedConfiguration is not null)
            {
                Assert.Null(
                    await configurationService.GetOwnedAsync(
                        ownerUserId,
                        project.Id,
                        expectedConfiguration.Id));
            }

            return;
        }

        // A successful workspace save removes the
        // entry point without modifying the
        // persisted configuration record.

        Assert.NotNull(currentWorkspace);

        Assert.Empty(
            currentWorkspace!.Workspace.Nodes);

        Assert.NotNull(configurationList);

        Assert.Equal(
            project.CurrentRevisionId,
            configurationList!.CurrentRevisionId);

        Assert.Equal(
            project.CurrentRevisionNumber,
            configurationList.CurrentRevisionNumber);

        if (expectedConfiguration is null)
        {
            Assert.Empty(configurationList.Items);

            return;
        }

        var view =
            Assert.Single(
                configurationList.Items);

        Assert.Equal(
            expectedConfiguration,
            view.Configuration);

        Assert.Equal(
            project.CurrentRevisionId,
            view.WorkspaceRevisionId);

        Assert.Equal(
            ResearchRunConfigurationEntryPointStatus.Missing,
            view.EntryPoint.Status);

        Assert.False(
            view.EntryPoint.IsAvailable);

        Assert.Null(
            view.EntryPoint.Path);
    }

    // ---------------------------------------------------
    // Cross-operation concurrency scenarios
    // ---------------------------------------------------

    [Theory]

    // Creation versus workspace save.
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]

    // Update versus workspace save.
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]

    // Creation versus project deletion.
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]

    // Update versus project deletion.
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]

    public Task ConfigurationMutationsRespectProjectOperationOrdering(
        bool updateConfiguration,
        bool deleteProject,
        bool configurationFirst)
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId);

            var originalConfiguration =
                updateConfiguration

                    ? await SeedConfigurationAsync(
                        fixture.OwnerId,
                        project)

                    : null;

            var gate =
                new PauseGate();

            using var timeout =
                new CancellationTokenSource(
                    TimeSpan.FromSeconds(60));

            IInterceptor interceptor =
                configurationFirst

                    ? new ConfigurationWritePause(gate)

                    : new ConfigurationLockPause(gate);

            await using var configurationDatabase =
                await CreateContextAsync(interceptor);

            await using var projectDatabase =
                await CreateContextAsync();

            await using var observer =
                await CreateContextAsync();

            var configurationPid =
                await OpenAndGetBackendPidAsync(
                    configurationDatabase,
                    timeout.Token);

            var projectPid =
                await OpenAndGetBackendPidAsync(
                    projectDatabase,
                    timeout.Token);

            Assert.NotEqual(
                configurationPid,
                projectPid);

            var configurationService =
                CreateConfigurationService(
                    configurationDatabase);

            var pendingConfiguration =
                MutateConfigurationAsync(
                    configurationService,
                    fixture.OwnerId,
                    project,
                    originalConfiguration,
                    timeout.Token);

            Task? pendingProject = null;

            try
            {
                await gate.WaitUntilReachedAsync(
                    timeout.Token);

                // In both orderings the configuration
                // request is already in progress.

                pendingProject =
                    MutateProjectAsync(
                        projectDatabase,
                        fixture.OwnerId,
                        project,
                        deleteProject,
                        timeout.Token);

                if (configurationFirst)
                {
                    // The configuration transaction
                    // already owns the project lock.
                    //
                    // Confirm the competing PostgreSQL
                    // backend is actually blocked.

                    await WaitForDatabaseBlockingAsync(
                        observer,
                        blockingPid: configurationPid,
                        waitingPid: projectPid,
                        competingOperation: pendingProject,
                        cancellationToken: timeout.Token);

                    Assert.False(
                        pendingProject.IsCompleted);

                    Assert.False(
                        pendingConfiguration.IsCompleted);
                }
                else
                {
                    // The configuration transaction
                    // has not acquired the lock yet.
                    //
                    // Allow the competing project
                    // operation to commit first.

                    await pendingProject;

                    Assert.False(
                        pendingConfiguration.IsCompleted);
                }
            }
            finally
            {
                // Always release the paused operation
                // and observe both tasks before
                // disposing their database contexts.

                gate.Release();

                await Task.WhenAll(
                    pendingConfiguration,
                    pendingProject ?? Task.CompletedTask);
            }

            var configurationResult =
                await pendingConfiguration;

            Assert.Null(
                configurationDatabase.Database
                    .CurrentTransaction);

            Assert.Null(
                projectDatabase.Database
                    .CurrentTransaction);

            Assert.Empty(
                configurationDatabase.ChangeTracker
                    .Entries<RunConfiguration>());

            await VerifyCommittedStateAsync(
                fixture.OwnerId,
                project,
                originalConfiguration,
                configurationResult,
                configurationFirst,
                deleteProject);
        });
    }
}
