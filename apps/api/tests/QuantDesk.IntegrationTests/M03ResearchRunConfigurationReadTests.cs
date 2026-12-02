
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

public sealed class M03ResearchRunConfigurationReadTests
{
    // ---------------------------------------------------
    // Test infrastructure
    // ---------------------------------------------------

    private sealed class CountingArchiveReader
        : ISourceArchiveReader
    {
        private readonly ZipSourceArchiveReader _inner =
            new();

        public int ReadCount { get; private set; }

        public WorkspaceSnapshot Read(SourceArchive archive)
        {
            ReadCount++;

            return _inner.Read(archive);
        }
    }

    private sealed class ConfigurationReadGate
        : DbCommandInterceptor
    {
        private int _entered;

        public TaskCompletionSource<bool> Reached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Released { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<
            InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(
                    "FROM run_configurations",
                    StringComparison.OrdinalIgnoreCase)
                &&
                Interlocked.Exchange(ref _entered, 1) == 0)
            {
                Assert.NotNull(
                    eventData.Context?
                        .Database.CurrentTransaction);

                Reached.TrySetResult(true);

                await Released.Task.WaitAsync(
                    TimeSpan.FromSeconds(40),
                    cancellationToken);
            }

            return result;
        }
    }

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
                    "Missing test connection string.");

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
            // The existing fixture cleans projects,
            // revisions, archives and test owners.
            //
            // Remove configuration rows first because
            // their project foreign keys are restrictive.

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
        CreateWorkspaceService(
            QuantDeskDbContext database,
            ISourceArchiveReader? archiveReader = null)
    {
        return new ResearchWorkspaceService(
            database,
            archiveReader ?? new ZipSourceArchiveReader(),
            new ZipSourceArchiveWriter(),
            TimeProvider.System);
    }

    private static ResearchRunConfigurationReader
        CreateReader(
            QuantDeskDbContext database,
            ISourceArchiveReader? archiveReader = null)
    {
        return new ResearchRunConfigurationReader(
            database,

            CreateWorkspaceService(
                database,
                archiveReader));
    }

    private static WorkspaceSnapshot CreateWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFolder(
                    "source-folder",
                    null,
                    "src"),

                WorkspaceNode.CreateFile(
                    "research-main",
                    "source-folder",
                    "main.py",
                    "print('research')\n"),

                WorkspaceNode.CreateFile(
                    "portfolio-main",
                    "source-folder",
                    "portfolio.py",
                    "print('portfolio')\n"),

                WorkspaceNode.CreateFile(
                    "notes-file",
                    null,
                    "notes.txt",
                    "Research notes")
            });
    }

    private static async Task<ResearchProjectSnapshot>
        CreateProjectAsync(
            Guid ownerUserId,
            string name,
            WorkspaceSnapshot? workspace = null,
            bool legacy = false)
    {
        await using var database =
            await CreateContextAsync();

        if (legacy)
        {
            var project =
                ResearchProject.Create(
                    ownerUserId,
                    name,
                    ResearchProjectTemplate.Blank,
                    DateTime.UtcNow);

            database.ResearchProjects.Add(project);

            await database.SaveChangesAsync();
        }
        else
        {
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
                        name,
                        "blank",
                        "1.0"));

            Assert.True(result.IsSuccess);
        }

        var persisted =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(project =>
                    project.OwnerUserId == ownerUserId &&
                    project.Name == name);

        var snapshot =
            ResearchProjectSnapshot.FromProject(
                persisted);

        if (workspace is null)
        {
            return snapshot;
        }

        return await SaveWorkspaceAsync(
            ownerUserId,
            snapshot,
            workspace);
    }

    private static async Task<ResearchProjectSnapshot>
        SaveWorkspaceAsync(
            Guid ownerUserId,
            ResearchProjectSnapshot project,
            WorkspaceSnapshot workspace,
            CancellationToken cancellationToken = default)
    {
        await using var database =
            await CreateContextAsync();

        var service =
            CreateWorkspaceService(database);

        var result =
            await service.SaveOwnedAsync(
                ownerUserId,
                project.Id,
                new SaveResearchWorkspaceRequest(
                    project.CurrentRevisionId,
                    workspace),
                cancellationToken);

        Assert.True(result.IsSuccess);

        Assert.NotNull(result.Receipt);

        return result.Receipt!.Project;
    }

    // Until Phase 4.7C, configuration records are
    // seeded through the existing domain entity.
    //
    // Production configuration mutation services
    // are intentionally not implemented yet.

    private static async Task<ResearchRunConfigurationSnapshot>
        SeedConfigurationAsync(
            Guid ownerUserId,
            Guid projectId,
            WorkspaceSnapshot workspace,
            string name,
            string entryPointFileId = "research-main",
            ResearchExecutionMode mode =
                ResearchExecutionMode.Research,
            string? environmentProfileId = "python-default",
            string? resourceProfileId = "cpu-small",
            string? parametersJson = "{\"seed\":42}")
    {
        await using var database =
            await CreateContextAsync();

        var project =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == projectId &&
                    candidate.OwnerUserId == ownerUserId &&
                    candidate.DeletedAtUtc == null);

        var configuration =
            RunConfiguration.Create(
                project,
                workspace,
                name,
                entryPointFileId,
                DateTime.UtcNow,
                mode,
                environmentProfileId,
                resourceProfileId,
                parametersJson);

        database.RunConfigurations.Add(
            configuration);

        await database.SaveChangesAsync();

        var persisted =
            await database.RunConfigurations
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == configuration.Id);

        return ResearchRunConfigurationSnapshot
            .FromConfiguration(persisted);
    }

    // ---------------------------------------------------
    // Empty configuration collections
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task EmptyConfigurationListDoesNotLoadArchive(
        bool legacy)
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await CreateProjectAsync(
                    fixture.OwnerId,
                    "Empty Configuration Collection",
                    legacy: legacy);

            await using var database =
                await CreateContextAsync();

            var archiveReader =
                new CountingArchiveReader();

            var reader =
                CreateReader(
                    database,
                    archiveReader);

            var result =
                await reader.ListOwnedAsync(
                    fixture.OwnerId,
                    project.Id);

            Assert.NotNull(result);

            Assert.Equal(
                project.Id,
                result!.ProjectId);

            Assert.Equal(
                project.CurrentRevisionId,
                result.CurrentRevisionId);

            Assert.Equal(
                legacy ? 0L : 1L,
                result.CurrentRevisionNumber);

            Assert.Empty(result.Items);

            Assert.Equal(
                0,
                archiveReader.ReadCount);

            var missing =
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    Guid.NewGuid());

            Assert.Null(missing);

            Assert.Equal(
                0,
                archiveReader.ReadCount);
        });
    }

    // ---------------------------------------------------
    // Configuration metadata and archive efficiency
    // ---------------------------------------------------

    [Fact]
    public Task ListAndDetailResolveConfigurationMetadata()
    {
        return WithFixtureAsync(async fixture =>
        {
            var workspace =
                CreateWorkspace();

            var project =
                await CreateProjectAsync(
                    fixture.OwnerId,
                    "Configuration Metadata",
                    workspace);

            // Create records in reverse alphabetical
            // order to verify deterministic listing.

            var volatility =
                await SeedConfigurationAsync(
                    fixture.OwnerId,
                    project.Id,
                    workspace,
                    "Volatility Research");

            var portfolio =
                await SeedConfigurationAsync(
                    fixture.OwnerId,
                    project.Id,
                    workspace,
                    "Portfolio Simulation",
                    "portfolio-main",
                    ResearchExecutionMode.Simulation,
                    "python-default",
                    "cpu-small",
                    "{\"simulations\":10000,\"seed\":42}");

            var script =
                await SeedConfigurationAsync(
                    fixture.OwnerId,
                    project.Id,
                    workspace,
                    "Analysis Script",
                    mode: ResearchExecutionMode.Script,
                    environmentProfileId: null,
                    resourceProfileId: null,
                    parametersJson: null);

            await using var database =
                await CreateContextAsync();

            var archiveReader =
                new CountingArchiveReader();

            var reader =
                CreateReader(
                    database,
                    archiveReader);

            var result =
                await reader.ListOwnedAsync(
                    fixture.OwnerId,
                    project.Id);

            Assert.NotNull(result);

            Assert.Equal(
                project.CurrentRevisionId,
                result!.CurrentRevisionId);

            Assert.Equal(
                project.CurrentRevisionNumber,
                result.CurrentRevisionNumber);

            Assert.Equal(
                new[]
                {
                    script,
                    portfolio,
                    volatility
                },

                result.Items
                    .Select(item => item.Configuration)
                    .ToArray());

            Assert.All(
                result.Items,
                item =>
                {
                    Assert.True(
                        item.EntryPoint.IsAvailable);

                    Assert.Equal(
                        ResearchRunConfigurationEntryPointStatus
                            .Available,
                        item.EntryPoint.Status);

                    Assert.Equal(
                        project.CurrentRevisionId,
                        item.WorkspaceRevisionId);
                });

            Assert.Equal(
                "src/main.py",
                result.Items[0].EntryPoint.Path);

            Assert.Equal(
                "src/portfolio.py",
                result.Items[1].EntryPoint.Path);

            Assert.Equal(
                "src/main.py",
                result.Items[2].EntryPoint.Path);

            Assert.Null(
                script.EnvironmentProfileId);

            Assert.Null(
                script.ResourceProfileId);

            Assert.Equal(
                "{}",
                script.ParametersJson);

            // One archive read for three configurations.

            Assert.Equal(
                1,
                archiveReader.ReadCount);

            var detail =
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    portfolio.Id);

            Assert.NotNull(detail);

            Assert.Equal(
                result.Items[1],
                detail);

            Assert.Equal(
                2,
                archiveReader.ReadCount);

            // A missing configuration does not
            // trigger another archive read.

            Assert.Null(
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    Guid.NewGuid()));

            Assert.Equal(
                2,
                archiveReader.ReadCount);

            // The reader must not track domain entities
            // or modify project/configuration state.

            Assert.Empty(
                database.ChangeTracker.Entries());

            var persistedProject =
                await database.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.Id == project.Id);

            Assert.Equal(
                project,
                ResearchProjectSnapshot.FromProject(
                    persistedProject));

            Assert.Equal(
                3,
                await database.RunConfigurations
                    .CountAsync(configuration =>
                        configuration.ProjectId ==
                        project.Id));

            Assert.Equal(
                project.CurrentRevisionNumber,
                await database.WorkspaceRevisions
                    .LongCountAsync(revision =>
                        revision.ProjectId == project.Id));
        });
    }

    // ---------------------------------------------------
    // Stable entry points across workspace revisions
    // ---------------------------------------------------

    [Theory]
    [InlineData(
        "moved",
        ResearchRunConfigurationEntryPointStatus.Available,
        "models/volatility.py")]

    [InlineData(
        "extension",
        ResearchRunConfigurationEntryPointStatus.NotPythonFile,
        "main.txt")]

    [InlineData(
        "deleted",
        ResearchRunConfigurationEntryPointStatus.Missing,
        null)]

    [InlineData(
        "recreated",
        ResearchRunConfigurationEntryPointStatus.Missing,
        null)]

    [InlineData(
        "folder",
        ResearchRunConfigurationEntryPointStatus.NotPythonFile,
        "main.py")]
    public Task EntryPointAvailabilityReflectsCurrentWorkspace(
        string mutation,
        ResearchRunConfigurationEntryPointStatus expectedStatus,
        string? expectedPath)
    {
        return WithFixtureAsync(async fixture =>
        {
            var workspace =
                CreateWorkspace();

            var project =
                await CreateProjectAsync(
                    fixture.OwnerId,
                    "Entry Point Mutation",
                    workspace);

            var originalConfiguration =
                await SeedConfigurationAsync(
                    fixture.OwnerId,
                    project.Id,
                    workspace,
                    "Research Configuration");

            var replacementNodes =
                mutation switch
                {
                    "moved" =>
                        new[]
                        {
                            WorkspaceNode.CreateFolder(
                                "models-folder",
                                null,
                                "models"),

                            WorkspaceNode.CreateFile(
                                "research-main",
                                "models-folder",
                                "volatility.py",
                                "print('moved')\n")
                        },

                    "extension" =>
                        new[]
                        {
                            WorkspaceNode.CreateFile(
                                "research-main",
                                null,
                                "main.txt",
                                "Not Python")
                        },

                    "deleted" =>
                        Array.Empty<WorkspaceNode>(),

                    "recreated" =>
                        new[]
                        {
                            WorkspaceNode.CreateFolder(
                                "source-folder",
                                null,
                                "src"),

                            WorkspaceNode.CreateFile(
                                "replacement-main",
                                "source-folder",
                                "main.py",
                                "print('replacement')\n")
                        },

                    "folder" =>
                        new[]
                        {
                            WorkspaceNode.CreateFolder(
                                "research-main",
                                null,
                                "main.py")
                        },

                    _ => throw new ArgumentOutOfRangeException(
                        nameof(mutation))
                };

            var updatedWorkspace =
                WorkspaceSnapshot.Create(
                    replacementNodes);

            var updatedProject =
                await SaveWorkspaceAsync(
                    fixture.OwnerId,
                    project,
                    updatedWorkspace);

            await using var database =
                await CreateContextAsync();

            var reader =
                CreateReader(database);

            var result =
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    originalConfiguration.Id);

            Assert.NotNull(result);

            Assert.Equal(
                expectedStatus,
                result!.EntryPoint.Status);

            Assert.Equal(
                expectedPath,
                result.EntryPoint.Path);

            Assert.Equal(
                expectedStatus ==
                    ResearchRunConfigurationEntryPointStatus.Available,

                result.EntryPoint.IsAvailable);

            Assert.Equal(
                updatedProject.CurrentRevisionId,
                result.WorkspaceRevisionId);

            // Workspace revisions must not change
            // persisted configuration metadata.

            Assert.Equal(
                originalConfiguration,
                result.Configuration);

            var list =
                await reader.ListOwnedAsync(
                    fixture.OwnerId,
                    project.Id);

            Assert.NotNull(list);

            Assert.Equal(
                updatedProject.CurrentRevisionId,
                list!.CurrentRevisionId);

            Assert.Equal(
                updatedProject.CurrentRevisionNumber,
                list.CurrentRevisionNumber);

            Assert.Equal(
                result,
                Assert.Single(list.Items));
        });
    }

    // ---------------------------------------------------
    // Legacy compatibility
    // ---------------------------------------------------

    [Fact]
    public Task LegacyConfigurationWithoutRevisionIsUnavailable()
    {
        return WithFixtureAsync(async fixture =>
        {
            var legacy =
                await CreateProjectAsync(
                    fixture.OwnerId,
                    "Unsaved Legacy Project",
                    legacy: true);

            // Simulate a legacy configuration whose
            // workspace has never been persisted.
            //
            // This is test-only domain seeding,
            // not a supported future create operation.

            var configuration =
                await SeedConfigurationAsync(
                    fixture.OwnerId,
                    legacy.Id,
                    CreateWorkspace(),
                    "Legacy Configuration");

            await using var database =
                await CreateContextAsync();

            var archiveReader =
                new CountingArchiveReader();

            var reader =
                CreateReader(
                    database,
                    archiveReader);

            var result =
                await reader.ListOwnedAsync(
                    fixture.OwnerId,
                    legacy.Id);

            Assert.NotNull(result);

            Assert.Null(
                result!.CurrentRevisionId);

            Assert.Equal(
                0L,
                result.CurrentRevisionNumber);

            var item =
                Assert.Single(result.Items);

            Assert.Equal(
                configuration,
                item.Configuration);

            Assert.Equal(
                ResearchRunConfigurationEntryPointStatus
                    .NoSavedWorkspace,
                item.EntryPoint.Status);

            Assert.False(
                item.EntryPoint.IsAvailable);

            Assert.Null(
                item.EntryPoint.Path);

            Assert.Null(
                item.WorkspaceRevisionId);

            Assert.Equal(
                0,
                archiveReader.ReadCount);
        });
    }

    // ---------------------------------------------------
    // Ownership and deletion protection
    // ---------------------------------------------------

    [Fact]
    public Task ReadsEnforceOwnershipAndProjectScope()
    {
        return WithFixtureAsync(async fixture =>
        {
            var workspace =
                CreateWorkspace();

            var first =
                await CreateProjectAsync(
                    fixture.OwnerId,
                    "First Private Project",
                    workspace);

            var second =
                await CreateProjectAsync(
                    fixture.OwnerId,
                    "Second Private Project",
                    workspace);

            var foreign =
                await CreateProjectAsync(
                    fixture.OtherOwnerId,
                    "Foreign Private Project",
                    workspace);

            var firstConfiguration =
                await SeedConfigurationAsync(
                    fixture.OwnerId,
                    first.Id,
                    workspace,
                    "First Configuration");

            var foreignConfiguration =
                await SeedConfigurationAsync(
                    fixture.OtherOwnerId,
                    foreign.Id,
                    workspace,
                    "Foreign Configuration");

            await using var database =
                await CreateContextAsync();

            var archiveReader =
                new CountingArchiveReader();

            var reader =
                CreateReader(
                    database,
                    archiveReader);

            Assert.Null(
                await reader.ListOwnedAsync(
                    fixture.OtherOwnerId,
                    first.Id));

            Assert.Null(
                await reader.ListOwnedAsync(
                    fixture.OwnerId,
                    foreign.Id));

            Assert.Null(
                await reader.ListOwnedAsync(
                    fixture.OwnerId,
                    Guid.NewGuid()));

            Assert.Null(
                await reader.GetOwnedAsync(
                    fixture.OtherOwnerId,
                    first.Id,
                    firstConfiguration.Id));

            Assert.Null(
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    second.Id,
                    firstConfiguration.Id));

            Assert.Null(
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    first.Id,
                    foreignConfiguration.Id));

            Assert.Null(
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    foreign.Id,
                    foreignConfiguration.Id));

            // Unauthorized and mismatched requests
            // must not read source archives.

            Assert.Equal(
                0,
                archiveReader.ReadCount);

            var accessible =
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    first.Id,
                    firstConfiguration.Id);

            Assert.NotNull(accessible);

            Assert.Equal(
                firstConfiguration,
                accessible!.Configuration);

            Assert.Equal(
                1,
                archiveReader.ReadCount);

            // Soft-delete the project through
            // the existing project service.

            await using (var mutationDatabase =
                await CreateContextAsync())
            {
                var projectService =
                    new ResearchProjectService(
                        mutationDatabase,
                        TimeProvider.System);

                var deletion =
                    await projectService.DeleteOwnedAsync(
                        fixture.OwnerId,
                        first.Id,
                        new DeleteResearchProjectRequest(
                            first.Version));

                Assert.True(
                    deletion.IsSuccess);
            }

            Assert.Null(
                await reader.ListOwnedAsync(
                    fixture.OwnerId,
                    first.Id));

            Assert.Null(
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    first.Id,
                    firstConfiguration.Id));

            Assert.Equal(
                1,
                archiveReader.ReadCount);

            // The configuration remains persisted
            // but is inaccessible through the reader.

            Assert.True(
                await database.RunConfigurations
                    .AnyAsync(configuration =>
                        configuration.Id ==
                        firstConfiguration.Id));
        });
    }

    // ---------------------------------------------------
    // Invalid identifiers and cancellation
    // ---------------------------------------------------

    [Fact]
    public Task ReaderValidatesIdentifiersAndCancellation()
    {
        return WithFixtureAsync(async fixture =>
        {
            await using var database =
                await CreateContextAsync();

            var archiveReader =
                new CountingArchiveReader();

            var reader =
                CreateReader(
                    database,
                    archiveReader);

            await Assert.ThrowsAsync<ArgumentException>(
                () => reader.ListOwnedAsync(
                    Guid.Empty,
                    Guid.NewGuid()));

            await Assert.ThrowsAsync<ArgumentException>(
                () => reader.GetOwnedAsync(
                    Guid.Empty,
                    Guid.NewGuid(),
                    Guid.NewGuid()));

            Assert.Null(
                await reader.ListOwnedAsync(
                    fixture.OwnerId,
                    Guid.Empty));

            Assert.Null(
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    Guid.Empty,
                    Guid.NewGuid()));

            Assert.Null(
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    Guid.NewGuid(),
                    Guid.Empty));

            using var cancellation =
                new CancellationTokenSource();

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    () => reader.ListOwnedAsync(
                        fixture.OwnerId,
                        Guid.NewGuid(),
                        cancellation.Token));

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    () => reader.GetOwnedAsync(
                        fixture.OwnerId,
                        Guid.NewGuid(),
                        Guid.NewGuid(),
                        cancellation.Token));

            Assert.Equal(
                0,
                archiveReader.ReadCount);

            Assert.Null(
                database.Database.CurrentTransaction);
        });
    }

    // ---------------------------------------------------
    // Consistent reads during concurrent workspace saves
    // ---------------------------------------------------

    [Fact]
    public Task ReadUsesOneConsistentWorkspaceRevision()
    {
        return WithFixtureAsync(async fixture =>
        {
            var workspace =
                CreateWorkspace();

            var original =
                await CreateProjectAsync(
                    fixture.OwnerId,
                    "Consistent Configuration Read",
                    workspace);

            var configuration =
                await SeedConfigurationAsync(
                    fixture.OwnerId,
                    original.Id,
                    workspace,
                    "Research Configuration");

            var gate =
                new ConfigurationReadGate();

            using var timeout =
                new CancellationTokenSource(
                    TimeSpan.FromSeconds(60));

            await using var database =
                await CreateContextAsync(gate);

            var reader =
                CreateReader(database);

            // Start a configuration read.
            //
            // It will establish its project snapshot
            // and then pause before querying configurations.

            var pendingRead =
                reader.ListOwnedAsync(
                    fixture.OwnerId,
                    original.Id,
                    timeout.Token);

            ResearchProjectSnapshot updated;

            try
            {
                await gate.Reached.Task.WaitAsync(
                    TimeSpan.FromSeconds(20),
                    timeout.Token);

                // Commit a newer workspace that removes
                // the configured Python entry point.

                updated =
                    await SaveWorkspaceAsync(
                        fixture.OwnerId,
                        original,
                        WorkspaceSnapshot.Create(
                            Array.Empty<WorkspaceNode>()),
                        timeout.Token);
            }
            finally
            {
                gate.Released.TrySetResult(true);

                await pendingRead;
            }

            var previousRead =
                await pendingRead;

            Assert.NotNull(previousRead);

            // The in-flight read must remain
            // consistent with its original snapshot.

            Assert.Equal(
                original.CurrentRevisionId,
                previousRead!.CurrentRevisionId);

            Assert.Equal(
                original.CurrentRevisionNumber,
                previousRead.CurrentRevisionNumber);

            var previousItem =
                Assert.Single(previousRead.Items);

            Assert.Equal(
                configuration,
                previousItem.Configuration);

            Assert.Equal(
                original.CurrentRevisionId,
                previousItem.WorkspaceRevisionId);

            Assert.True(
                previousItem.EntryPoint.IsAvailable);

            Assert.Equal(
                "src/main.py",
                previousItem.EntryPoint.Path);

            // A new read must observe the newly
            // committed workspace revision.

            var currentRead =
                await reader.ListOwnedAsync(
                    fixture.OwnerId,
                    original.Id,
                    timeout.Token);

            Assert.NotNull(currentRead);

            Assert.Equal(
                updated.CurrentRevisionId,
                currentRead!.CurrentRevisionId);

            Assert.Equal(
                updated.CurrentRevisionNumber,
                currentRead.CurrentRevisionNumber);

            var currentItem =
                Assert.Single(currentRead.Items);

            Assert.Equal(
                configuration,
                currentItem.Configuration);

            Assert.Equal(
                updated.CurrentRevisionId,
                currentItem.WorkspaceRevisionId);

            Assert.Equal(
                ResearchRunConfigurationEntryPointStatus
                    .Missing,
                currentItem.EntryPoint.Status);

            Assert.False(
                currentItem.EntryPoint.IsAvailable);

            Assert.Null(
                currentItem.EntryPoint.Path);

            Assert.Equal(
                original.CurrentRevisionNumber + 1,
                updated.CurrentRevisionNumber);
        });
    }
}
