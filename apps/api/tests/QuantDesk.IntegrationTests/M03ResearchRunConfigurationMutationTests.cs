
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

public sealed class M03ResearchRunConfigurationMutationTests
{
    private const string MainFileId = "research-main";

    private const string AlternativeFileId = "alternative-main";

    private const string FailureMessage =
        "Injected configuration mutation failure.";

    private sealed class RejectArchiveRead
        : ISourceArchiveReader
    {
        public WorkspaceSnapshot Read(SourceArchive archive)
        {
            throw new InvalidOperationException(
                "Configuration deletion must not read source archives.");
        }
    }

    private sealed class FailAfterMutationInterceptor
        : SaveChangesInterceptor
    {
        private bool _mutating;

        public bool MutationObserved { get; private set; }

        public override ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            Assert.NotNull(eventData.Context);

            _mutating =
                eventData.Context!
                    .ChangeTracker
                    .Entries<RunConfiguration>()
                    .Any(entry =>
                        entry.State == EntityState.Modified ||
                        entry.State == EntityState.Deleted);

            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (_mutating)
            {
                Assert.NotNull(
                    eventData.Context?
                        .Database.CurrentTransaction);

                Assert.True(result > 0);

                MutationObserved = true;

                throw new InvalidOperationException(
                    FailureMessage);
            }

            return ValueTask.FromResult(result);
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

    private static ResearchWorkspaceService CreateWorkspaceService(
        QuantDeskDbContext database,
        ISourceArchiveReader? archiveReader = null)
    {
        return new ResearchWorkspaceService(
            database,
            archiveReader ?? new ZipSourceArchiveReader(),
            new ZipSourceArchiveWriter(),
            TimeProvider.System);
    }

    private static IResearchRunConfigurationService CreateService(
        QuantDeskDbContext database,
        ISourceArchiveReader? archiveReader = null)
    {
        var workspaceService =
            CreateWorkspaceService(
                database,
                archiveReader);

        return new ResearchRunConfigurationService(
            new ResearchRunConfigurationReader(
                database,
                workspaceService),

            new ResearchRunConfigurationWriter(
                database,
                workspaceService,
                TimeProvider.System));
    }

    private static WorkspaceSnapshot CreateWorkspace(
        bool includeMainFile = true)
    {
        var nodes =
            new List<WorkspaceNode>
            {
                WorkspaceNode.CreateFile(
                    AlternativeFileId,
                    null,
                    "alternative.py",
                    "print('alternative')\n"),

                WorkspaceNode.CreateFile(
                    "notes-file",
                    null,
                    "notes.txt",
                    "Research notes")
            };

        if (includeMainFile)
        {
            nodes.Add(
                WorkspaceNode.CreateFile(
                    MainFileId,
                    null,
                    "main.py",
                    "print('research')\n"));
        }

        return WorkspaceSnapshot.Create(nodes);
    }

    private static async Task<ResearchProjectSnapshot>
        SeedProjectAsync(
            Guid ownerUserId,
            string name = "Configuration Mutation Research")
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

        var workspaceService =
            CreateWorkspaceService(database);

        var saved =
            await workspaceService.SaveOwnedAsync(
                ownerUserId,
                project.Id,
                new SaveResearchWorkspaceRequest(
                    project.CurrentRevisionId,
                    CreateWorkspace()));

        Assert.True(saved.IsSuccess);

        Assert.NotNull(saved.Receipt);

        return saved.Receipt!.Project;
    }

    private static async Task<ResearchProjectSnapshot>
        RemoveMainFileAsync(
            Guid ownerUserId,
            ResearchProjectSnapshot project)
    {
        await using var database =
            await CreateContextAsync();

        var result =
            await CreateWorkspaceService(database)
                .SaveOwnedAsync(
                    ownerUserId,
                    project.Id,
                    new SaveResearchWorkspaceRequest(
                        project.CurrentRevisionId,
                        CreateWorkspace(
                            includeMainFile: false)));

        Assert.True(result.IsSuccess);

        Assert.NotNull(result.Receipt);

        Assert.True(
            result.Receipt!.CreatedNewRevision);

        return result.Receipt.Project;
    }

