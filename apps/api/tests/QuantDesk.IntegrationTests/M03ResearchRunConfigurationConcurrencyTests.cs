
using System.Data.Common;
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

public sealed class M03ResearchRunConfigurationConcurrencyTests
{
    private const string EntryPointId = "research-main";

    // ---------------------------------------------------
    // Synchronization infrastructure
    // ---------------------------------------------------

    private sealed class ProjectLockGate : DbCommandInterceptor
    {
        private readonly TaskCompletionSource<bool> _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _arrived;

        public int Arrived => Volatile.Read(ref _arrived);

        public override async ValueTask<
            InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains(
                    "FOR NO KEY UPDATE",
                    StringComparison.OrdinalIgnoreCase))
            {
                return result;
            }

            Assert.NotNull(
                eventData.Context?
                    .Database.CurrentTransaction);

            var arrived =
                Interlocked.Increment(ref _arrived);

            if (arrived == 2)
            {
                _release.TrySetResult(true);
            }

            if (arrived > 2)
            {
                throw new InvalidOperationException(
                    "Unexpected synchronization participant.");
            }

            // Both transactions reach their project
            // locking query before either is released.

            await _release.Task.WaitAsync(
                TimeSpan.FromSeconds(20),
                cancellationToken);

            return result;
        }
    }

    // Pause an operation after acquiring the project
    // lock, immediately before configuration insertion.

    private sealed class ConfigurationWritePause
        : SaveChangesInterceptor
    {
        private int _entered;

        public TaskCompletionSource<bool> Reached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Released { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            Assert.NotNull(eventData.Context);

            var database = eventData.Context!;

            var insertingConfiguration =
                database.ChangeTracker
                    .Entries<RunConfiguration>()
                    .Any(entry =>
                        entry.State == EntityState.Added);

            if (insertingConfiguration &&
                Interlocked.Exchange(ref _entered, 1) == 0)
            {
                Assert.NotNull(
                    database.Database.CurrentTransaction);

                Reached.TrySetResult(true);

                await Released.Task.WaitAsync(
                    TimeSpan.FromSeconds(40),
                    cancellationToken);
            }

            return result;
        }
    }

    // ---------------------------------------------------
    // Database and fixture helpers
    // ---------------------------------------------------

    private static async Task<QuantDeskDbContext>
        CreateContextAsync(IInterceptor? interceptor = null)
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
            // the existing fixture removes projects.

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

    private static ResearchWorkspaceService
        CreateWorkspaceService(QuantDeskDbContext database)
    {
        return new ResearchWorkspaceService(
            database,
            new ZipSourceArchiveReader(),
            new ZipSourceArchiveWriter(),
            TimeProvider.System);
    }

    private static IResearchRunConfigurationService
        CreateService(QuantDeskDbContext database)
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

    private static WorkspaceSnapshot CreateWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    EntryPointId,
                    null,
                    "main.py",
                    "print('concurrent research')\n")
            });
    }

    private static async Task<ResearchProjectSnapshot>
        SeedProjectAsync(
            Guid ownerUserId,
            string name)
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

        var saved =
            await CreateWorkspaceService(database)
                .SaveOwnedAsync(
                    ownerUserId,
                    project.Id,
                    new SaveResearchWorkspaceRequest(
                        project.CurrentRevisionId,
                        CreateWorkspace()));

        Assert.True(saved.IsSuccess);

        Assert.NotNull(saved.Receipt);

        return saved.Receipt!.Project;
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

    private static UpdateResearchRunConfigurationRequest
        UpdateRequest(
            ResearchProjectSnapshot project,
            ResearchRunConfigurationSnapshot configuration,
            string name)
    {
        return new UpdateResearchRunConfigurationRequest(
            name,
            configuration.EntryPointFileId,
            configuration.Mode,
            project.CurrentRevisionId!.Value,
            configuration.Version,
            configuration.EnvironmentProfileId,
            configuration.ResourceProfileId,
            configuration.ParametersJson);
    }

    private static ResearchRunConfigurationSnapshot
        AssertSuccess(
            ResearchRunConfigurationCommandResult result)
    {
        Assert.True(result.IsSuccess);

        Assert.NotNull(result.Configuration);

        return result.Configuration!;
    }

    private static void AssertFailure(
        ResearchRunConfigurationCommandResult result,
        ResearchRunConfigurationCommandStatus status)
    {
        Assert.False(result.IsSuccess);

        Assert.Equal(status, result.Status);

        Assert.Null(result.Configuration);
    }

    private static async Task<ResearchRunConfigurationList>
        VerifyCommittedStateAsync(
            Guid ownerUserId,
            ResearchProjectSnapshot original,
            int expectedConfigurations)
    {
        await using var database =
            await CreateContextAsync();

        var project =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == original.Id);

        // Configuration mutations must not modify
        // project metadata or workspace revision state.

        Assert.Equal(
            original,
            ResearchProjectSnapshot.FromProject(project));

        Assert.Equal(
            expectedConfigurations,
            await database.RunConfigurations
                .CountAsync(configuration =>
                    configuration.ProjectId == original.Id));

        Assert.Equal(
            original.CurrentRevisionNumber,
            await database.WorkspaceRevisions
                .LongCountAsync(revision =>
                    revision.ProjectId == original.Id));

        Assert.Equal(
            original.CurrentRevisionNumber,
            await database.SourceArchives
                .LongCountAsync(archive =>
                    archive.ProjectId == original.Id));

        Assert.Equal(
            0,
            await database.DatasetAttachments
                .CountAsync(attachment =>
                    attachment.ProjectId == original.Id));

        var service =
            CreateService(database);

        var list =
            await service.ListOwnedAsync(
                ownerUserId,
                original.Id);

        Assert.NotNull(list);

        Assert.Equal(
            expectedConfigurations,
            list!.Items.Count);

        Assert.Equal(
            original.CurrentRevisionId,
            list.CurrentRevisionId);

        Assert.Equal(
            original.CurrentRevisionNumber,
            list.CurrentRevisionNumber);

        Assert.All(
            list.Items,
            item =>
            {
                Assert.Equal(
                    original.CurrentRevisionId,
                    item.WorkspaceRevisionId);

                Assert.True(
                    item.EntryPoint.IsAvailable);

                Assert.Equal(
                    "main.py",
                    item.EntryPoint.Path);
            });

        return list;
    }

    // ---------------------------------------------------
    // Concurrent creation: capacity and name uniqueness
    // ---------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ConcurrentCreationsRespectCollectionInvariants(
        bool testCapacity)
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Concurrent Configuration Creation");

            if (testCapacity)
            {
                // Prepare exactly 49 configurations
                // before starting competing transactions.

                await using var seed =
                    await CreateContextAsync();

                var domainProject =
                    await seed.ResearchProjects
                        .AsNoTracking()
                        .SingleAsync(candidate =>
                            candidate.Id == project.Id);

                var workspace =
                    CreateWorkspace();

                for (var index = 1;
                     index <= 49;
                     index++)
                {
                    seed.RunConfigurations.Add(
                        RunConfiguration.Create(
                            domainProject,
                            workspace,
                            $"Configuration {index:D2}",
                            EntryPointId,
                            DateTime.UtcNow));
                }

                await seed.SaveChangesAsync();
            }

            var gate =
                new ProjectLockGate();

            using var timeout =
                new CancellationTokenSource(
                    TimeSpan.FromSeconds(60));

            await using var firstDatabase =
                await CreateContextAsync(gate);

            await using var secondDatabase =
                await CreateContextAsync(gate);

            var firstService =
                CreateService(firstDatabase);

            var secondService =
                CreateService(secondDatabase);

            var firstName =
                testCapacity
                    ? "Candidate A"
                    : "Shared Research";

            var secondName =
                testCapacity
                    ? "Candidate B"
                    : " shared research ";

            var firstTask =
                firstService.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest(project, firstName),
                    timeout.Token);

            var secondTask =
                secondService.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest(project, secondName),
                    timeout.Token);

            var results =
                await Task.WhenAll(
                    firstTask,
                    secondTask);

            Assert.Equal(2, gate.Arrived);

            var winner =
                Assert.Single(
                    results,
                    result => result.IsSuccess);

            var loser =
                Assert.Single(
                    results,
                    result => !result.IsSuccess);

            var created =
                AssertSuccess(winner);

            AssertFailure(
                loser,
                testCapacity
                    ? ResearchRunConfigurationCommandStatus
                        .LimitExceeded
                    : ResearchRunConfigurationCommandStatus
                        .NameConflict);

            Assert.Equal(
                0L,
                created.Version);

            var list =
                await VerifyCommittedStateAsync(
                    fixture.OwnerId,
                    project,
                    testCapacity ? 50 : 1);

            var persisted =
                Assert.Single(
                    list.Items,
                    item =>
                        item.Configuration.Id == created.Id);

            Assert.Equal(
                created,
                persisted.Configuration);

            if (testCapacity)
            {
                var candidates =
                    list.Items
                        .Where(item =>
                            item.Configuration.Name
                                .StartsWith(
                                    "Candidate ",
                                    StringComparison.Ordinal))
                        .ToArray();

                Assert.Single(candidates);
            }

            Assert.Null(
                firstDatabase.Database.CurrentTransaction);

            Assert.Null(
                secondDatabase.Database.CurrentTransaction);

            Assert.Empty(
                firstDatabase.ChangeTracker
                    .Entries<RunConfiguration>());

            Assert.Empty(
                secondDatabase.ChangeTracker
                    .Entries<RunConfiguration>());
        });
    }

    // ---------------------------------------------------
    // Concurrent updates and update-versus-delete
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ConcurrentMutationsRejectStaleConfigurationVersions(
        bool competeWithDeletion)
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Concurrent Configuration Mutation");

            ResearchRunConfigurationSnapshot original;

            await using (var seed =
                await CreateContextAsync())
            {
                original =
                    AssertSuccess(
                        await CreateService(seed)
                            .CreateOwnedAsync(
                                fixture.OwnerId,
                                project.Id,
                                CreateRequest(
                                    project,
                                    "Original Research")));
            }

            var gate =
                new ProjectLockGate();

            using var timeout =
                new CancellationTokenSource(
                    TimeSpan.FromSeconds(60));

            await using var firstDatabase =
                await CreateContextAsync(gate);

            await using var secondDatabase =
                await CreateContextAsync(gate);

            var firstService =
                CreateService(firstDatabase);

            var secondService =
                CreateService(secondDatabase);

            var firstTask =
                firstService.UpdateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    original.Id,
                    UpdateRequest(
                        project,
                        original,
                        "Research Update A"),
                    timeout.Token);

            var secondTask =
                competeWithDeletion
                    ? secondService.DeleteOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        original.Id,
                        new DeleteResearchRunConfigurationRequest(
                            original.Version),
                        timeout.Token)

                    : secondService.UpdateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        original.Id,
                        UpdateRequest(
                            project,
                            original,
                            "Research Update B"),
                        timeout.Token);

            var results =
                await Task.WhenAll(
                    firstTask,
                    secondTask);

            Assert.Equal(2, gate.Arrived);

            var winner =
                Assert.Single(
                    results,
                    result => result.IsSuccess);

            var loser =
                Assert.Single(
                    results,
                    result => !result.IsSuccess);

            var successfulSnapshot =
                AssertSuccess(winner);

            var deletionWon =
                competeWithDeletion &&
                results[1].IsSuccess;

            if (deletionWon)
            {
                // The losing update cannot find
                // the configuration anymore.

                AssertFailure(
                    loser,
                    ResearchRunConfigurationCommandStatus
                        .ConfigurationNotFound);

                Assert.Equal(
                    original,
                    successfulSnapshot);

                var list =
                    await VerifyCommittedStateAsync(
                        fixture.OwnerId,
                        project,
                        expectedConfigurations: 0);

                Assert.Empty(list.Items);
            }
            else
            {
                // The first successful update
                // advances the configuration version.

                AssertFailure(
                    loser,
                    ResearchRunConfigurationCommandStatus
                        .VersionConflict);

                Assert.Equal(
                    original.Id,
                    successfulSnapshot.Id);

                Assert.Equal(
                    original.Version + 1,
                    successfulSnapshot.Version);

                Assert.Equal(
                    original.CreatedAtUtc,
                    successfulSnapshot.CreatedAtUtc);

                var expectedName =
                    results[0].IsSuccess
                        ? "Research Update A"
                        : "Research Update B";

                Assert.Equal(
                    expectedName,
                    successfulSnapshot.Name);

                var list =
                    await VerifyCommittedStateAsync(
                        fixture.OwnerId,
                        project,
                        expectedConfigurations: 1);

                Assert.Equal(
                    successfulSnapshot,
                    Assert.Single(list.Items)
                        .Configuration);
            }

            Assert.Null(
                firstDatabase.Database.CurrentTransaction);

            Assert.Null(
                secondDatabase.Database.CurrentTransaction);

            Assert.Empty(
                firstDatabase.ChangeTracker
                    .Entries<RunConfiguration>());

            Assert.Empty(
                secondDatabase.ChangeTracker
                    .Entries<RunConfiguration>());
        });
    }

    // ---------------------------------------------------
    // Project-scoped locking rather than global locking
    // ---------------------------------------------------

    [Fact]
    public Task IndependentProjectsDoNotBlockEachOther()
    {
        return WithFixtureAsync(async fixture =>
        {
            var firstProject =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "First Independent Research");

            var secondProject =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Second Independent Research");

            var pause =
                new ConfigurationWritePause();

            using var timeout =
                new CancellationTokenSource(
                    TimeSpan.FromSeconds(60));

            await using var firstDatabase =
                await CreateContextAsync(pause);

            await using var secondDatabase =
                await CreateContextAsync();

            var firstService =
                CreateService(firstDatabase);

            var secondService =
                CreateService(secondDatabase);

            var pendingFirst =
                firstService.CreateOwnedAsync(
                    fixture.OwnerId,
                    firstProject.Id,
                    CreateRequest(
                        firstProject,
                        "Independent Configuration"),
                    timeout.Token);

            ResearchRunConfigurationCommandResult secondResult;

            try
            {
                // The first operation already holds
                // its project row lock.

                await pause.Reached.Task.WaitAsync(
                    TimeSpan.FromSeconds(20),
                    timeout.Token);

                // A mutation in another project must
                // complete before the first lock is released.

                using var secondTimeout =
                    CancellationTokenSource
                        .CreateLinkedTokenSource(timeout.Token);

                secondTimeout.CancelAfter(
                    TimeSpan.FromSeconds(15));

                secondResult =
                    await secondService.CreateOwnedAsync(
                        fixture.OwnerId,
                        secondProject.Id,
                        CreateRequest(
                            secondProject,
                            "Independent Configuration"),
                        secondTimeout.Token);

                Assert.True(
                    secondResult.IsSuccess);

                Assert.False(
                    pendingFirst.IsCompleted);
            }
            finally
            {
                pause.Released.TrySetResult(true);

                await pendingFirst;
            }

            var firstResult =
                await pendingFirst;

            var first =
                AssertSuccess(firstResult);

            var second =
                AssertSuccess(secondResult);

            Assert.NotEqual(
                first.Id,
                second.Id);

            Assert.Equal(
                firstProject.Id,
                first.ProjectId);

            Assert.Equal(
                secondProject.Id,
                second.ProjectId);

            Assert.Equal(
                first.Name,
                second.Name);

            var firstList =
                await VerifyCommittedStateAsync(
                    fixture.OwnerId,
                    firstProject,
                    expectedConfigurations: 1);

            var secondList =
                await VerifyCommittedStateAsync(
                    fixture.OwnerId,
                    secondProject,
                    expectedConfigurations: 1);

            Assert.Equal(
                first,
                Assert.Single(firstList.Items)
                    .Configuration);

            Assert.Equal(
                second,
                Assert.Single(secondList.Items)
                    .Configuration);
        });
    }
}
