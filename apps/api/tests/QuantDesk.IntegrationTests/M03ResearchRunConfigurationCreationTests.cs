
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

public sealed class M03ResearchRunConfigurationCreationTests
{
    private const string EntryPointId =
        "research-main";

    private const string FailureMessage =
        "Injected configuration persistence failure.";

    // ---------------------------------------------------
    // Test infrastructure
    // ---------------------------------------------------

    private sealed class FailAfterInsertInterceptor
        : SaveChangesInterceptor
    {
        private bool _insertingConfiguration;

        public bool InsertObserved { get; private set; }

        public override ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            Assert.NotNull(eventData.Context);

            _insertingConfiguration =
                eventData.Context!
                    .ChangeTracker
                    .Entries<RunConfiguration>()
                    .Any(entry =>
                        entry.State == EntityState.Added);

            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (_insertingConfiguration)
            {
                Assert.NotNull(
                    eventData.Context?
                        .Database.CurrentTransaction);

                Assert.True(result > 0);

                InsertObserved = true;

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
            // Remove configuration rows before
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
        CreateWorkspaceService(
            QuantDeskDbContext database)
    {
        return new ResearchWorkspaceService(
            database,
            new ZipSourceArchiveReader(),
            new ZipSourceArchiveWriter(),
            TimeProvider.System);
    }

    private static ResearchRunConfigurationWriter
        CreateWriter(
            QuantDeskDbContext database)
    {
        return new ResearchRunConfigurationWriter(
            database,
            CreateWorkspaceService(database),
            TimeProvider.System);
    }

    private static ResearchRunConfigurationReader
        CreateReader(
            QuantDeskDbContext database)
    {
        return new ResearchRunConfigurationReader(
            database,
            CreateWorkspaceService(database));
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
                    EntryPointId,
                    "source-folder",
                    "main.py",
                    "print('research')\n"),

                WorkspaceNode.CreateFile(
                    "notes-file",
                    null,
                    "notes.txt",
                    "Research notes")
            });
    }

    private static async Task<ResearchProjectSnapshot>
        SeedProjectAsync(
            Guid ownerUserId,
            string name,
            bool legacy = false)
    {
        await using var database =
            await CreateContextAsync();

        if (legacy)
        {
            var legacyProject =
                ResearchProject.Create(
                    ownerUserId,
                    name,
                    ResearchProjectTemplate.Blank,
                    DateTime.UtcNow);

            database.ResearchProjects.Add(
                legacyProject);

            await database.SaveChangesAsync();

            var persistedLegacy =
    await database.ResearchProjects
        .AsNoTracking()
        .SingleAsync(candidate =>
            candidate.Id == legacyProject.Id);

return ResearchProjectSnapshot
    .FromProject(persistedLegacy);
        }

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

        Assert.Equal(
            2L,
            saved.Receipt!.Project.CurrentRevisionNumber);

        return saved.Receipt.Project;
    }

    private static CreateResearchRunConfigurationRequest
        CreateRequest(
            ResearchProjectSnapshot project,
            string name = "Volatility Research")
    {
        return new CreateResearchRunConfigurationRequest(
            name,
            EntryPointId,
            ResearchExecutionMode.Research,
            project.CurrentRevisionId!.Value,
            "python-default",
            "cpu-small",
            "{\"confidence\":0.99,\"seed\":42}");
    }

    private static void AssertFailure(
        ResearchRunConfigurationCommandResult result,
        ResearchRunConfigurationCommandStatus expectedStatus)
    {
        Assert.False(result.IsSuccess);

        Assert.Equal(
            expectedStatus,
            result.Status);

        Assert.Null(
            result.Configuration);
    }

    private static async Task AssertProjectUnchangedAsync(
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
    }

    // ---------------------------------------------------
    // Successful creation and execution modes
    // ---------------------------------------------------

    [Theory]
    [InlineData(ResearchExecutionMode.Script)]
    [InlineData(ResearchExecutionMode.Research)]
    [InlineData(ResearchExecutionMode.Model)]
    [InlineData(ResearchExecutionMode.Backtest)]
    [InlineData(ResearchExecutionMode.Simulation)]
    public Task CreationPersistsConfigurationWithoutChangingWorkspace(
        ResearchExecutionMode mode)
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Execution Mode Research");

            await using var database =
                await CreateContextAsync();

            var writer =
                CreateWriter(database);

            var request =
                CreateRequest(project) with
                {
                    Mode = mode
                };

            var result =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    request);

            Assert.True(result.IsSuccess);

            Assert.NotNull(result.Configuration);

            var created =
                result.Configuration!;

            Assert.NotEqual(
                Guid.Empty,
                created.Id);

            Assert.Equal(
                project.Id,
                created.ProjectId);

            Assert.Equal(
                request.Name,
                created.Name);

            Assert.Equal(
                EntryPointId,
                created.EntryPointFileId);

            Assert.Equal(
                mode,
                created.Mode);

            Assert.Equal(
                request.EnvironmentProfileId,
                created.EnvironmentProfileId);

            Assert.Equal(
                request.ResourceProfileId,
                created.ResourceProfileId);

            Assert.Equal(
                request.ParametersJson,
                created.ParametersJson);

            Assert.Equal(
                0L,
                created.Version);

            Assert.Equal(
                created.CreatedAtUtc,
                created.UpdatedAtUtc);

            Assert.Equal(
                DateTimeKind.Utc,
                created.CreatedAtUtc.Kind);

            Assert.Equal(
                0L,
                created.CreatedAtUtc.Ticks % 10);

            Assert.Empty(
                database.ChangeTracker
                    .Entries<RunConfiguration>());

            Assert.Null(
                database.Database.CurrentTransaction);

            // Verify the committed configuration
            // through an independent database context.

            await using var verification =
                await CreateContextAsync();

            var reader =
                CreateReader(verification);

            var loaded =
                await reader.GetOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    created.Id);

            Assert.NotNull(loaded);

            Assert.Equal(
                created,
                loaded!.Configuration);

            Assert.Equal(
                project.CurrentRevisionId,
                loaded.WorkspaceRevisionId);

            Assert.True(
                loaded.EntryPoint.IsAvailable);

            Assert.Equal(
                "src/main.py",
                loaded.EntryPoint.Path);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 1);
        });
    }

    // ---------------------------------------------------
    // Name normalization and project-scoped uniqueness
    // ---------------------------------------------------

    [Fact]
    public Task ConfigurationNamesAreUniqueWithinTheirProject()
    {
        return WithFixtureAsync(async fixture =>
        {
            var firstProject =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "First Research Project");

            var secondProject =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Second Research Project");

            await using var database =
                await CreateContextAsync();

            var writer =
                CreateWriter(database);

            var first =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    firstProject.Id,
                    CreateRequest(
                        firstProject,
                        "Volatility Research"));

            Assert.True(first.IsSuccess);

            var duplicate =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    firstProject.Id,
                    CreateRequest(
                        firstProject,
                        " volatility research "));

            AssertFailure(
                duplicate,
                ResearchRunConfigurationCommandStatus
                    .NameConflict);

            // Different names can reference the
            // exact same Python entry point.

            var alternativeRequest =
                CreateRequest(
                    firstProject,
                    "Alternative Research") with
                {
                    EnvironmentProfileId = null,
                    ResourceProfileId = null,
                    ParametersJson = null
                };

            var alternative =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    firstProject.Id,
                    alternativeRequest);

            Assert.True(alternative.IsSuccess);

            Assert.NotNull(
                alternative.Configuration);

            Assert.Null(
                alternative.Configuration!
                    .EnvironmentProfileId);

            Assert.Null(
                alternative.Configuration
                    .ResourceProfileId);

            Assert.Equal(
                "{}",
                alternative.Configuration
                    .ParametersJson);

            // The same normalized name is allowed
            // in a different project.

            var second =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    secondProject.Id,
                    CreateRequest(
                        secondProject,
                        "Volatility Research"));

            Assert.True(second.IsSuccess);

            Assert.NotEqual(
                first.Configuration!.Id,
                second.Configuration!.Id);

            await AssertProjectUnchangedAsync(
                firstProject,
                expectedConfigurations: 2);

            await AssertProjectUnchangedAsync(
                secondProject,
                expectedConfigurations: 1);
        });
    }

    // ---------------------------------------------------
    // Workspace revision concurrency
    // ---------------------------------------------------

    [Fact]
    public Task CreationRejectsStaleAndUnsavedWorkspaceRevisions()
    {
        return WithFixtureAsync(async fixture =>
        {
            var original =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Stale Configuration Research");

            ResearchProjectSnapshot updated;

            await using (var mutationDatabase =
                await CreateContextAsync())
            {
                var workspace =
                    WorkspaceSnapshot.Create(
                        new[]
                        {
                            WorkspaceNode.CreateFile(
                                EntryPointId,
                                null,
                                "renamed.py",
                                "print('updated research')\n")
                        });

                var service =
                    CreateWorkspaceService(
                        mutationDatabase);

                var saved =
                    await service.SaveOwnedAsync(
                        fixture.OwnerId,
                        original.Id,
                        new SaveResearchWorkspaceRequest(
                            original.CurrentRevisionId,
                            workspace));

                Assert.True(saved.IsSuccess);

                updated =
                    saved.Receipt!.Project;
            }

            var legacy =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Unsaved Legacy Research",
                    legacy: true);

            await using var database =
                await CreateContextAsync();

            var writer =
                CreateWriter(database);

            var stale =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    original.Id,
                    CreateRequest(original));

            AssertFailure(
                stale,
                ResearchRunConfigurationCommandStatus
                    .WorkspaceRevisionConflict);

            var unsavedRequest =
                CreateRequest(updated) with
                {
                    ExpectedRevisionId = Guid.NewGuid()
                };

            var unsaved =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    legacy.Id,
                    unsavedRequest);

            AssertFailure(
                unsaved,
                ResearchRunConfigurationCommandStatus
                    .WorkspaceRevisionConflict);

            // Retrying against the actual current
            // revision must succeed.

            var retry =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    updated.Id,
                    CreateRequest(updated));

            Assert.True(retry.IsSuccess);

            await AssertProjectUnchangedAsync(
                updated,
                expectedConfigurations: 1);

            await AssertProjectUnchangedAsync(
                legacy,
                expectedConfigurations: 0);
        });
    }

    // ---------------------------------------------------
    // Ownership and active project protection
    // ---------------------------------------------------

    [Fact]
    public Task CreationRequiresAnActiveOwnedProject()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Private Configuration Project");

            await using var database =
                await CreateContextAsync();

            var writer =
                CreateWriter(database);

            var request =
                CreateRequest(project);

            var foreign =
                await writer.CreateOwnedAsync(
                    fixture.OtherOwnerId,
                    project.Id,
                    request);

            AssertFailure(
                foreign,
                ResearchRunConfigurationCommandStatus
                    .ProjectNotFound);

            var missing =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    Guid.NewGuid(),
                    request);

            AssertFailure(
                missing,
                ResearchRunConfigurationCommandStatus
                    .ProjectNotFound);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 0);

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
                        project.Id,
                        new DeleteResearchProjectRequest(
                            project.Version));

                Assert.True(deletion.IsSuccess);
            }

            var deleted =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    request);

            AssertFailure(
                deleted,
                ResearchRunConfigurationCommandStatus
                    .ProjectNotFound);

            Assert.Equal(
                0,
                await database.RunConfigurations
                    .CountAsync(configuration =>
                        configuration.ProjectId == project.Id));
        });
    }

    // ---------------------------------------------------
    // Domain and request validation
    // ---------------------------------------------------

    [Fact]
    public Task InvalidRequestsDoNotPersistConfigurations()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Invalid Configuration Research");

            await using var database =
                await CreateContextAsync();

            var writer =
                CreateWriter(database);

            var valid =
                CreateRequest(project);

            CreateResearchRunConfigurationRequest?[]
                invalidRequests =
                [
                    null,

                    valid with
                    {
                        Name = null
                    },

                    valid with
                    {
                        Name = " "
                    },

                    valid with
                    {
                        Name = new string('x', 81)
                    },

                    valid with
                    {
                        EntryPointFileId = null
                    },

                    valid with
                    {
                        EntryPointFileId = " "
                    },

                    valid with
                    {
                        Mode = (ResearchExecutionMode)999
                    },

                    valid with
                    {
                        ExpectedRevisionId = Guid.Empty
                    },

                    valid with
                    {
                        ParametersJson = "not-json"
                    },

                    valid with
                    {
                        ParametersJson = "[]"
                    },

                    valid with
                    {
                        ParametersJson =
                            "{\"seed\":1,\"seed\":2}"
                    },

                    valid with
                    {
                        ParametersJson =
                            "{\"value\":9007199254740992}"
                    }
                ];

            foreach (var request in invalidRequests)
            {
                var result =
                    await writer.CreateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        request);

                AssertFailure(
                    result,
                    ResearchRunConfigurationCommandStatus
                        .InvalidInput);

                Assert.Null(
                    database.Database.CurrentTransaction);

                Assert.Empty(
                    database.ChangeTracker
                        .Entries<RunConfiguration>());
            }

            var emptyProjectId =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    Guid.Empty,
                    valid);

            AssertFailure(
                emptyProjectId,
                ResearchRunConfigurationCommandStatus
                    .InvalidInput);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 0);
        });
    }

    [Fact]
    public Task EntryPointMustReferenceAnExistingPythonFile()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Entry Point Validation");

            await using var database =
                await CreateContextAsync();

            var writer =
                CreateWriter(database);

            var unavailableEntryPoints =
                new[]
                {
                    "missing-file",
                    "source-folder",
                    "notes-file"
                };

            foreach (var entryPointId
                in unavailableEntryPoints)
            {
                var request =
                    CreateRequest(project) with
                    {
                        EntryPointFileId = entryPointId
                    };

                var result =
                    await writer.CreateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        request);

                AssertFailure(
                    result,
                    ResearchRunConfigurationCommandStatus
                        .EntryPointUnavailable);
            }

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 0);
        });
    }

    // ---------------------------------------------------
    // Maximum configuration collection size
    // ---------------------------------------------------

    [Fact]
    public Task CreationEnforcesFiftyConfigurationLimit()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Configuration Capacity Research");

            // Seed 49 valid configuration records
            // through the existing domain entity.

            await using (var seed =
                await CreateContextAsync())
            {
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
                    var configuration =
                        RunConfiguration.Create(
                            domainProject,
                            workspace,
                            $"Configuration {index:D2}",
                            EntryPointId,
                            DateTime.UtcNow);

                    seed.RunConfigurations.Add(
                        configuration);
                }

                await seed.SaveChangesAsync();
            }

            await using var database =
                await CreateContextAsync();

            var writer =
                CreateWriter(database);

            var fiftieth =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest(
                        project,
                        "Configuration 50"));

            Assert.True(fiftieth.IsSuccess);

            var rejected =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest(
                        project,
                        "Configuration 51"));

            AssertFailure(
                rejected,
                ResearchRunConfigurationCommandStatus
                    .LimitExceeded);

            // Duplicate names are still identified
            // when the collection has reached capacity.

            var duplicate =
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest(
                        project,
                        "configuration 50"));

            AssertFailure(
                duplicate,
                ResearchRunConfigurationCommandStatus
                    .NameConflict);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 50);
        });
    }

    // ---------------------------------------------------
    // Atomic persistence and context cleanup
    // ---------------------------------------------------

    [Fact]
    public Task FailureAfterInsertRollsBackConfiguration()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Configuration Rollback Research");

            var interceptor =
                new FailAfterInsertInterceptor();

            await using (var database =
                await CreateContextAsync(
                    interceptor))
            {
                var writer =
                    CreateWriter(database);

                var exception =
                    await Assert.ThrowsAsync<
                        InvalidOperationException>(
                            () => writer.CreateOwnedAsync(
                                fixture.OwnerId,
                                project.Id,
                                CreateRequest(project)));

                Assert.Equal(
                    FailureMessage,
                    exception.Message);

                Assert.True(
                    interceptor.InsertObserved);

                Assert.Null(
                    database.Database.CurrentTransaction);

                Assert.Empty(
                    database.ChangeTracker
                        .Entries<RunConfiguration>());
            }

            // The insert was executed, but the
            // transaction never committed.

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 0);

            // The failed configuration must not reserve
            // its normalized name or consume capacity.

            await using var retryDatabase =
                await CreateContextAsync();

            var retryWriter =
                CreateWriter(retryDatabase);

            var retry =
                await retryWriter.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest(project));

            Assert.True(retry.IsSuccess);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 1);
        });
    }

    // ---------------------------------------------------
    // Owner validation, cancellation and context guards
    // ---------------------------------------------------

    [Fact]
    public Task WriterRejectsInvalidOwnerCancellationAndNestedTransaction()
    {
        return WithFixtureAsync(async fixture =>
        {
            var project =
                await SeedProjectAsync(
                    fixture.OwnerId,
                    "Configuration Context Validation");

            await using var database =
                await CreateContextAsync();

            var writer =
                CreateWriter(database);

            var request =
                CreateRequest(project);

            await Assert.ThrowsAsync<ArgumentException>(
                () => writer.CreateOwnedAsync(
                    Guid.Empty,
                    project.Id,
                    request));

            using var cancellation =
                new CancellationTokenSource();

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<
                OperationCanceledException>(
                    () => writer.CreateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        request,
                        cancellation.Token));

            await using (var transaction =
                await database.Database
                    .BeginTransactionAsync())
            {
                await Assert.ThrowsAsync<
                    InvalidOperationException>(
                        () => writer.CreateOwnedAsync(
                            fixture.OwnerId,
                            project.Id,
                            request));

                await transaction.RollbackAsync();
            }

            var pendingProject =
                ResearchProject.Create(
                    fixture.OwnerId,
                    "Unrelated Pending Project",
                    ResearchProjectTemplate.Blank,
                    DateTime.UtcNow);

            database.ResearchProjects.Add(
                pendingProject);

            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => writer.CreateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        request));

            // Rejected commands must not commit
            // unrelated pending context changes.

            Assert.Equal(
                EntityState.Added,
                database.Entry(pendingProject).State);

            database.Entry(pendingProject).State =
                EntityState.Detached;

            Assert.Null(
                database.Database.CurrentTransaction);

            await AssertProjectUnchangedAsync(
                project,
                expectedConfigurations: 0);
        });
    }
}