    private static async Task<ResearchRunConfigurationSnapshot>
        CreateConfigurationAsync(
            IResearchRunConfigurationService service,
            Guid ownerUserId,
            ResearchProjectSnapshot project,
            string name = "Volatility Research")
    {
        var result =
            await service.CreateOwnedAsync(
                ownerUserId,
                project.Id,
                new CreateResearchRunConfigurationRequest(
                    name,
                    MainFileId,
                    ResearchExecutionMode.Research,
                    project.CurrentRevisionId!.Value,
                    "python-default",
                    "cpu-small",
                    "{\"seed\":42}"));

        Assert.True(result.IsSuccess);

        Assert.NotNull(result.Configuration);

        return result.Configuration!;
    }

    private static UpdateResearchRunConfigurationRequest
        UpdateRequest(
            ResearchProjectSnapshot project,
            ResearchRunConfigurationSnapshot configuration)
    {
        return new UpdateResearchRunConfigurationRequest(
            configuration.Name,
            configuration.EntryPointFileId,
            configuration.Mode,
            project.CurrentRevisionId!.Value,
            configuration.Version,
            configuration.EnvironmentProfileId,
            configuration.ResourceProfileId,
            configuration.ParametersJson);
    }

    private static ResearchRunConfigurationSnapshot AssertSuccess(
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

    private static async Task AssertProjectUnchangedAsync(
        ResearchProjectSnapshot original,
        int expectedConfigurations)
    {
        await using var database =
            await CreateContextAsync();

        var persisted =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(project =>
                    project.Id == original.Id);

        Assert.Equal(
            original,
            ResearchProjectSnapshot.FromProject(persisted));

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
    }

    private static async Task AssertPersistedConfigurationAsync(
        Guid ownerUserId,
        ResearchRunConfigurationSnapshot expected)
    {
        await using var database =
            await CreateContextAsync();

        var service =
            CreateService(database);

        var loaded =
            await service.GetOwnedAsync(
                ownerUserId,
                expected.ProjectId,
                expected.Id);

        Assert.NotNull(loaded);

        Assert.Equal(
            expected,
            loaded!.Configuration);
    }

    // ---------------------------------------------------
    // Successful updates and unchanged-update detection
    // ---------------------------------------------------

    [Fact]
    public Task UpdatePreservesIndependentConfigurationLifecycle()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(fixture.OwnerId);

            await using var database =
                await CreateContextAsync();

            var service =
                CreateService(database);

            var original =
                await CreateConfigurationAsync(
                    service,
                    fixture.OwnerId,
                    project);

            var request =
                UpdateRequest(project, original) with
                {
                    Name = "Portfolio Simulation",

                    EntryPointFileId = AlternativeFileId,

                    Mode = ResearchExecutionMode.Simulation,

                    EnvironmentProfileId = null,

                    ResourceProfileId = null,

                    // Preserve existing parameters.
                    ParametersJson = null
                };

            var updated =
                AssertSuccess(
                    await service.UpdateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        original.Id,
                        request));

            Assert.Equal(original.Id, updated.Id);

            Assert.Equal(original.ProjectId, updated.ProjectId);

            Assert.Equal(
                "Portfolio Simulation",
                updated.Name);

            Assert.Equal(
                AlternativeFileId,
                updated.EntryPointFileId);

            Assert.Equal(
                ResearchExecutionMode.Simulation,
                updated.Mode);

            Assert.Null(updated.EnvironmentProfileId);

            Assert.Null(updated.ResourceProfileId);

            Assert.Equal(
                original.ParametersJson,
                updated.ParametersJson);

            Assert.Equal(
                original.Version + 1,
                updated.Version);

            Assert.Equal(
                original.CreatedAtUtc,
                updated.CreatedAtUtc);

            Assert.True(
                updated.UpdatedAtUtc >=
                original.UpdatedAtUtc);

            Assert.Equal(
                0L,
                updated.UpdatedAtUtc.Ticks % 10);

            var unchanged =
                AssertSuccess(
                    await service.UpdateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        updated.Id,
                        UpdateRequest(project, updated)));

            // No change means no new version and no
            // modification of the previous timestamp.

            Assert.Equal(updated, unchanged);

            var cleared =
                AssertSuccess(
                    await service.UpdateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        updated.Id,
                        UpdateRequest(project, updated) with
                        {
                            ParametersJson = "{}"
                        }));

            Assert.Equal(
                "{}",
                cleared.ParametersJson);

            Assert.Equal(
                updated.Version + 1,
                cleared.Version);

            var view =
                await service.GetOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    original.Id);

            Assert.NotNull(view);

            Assert.Equal(
                cleared,
                view!.Configuration);

            Assert.Equal(
                "alternative.py",
                view.EntryPoint.Path);

            Assert.True(view.EntryPoint.IsAvailable);

            Assert.Empty(
                database.ChangeTracker
                    .Entries<RunConfiguration>());

            Assert.Null(
                database.Database.CurrentTransaction);

            await AssertPersistedConfigurationAsync(
                fixture.OwnerId,
                cleared);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 1);
        });
    }

    // ---------------------------------------------------
    // Stale versions, duplicate names and invalid updates
    // ---------------------------------------------------

    [Fact]
    public Task InvalidUpdatesPreserveCommittedConfigurations()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(fixture.OwnerId);

            await using var database =
                await CreateContextAsync();

            var service =
                CreateService(database);

            var first =
                await CreateConfigurationAsync(
                    service,
                    fixture.OwnerId,
                    project,
                    "First Research");

            var second =
                await CreateConfigurationAsync(
                    service,
                    fixture.OwnerId,
                    project,
                    "Second Research");

            var valid =
                UpdateRequest(project, first);

            var cases =
                new (
                    UpdateResearchRunConfigurationRequest? Request,
                    ResearchRunConfigurationCommandStatus Status)[]
                {
                    (
                        null,
                        ResearchRunConfigurationCommandStatus.InvalidInput
                    ),
                    (
                        valid with { ExpectedVersion = -1 },
                        ResearchRunConfigurationCommandStatus.InvalidInput
                    ),
                    (
                        valid with
                        {
                            ExpectedVersion = first.Version + 1
                        },
                        ResearchRunConfigurationCommandStatus.VersionConflict
                    ),
                    (
                        valid with
                        {
                            ExpectedRevisionId = Guid.NewGuid()
                        },
                        ResearchRunConfigurationCommandStatus.WorkspaceRevisionConflict
                    ),
                    (
                        valid with { Name = " second research " },
                        ResearchRunConfigurationCommandStatus.NameConflict
                    ),
                    (
                        valid with { Name = " " },
                        ResearchRunConfigurationCommandStatus.InvalidInput
                    ),
                    (
                        valid with { Name = new string('x', 81) },
                        ResearchRunConfigurationCommandStatus.InvalidInput
                    ),
                    (
                        valid with { ParametersJson = "[]" },
                        ResearchRunConfigurationCommandStatus.InvalidInput
                    ),
                    (
                        valid with
                        {
                            ParametersJson = "{\"seed\":1,\"seed\":2}"
                        },
                        ResearchRunConfigurationCommandStatus.InvalidInput
                    ),
                    (
                        valid with { Mode = (ResearchExecutionMode)999 },
                        ResearchRunConfigurationCommandStatus.InvalidInput
                    ),
                    (
                        valid with { EntryPointFileId = "missing-file" },
                        ResearchRunConfigurationCommandStatus.EntryPointUnavailable
                    ),
                    (
                        valid with { EntryPointFileId = "notes-file" },
                        ResearchRunConfigurationCommandStatus.EntryPointUnavailable
                    )
                };

            foreach (var testCase in cases)
            {
                var result =
                    await service.UpdateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        first.Id,
                        testCase.Request);

                AssertFailure(
                    result,
                    testCase.Status);

                Assert.Null(
                    database.Database.CurrentTransaction);

                Assert.Empty(
                    database.ChangeTracker
                        .Entries<RunConfiguration>());
            }

            await AssertPersistedConfigurationAsync(
                fixture.OwnerId,
                first);

            await AssertPersistedConfigurationAsync(
                fixture.OwnerId,
                second);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 2);
        });
    }

    // ---------------------------------------------------
    // Broken references and repair
    // ---------------------------------------------------

    [Fact]
    public Task BrokenEntryPointCanBeRetainedOrRepaired()
    {
        return WithFixtureAsync(async fixture =>
        {
            var originalProject =
                await SeedProjectAsync(fixture.OwnerId);

            await using var database =
                await CreateContextAsync();

            var service =
                CreateService(database);

            var original =
                await CreateConfigurationAsync(
                    service,
                    fixture.OwnerId,
                    originalProject);

            var updatedProject =
                await RemoveMainFileAsync(
                    fixture.OwnerId,
                    originalProject);

            var broken =
                await service.GetOwnedAsync(
                    fixture.OwnerId,
                    originalProject.Id,
                    original.Id);

            Assert.NotNull(broken);

            Assert.Equal(
                ResearchRunConfigurationEntryPointStatus.Missing,
                broken!.EntryPoint.Status);

            Assert.Equal(
                original,
                broken.Configuration);

            var stale =
                await service.UpdateOwnedAsync(
                    fixture.OwnerId,
                    originalProject.Id,
                    original.Id,
                    UpdateRequest(
                        originalProject,
                        original));

            AssertFailure(
                stale,
                ResearchRunConfigurationCommandStatus
                    .WorkspaceRevisionConflict);

            // Editing configuration metadata is
            // permitted while retaining the broken ID.

            var retained =
                AssertSuccess(
                    await service.UpdateOwnedAsync(
                        fixture.OwnerId,
                        updatedProject.Id,
                        original.Id,
                        UpdateRequest(
                            updatedProject,
                            original) with
                        {
                            Name = "Broken Research Configuration"
                        }));

            Assert.Equal(
                MainFileId,
                retained.EntryPointFileId);

            Assert.Equal(
                original.Version + 1,
                retained.Version);

            var retainedView =
                await service.GetOwnedAsync(
                    fixture.OwnerId,
                    updatedProject.Id,
                    retained.Id);

            Assert.NotNull(retainedView);

            Assert.False(
                retainedView!.EntryPoint.IsAvailable);

            var rejected =
                await service.UpdateOwnedAsync(
                    fixture.OwnerId,
                    updatedProject.Id,
                    retained.Id,
                    UpdateRequest(
                        updatedProject,
                        retained) with
                    {
                        EntryPointFileId = "notes-file"
                    });

            AssertFailure(
                rejected,
                ResearchRunConfigurationCommandStatus
                    .EntryPointUnavailable);

            // Repair the configuration by selecting
            // a different valid Python node.

            var repaired =
                AssertSuccess(
                    await service.UpdateOwnedAsync(
                        fixture.OwnerId,
                        updatedProject.Id,
                        retained.Id,
                        UpdateRequest(
                            updatedProject,
                            retained) with
                        {
                            EntryPointFileId = AlternativeFileId
                        }));

            Assert.Equal(
                retained.Id,
                repaired.Id);

            Assert.Equal(
                retained.Version + 1,
                repaired.Version);

            var repairedView =
                await service.GetOwnedAsync(
                    fixture.OwnerId,
                    updatedProject.Id,
                    repaired.Id);

            Assert.NotNull(repairedView);

            Assert.True(
                repairedView!.EntryPoint.IsAvailable);

            Assert.Equal(
                "alternative.py",
                repairedView.EntryPoint.Path);

            Assert.Equal(
                updatedProject.CurrentRevisionId,
                repairedView.WorkspaceRevisionId);

            await AssertProjectUnchangedAsync(
                updatedProject,
                expectedConfigurations: 1);
        });
    }

    // ---------------------------------------------------
    // Physical configuration deletion
    // ---------------------------------------------------

    [Fact]
    public Task DeleteRemovesOnlyConfigurationAndRequiresNoArchiveRead()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(fixture.OwnerId);

            ResearchRunConfigurationSnapshot configuration;

            await using (var database =
                await CreateContextAsync())
            {
                var service =
                    CreateService(database);

                configuration =
                    await CreateConfigurationAsync(
                        service,
                        fixture.OwnerId,
                        project);
            }

            // Remove the Python file first, leaving
            // the configuration with a broken reference.

            var updatedProject =
                await RemoveMainFileAsync(
                    fixture.OwnerId,
                    project);

            await using (var database =
                await CreateContextAsync())
            {
                var service =
                    CreateService(
                        database,
                        new RejectArchiveRead());

                var stale =
                    await service.DeleteOwnedAsync(
                        fixture.OwnerId,
                        updatedProject.Id,
                        configuration.Id,
                        new DeleteResearchRunConfigurationRequest(
                            configuration.Version + 1));

                AssertFailure(
                    stale,
                    ResearchRunConfigurationCommandStatus
                        .VersionConflict);

                var deleted =
                    AssertSuccess(
                        await service.DeleteOwnedAsync(
                            fixture.OwnerId,
                            updatedProject.Id,
                            configuration.Id,
                            new DeleteResearchRunConfigurationRequest(
                                configuration.Version)));

                Assert.Equal(
                    configuration,
                    deleted);

                var repeated =
                    await service.DeleteOwnedAsync(
                        fixture.OwnerId,
                        updatedProject.Id,
                        configuration.Id,
                        new DeleteResearchRunConfigurationRequest(
                            configuration.Version));

                AssertFailure(
                    repeated,
                    ResearchRunConfigurationCommandStatus
                        .ConfigurationNotFound);

                Assert.Empty(
                    database.ChangeTracker
                        .Entries<RunConfiguration>());

                Assert.Null(
                    database.Database.CurrentTransaction);

                // Empty list does not need archive access.

                var list =
                    await service.ListOwnedAsync(
                        fixture.OwnerId,
                        updatedProject.Id);

                Assert.NotNull(list);

                Assert.Empty(list!.Items);
            }

            await AssertProjectUnchangedAsync(
                updatedProject,
                expectedConfigurations: 0);

            // Deleting a configuration releases its
            // name for reuse without reusing its identity.

            await using var verification =
                await CreateContextAsync();

            var verificationService =
                CreateService(verification);

            var replacement =
                AssertSuccess(
                    await verificationService.CreateOwnedAsync(
                        fixture.OwnerId,
                        updatedProject.Id,
                        new CreateResearchRunConfigurationRequest(
                            configuration.Name,
                            AlternativeFileId,
                            ResearchExecutionMode.Script,
                            updatedProject.CurrentRevisionId!.Value)));

            Assert.NotEqual(
                configuration.Id,
                replacement.Id);

            Assert.Equal(
                0L,
                replacement.Version);

            await AssertProjectUnchangedAsync(
                updatedProject,
                expectedConfigurations: 1);
        });
    }

    // ---------------------------------------------------
    // Ownership and project isolation
    // ---------------------------------------------------

    [Fact]
    public Task MutationsEnforceOwnershipAndProjectScope()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Private Configuration Project");

            var otherProject =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Another Configuration Project");

            await using var database =
                await CreateContextAsync();

            var service =
                CreateService(database);

            var original =
                await CreateConfigurationAsync(
                    service,
                    fixture.OwnerId,
                    project);

            var update =
                UpdateRequest(project, original);

            var delete =
                new DeleteResearchRunConfigurationRequest(
                    original.Version);

            AssertFailure(
                await service.UpdateOwnedAsync(
                    fixture.OtherOwnerId,
                    project.Id,
                    original.Id,
                    update),

                ResearchRunConfigurationCommandStatus
                    .ProjectNotFound);

            AssertFailure(
                await service.DeleteOwnedAsync(
                    fixture.OtherOwnerId,
                    project.Id,
                    original.Id,
                    delete),

                ResearchRunConfigurationCommandStatus
                    .ProjectNotFound);

            AssertFailure(
                await service.UpdateOwnedAsync(
                    fixture.OwnerId,
                    otherProject.Id,
                    original.Id,
                    UpdateRequest(otherProject, original)),

                ResearchRunConfigurationCommandStatus
                    .ConfigurationNotFound);

            AssertFailure(
                await service.DeleteOwnedAsync(
                    fixture.OwnerId,
                    otherProject.Id,
                    original.Id,
                    delete),

                ResearchRunConfigurationCommandStatus
                    .ConfigurationNotFound);

            AssertFailure(
                await service.UpdateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    Guid.NewGuid(),
                    update),

                ResearchRunConfigurationCommandStatus
                    .ConfigurationNotFound);

            await using (var deletionDatabase =
                await CreateContextAsync())
            {
                var projectService =
                    new ResearchProjectService(
                        deletionDatabase,
                        TimeProvider.System);

                var deleted =
                    await projectService.DeleteOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        new DeleteResearchProjectRequest(
                            project.Version));

                Assert.True(deleted.IsSuccess);
            }

            AssertFailure(
                await service.UpdateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    original.Id,
                    update),

                ResearchRunConfigurationCommandStatus
                    .ProjectNotFound);

            AssertFailure(
                await service.DeleteOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    original.Id,
                    delete),

                ResearchRunConfigurationCommandStatus
                    .ProjectNotFound);

            Assert.Null(
                await service.GetOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    original.Id));

            // Soft deletion of the parent project
            // must preserve configuration metadata.

            var retained =
                await database.RunConfigurations
                    .AsNoTracking()
                    .SingleAsync(configuration =>
                        configuration.Id == original.Id);

            Assert.Equal(
                original,
                ResearchRunConfigurationSnapshot
                    .FromConfiguration(retained));

            await AssertProjectUnchangedAsync(
                otherProject,
                expectedConfigurations: 0);
        });
    }

    // ---------------------------------------------------
    // Transaction rollback after actual database writes
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FailedMutationRollsBackCommittedConfiguration(
        bool delete)
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(fixture.OwnerId);

            ResearchRunConfigurationSnapshot original;

            await using (var seed =
                await CreateContextAsync())
            {
                original =
                    await CreateConfigurationAsync(
                        CreateService(seed),
                        fixture.OwnerId,
                        project);
            }

            var interceptor =
                new FailAfterMutationInterceptor();

            await using (var database =
                await CreateContextAsync(interceptor))
            {
                var service =
                    CreateService(database);

                var exception =
                    await Assert.ThrowsAsync<
                        InvalidOperationException>(
                            async () =>
                            {
                                if (delete)
                                {
                                    await service.DeleteOwnedAsync(
                                        fixture.OwnerId,
                                        project.Id,
                                        original.Id,
                                        new DeleteResearchRunConfigurationRequest(
                                            original.Version));
                                }
                                else
                                {
                                    await service.UpdateOwnedAsync(
                                        fixture.OwnerId,
                                        project.Id,
                                        original.Id,
                                        UpdateRequest(project, original) with
                                        {
                                            Name = "Uncommitted Research"
                                        });
                                }
                            });

                Assert.Equal(
                    FailureMessage,
                    exception.Message);

                Assert.True(
                    interceptor.MutationObserved);

                Assert.Null(
                    database.Database.CurrentTransaction);

                Assert.Empty(
                    database.ChangeTracker
                        .Entries<RunConfiguration>());
            }

            await AssertPersistedConfigurationAsync(
                fixture.OwnerId,
                original);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 1);
        });
    }

    // ---------------------------------------------------
    // Identifier, cancellation and transaction guards
    // ---------------------------------------------------

    [Fact]
    public Task MutationsRejectInvalidContextAndIdentifiers()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(fixture.OwnerId);

            await using var database =
                await CreateContextAsync();

            var service =
                CreateService(database);

            var original =
                await CreateConfigurationAsync(
                    service,
                    fixture.OwnerId,
                    project);

            var update =
                UpdateRequest(project, original);

            var delete =
                new DeleteResearchRunConfigurationRequest(
                    original.Version);

            await Assert.ThrowsAsync<ArgumentException>(
                () => service.UpdateOwnedAsync(
                    Guid.Empty,
                    project.Id,
                    original.Id,
                    update));

            await Assert.ThrowsAsync<ArgumentException>(
                () => service.DeleteOwnedAsync(
                    Guid.Empty,
                    project.Id,
                    original.Id,
                    delete));

            AssertFailure(
                await service.UpdateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    Guid.Empty,
                    update),

                ResearchRunConfigurationCommandStatus
                    .InvalidInput);

            AssertFailure(
                await service.DeleteOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    Guid.Empty,
                    delete),

                ResearchRunConfigurationCommandStatus
                    .InvalidInput);

            AssertFailure(
                await service.DeleteOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    original.Id,
                    null),

                ResearchRunConfigurationCommandStatus
                    .InvalidInput);

            AssertFailure(
                await service.DeleteOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    original.Id,
                    new DeleteResearchRunConfigurationRequest(-1)),

                ResearchRunConfigurationCommandStatus
                    .InvalidInput);

            using var cancellation =
                new CancellationTokenSource();

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    () => service.UpdateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        original.Id,
                        update,
                        cancellation.Token));

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    () => service.DeleteOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        original.Id,
                        delete,
                        cancellation.Token));

            await using (var transaction =
                await database.Database.BeginTransactionAsync())
            {
                await Assert.ThrowsAsync<
                    InvalidOperationException>(
                        () => service.UpdateOwnedAsync(
                            fixture.OwnerId,
                            project.Id,
                            original.Id,
                            update));

                await Assert.ThrowsAsync<
                    InvalidOperationException>(
                        () => service.DeleteOwnedAsync(
                            fixture.OwnerId,
                            project.Id,
                            original.Id,
                            delete));

                await transaction.RollbackAsync();
            }

            var pending =
                ResearchProject.Create(
                    fixture.OwnerId,
                    "Pending Unrelated Project",
                    ResearchProjectTemplate.Blank,
                    DateTime.UtcNow);

            database.ResearchProjects.Add(pending);

            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => service.UpdateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        original.Id,
                        update));

            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => service.DeleteOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        original.Id,
                        delete));

            Assert.Equal(
                EntityState.Added,
                database.Entry(pending).State);

            database.Entry(pending).State =
                EntityState.Detached;

            await AssertPersistedConfigurationAsync(
                fixture.OwnerId,
                original);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 1);
        });
    }
}
