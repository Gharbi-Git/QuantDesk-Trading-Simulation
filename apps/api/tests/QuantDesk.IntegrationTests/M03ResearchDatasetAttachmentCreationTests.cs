
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Blueprints;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchDatasetAttachmentCreationTests
{
    private const string DatasetId = "equities-aapl";

    private const string DatasetVersion = "v2026-12-01";

    private const string Alias = "aapl_prices";

    private const string FailureMessage =
        "Injected dataset attachment persistence failure.";

    // ---------------------------------------------------
    // Controlled authorization infrastructure
    // ---------------------------------------------------

    private sealed class RecordingResolver(
        QuantDeskDbContext database,
        Func<
            ResearchDatasetAccessResolution,
            CancellationToken,
            Task<ResearchDatasetAccessResolution?>> resolve)
        : IResearchDatasetAccessResolver
    {
        public int Calls { get; private set; }

        public ResearchDatasetAccessResolution? LastRequest
        {
            get;
            private set;
        }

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

            // Authorization must not hold the
            // attachment mutation transaction open.

            Assert.Null(
                database.Database.CurrentTransaction);

            Assert.False(
                database.ChangeTracker.HasChanges());

            Calls++;

            LastRequest =
                new ResearchDatasetAccessResolution(
                    ownerUserId,
                    projectId,
                    datasetId,
                    datasetVersion,
                    format);

            return resolve(
                LastRequest,
                cancellationToken);
        }
    }

    private sealed class FailAfterInsertInterceptor
        : SaveChangesInterceptor
    {
        private bool _inserting;

        public bool InsertObserved { get; private set; }

        public override ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            Assert.NotNull(eventData.Context);

            _inserting =
                eventData.Context!
                    .ChangeTracker
                    .Entries<DatasetAttachment>()
                    .Any(entry =>
                        entry.State == EntityState.Added);

            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (_inserting)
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

    // ---------------------------------------------------
    // Database and service helpers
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

    private static async Task<ResearchProjectSnapshot>
        SeedProjectAsync(
            Guid ownerUserId,
            string name = "Dataset Attachment Research",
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
            var service =
                new ResearchBlueprintProjectCreationService(
                    database,

                    new ResearchWorkspaceScaffoldGenerator(
                        new ResearchBlueprintCatalog()),

                    new ZipSourceArchiveWriter(),

                    TimeProvider.System);

            var result =
                await service.CreateOwnedAsync(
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

        return ResearchProjectSnapshot
            .FromProject(persisted);
    }

    private static CreateResearchDatasetAttachmentRequest
        CreateRequest(
            string alias = Alias,
            DatasetFormat format = DatasetFormat.Csv)
    {
        return new CreateResearchDatasetAttachmentRequest(
            DatasetId,
            DatasetVersion,
            alias,
            format);
    }

    private static RecordingResolver CreateAllowedResolver(
        QuantDeskDbContext database,
        Guid ownerUserId,
        Guid projectId)
    {
        // Authorize only the explicit test dataset,
        // version, owner and project.

        return new RecordingResolver(
            database,

            (request, _) =>
            {
                var allowed =
                    request.OwnerUserId == ownerUserId &&
                    request.ProjectId == projectId &&
                    request.DatasetId == DatasetId &&
                    request.DatasetVersion == DatasetVersion &&
                    request.Format is
                        DatasetFormat.Csv or
                        DatasetFormat.Parquet;

                return Task.FromResult<
                    ResearchDatasetAccessResolution?>(
                        allowed ? request : null);
            });
    }

    private static ResearchDatasetAttachmentWriter CreateWriter(
        QuantDeskDbContext database,
        IResearchDatasetAccessResolver resolver)
    {
        return new ResearchDatasetAttachmentWriter(
            database,
            resolver,
            TimeProvider.System);
    }

    private static ResearchDatasetAttachmentSnapshot AssertSuccess(
        ResearchDatasetAttachmentCommandResult result)
    {
        Assert.True(result.IsSuccess);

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

    private static void AssertContextClean(
        QuantDeskDbContext database)
    {
        Assert.Null(
            database.Database.CurrentTransaction);

        Assert.Empty(
            database.ChangeTracker
                .Entries<DatasetAttachment>());
    }

    private static async Task AssertProjectUnchangedAsync(
        ResearchProjectSnapshot original,
        int expectedAttachments)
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
            expectedAttachments,
            await database.DatasetAttachments
                .CountAsync(attachment =>
                    attachment.ProjectId == original.Id));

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
            await database.RunConfigurations
                .CountAsync(configuration =>
                    configuration.ProjectId == original.Id));
    }

    // ---------------------------------------------------
    // Successful authorized attachment creation
    // ---------------------------------------------------

    [Theory]
    [InlineData(false, DatasetFormat.Csv, "aapl_prices.csv")]
    [InlineData(false, DatasetFormat.Parquet, "aapl_prices.parquet")]
    [InlineData(true, DatasetFormat.Csv, "aapl_prices.csv")]
    [InlineData(true, DatasetFormat.Parquet, "aapl_prices.parquet")]
    public async Task AuthorizedCreationPersistsExactDatasetReference(
        bool legacy,
        DatasetFormat format,
        string expectedFileName)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(
                fixture.OwnerId,
                legacy: legacy);

        await using var database =
            await CreateContextAsync();

        var resolver =
            CreateAllowedResolver(
                database,
                fixture.OwnerId,
                project.Id);

        var writer =
            CreateWriter(database, resolver);

        var created =
            AssertSuccess(
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest(format: format)));

        Assert.NotEqual(Guid.Empty, created.Id);

        Assert.Equal(project.Id, created.ProjectId);
        Assert.Equal(DatasetId, created.DatasetId);
        Assert.Equal(DatasetVersion, created.DatasetVersion);
        Assert.Equal(Alias, created.Alias);
        Assert.Equal(format, created.Format);
        Assert.Equal(expectedFileName, created.LogicalFileName);

        Assert.Equal(
            DateTimeKind.Utc,
            created.CreatedAtUtc.Kind);

        Assert.Equal(
            0L,
            created.CreatedAtUtc.Ticks % 10);

        Assert.True(
            created.CreatedAtUtc >= project.UpdatedAtUtc);

        Assert.Equal(1, resolver.Calls);

        Assert.Equal(
            new ResearchDatasetAccessResolution(
                fixture.OwnerId,
                project.Id,
                DatasetId,
                DatasetVersion,
                format),
            resolver.LastRequest);

        AssertContextClean(database);

        // Independently retrieve the committed record
        // through the production read component.

        await using var verification =
            await CreateContextAsync();

        var reader =
            new ResearchDatasetAttachmentReader(
                verification);

        var loaded =
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                created.Id);

        Assert.Equal(created, loaded);

        var list =
            await reader.ListOwnedAsync(
                fixture.OwnerId,
                project.Id);

        Assert.NotNull(list);

        Assert.Equal(
            created,
            Assert.Single(list!.Items));

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 1);
    }

    // ---------------------------------------------------
    // Missing authorization and fail-closed resolver
    // ---------------------------------------------------

    [Fact]
    public async Task UnavailableAuthorizationNeverCreatesAttachment()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var deniedResolver =
            new RecordingResolver(
                database,
                (_, _) =>
                    Task.FromResult<
                        ResearchDatasetAccessResolution?>(null));

        var denied =
            await CreateWriter(
                    database,
                    deniedResolver)
                .CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest());

        AssertFailure(
            denied,
            ResearchDatasetAttachmentCommandStatus
                .DatasetUnavailable);

        Assert.Equal(1, deniedResolver.Calls);

        // Verify the real fail-closed implementation.

        var unavailableResolver =
            new UnavailableResearchDatasetAccessResolver();

        var unavailable =
            await CreateWriter(
                    database,
                    unavailableResolver)
                .CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest());

        AssertFailure(
            unavailable,
            ResearchDatasetAttachmentCommandStatus
                .DatasetUnavailable);

        using var cancellation =
            new CancellationTokenSource();

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                async () =>
                {
                    await unavailableResolver
                        .ResolveAuthorizedAsync(
                            fixture.OwnerId,
                            project.Id,
                            DatasetId,
                            DatasetVersion,
                            DatasetFormat.Csv,
                            cancellation.Token);
                });

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0);
    }

    // ---------------------------------------------------
    // Authorization scope substitution protection
    // ---------------------------------------------------

    [Theory]
    [InlineData("owner")]
    [InlineData("project")]
    [InlineData("dataset")]
    [InlineData("version")]
    [InlineData("format")]
    [InlineData("case")]
    public async Task MismatchedAuthorizationScopeIsRejected(
        string mutation)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var resolver =
            new RecordingResolver(
                database,

                (request, _) =>
                {
                    var mismatched =
                        mutation switch
                        {
                            "owner" => request with
                            {
                                OwnerUserId = fixture.OtherOwnerId
                            },

                            "project" => request with
                            {
                                ProjectId = Guid.NewGuid()
                            },

                            "dataset" => request with
                            {
                                DatasetId = "equities-msft"
                            },

                            "version" => request with
                            {
                                DatasetVersion = "v2026-12-02"
                            },

                            "format" => request with
                            {
                                Format = DatasetFormat.Parquet
                            },

                            "case" => request with
                            {
                                DatasetId = "EQUITIES-AAPL"
                            },

                            _ => throw new ArgumentOutOfRangeException(
                                nameof(mutation))
                        };

                    return Task.FromResult<
                        ResearchDatasetAccessResolution?>(
                            mismatched);
                });

        var result =
            await CreateWriter(database, resolver)
                .CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest());

        AssertFailure(
            result,
            ResearchDatasetAttachmentCommandStatus
                .DatasetUnavailable);

        Assert.Equal(1, resolver.Calls);

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0);
    }

    // ---------------------------------------------------
    // Domain validation before authorization
    // ---------------------------------------------------

    [Fact]
    public async Task InvalidReferencesNeverReachAuthorizationProvider()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var resolver =
            CreateAllowedResolver(
                database,
                fixture.OwnerId,
                project.Id);

        var writer =
            CreateWriter(database, resolver);

        var valid = CreateRequest();

        CreateResearchDatasetAttachmentRequest?[]
            invalidRequests =
            [
                null,

                valid with { DatasetId = null },

                valid with { DatasetId = " " },

                valid with
                {
                    DatasetId = "https://example.com/prices.csv"
                },

                valid with
                {
                    DatasetVersion = null
                },

                valid with
                {
                    DatasetVersion = "latest"
                },

                valid with { Alias = null },

                valid with { Alias = "../prices" },

                valid with { Alias = "aapl.csv" },

                valid with { Alias = "AAPL_PRICES" },

                valid with { Alias = new string('x', 65) },

                valid with { Format = (DatasetFormat)999 }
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
                ResearchDatasetAttachmentCommandStatus
                    .InvalidInput);

            AssertContextClean(database);
        }

        AssertFailure(
            await writer.CreateOwnedAsync(
                fixture.OwnerId,
                Guid.Empty,
                valid),

            ResearchDatasetAttachmentCommandStatus
                .InvalidInput);

        Assert.Equal(0, resolver.Calls);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0);
    }

    // ---------------------------------------------------
    // Ownership before authorization
    // ---------------------------------------------------

    [Fact]
    public async Task InaccessibleProjectsNeverReachAuthorizationProvider()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var resolver =
            CreateAllowedResolver(
                database,
                fixture.OwnerId,
                project.Id);

        var writer =
            CreateWriter(database, resolver);

        AssertFailure(
            await writer.CreateOwnedAsync(
                fixture.OtherOwnerId,
                project.Id,
                CreateRequest()),

            ResearchDatasetAttachmentCommandStatus
                .ProjectNotFound);

        AssertFailure(
            await writer.CreateOwnedAsync(
                fixture.OwnerId,
                Guid.NewGuid(),
                CreateRequest()),

            ResearchDatasetAttachmentCommandStatus
                .ProjectNotFound);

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

        AssertFailure(
            await writer.CreateOwnedAsync(
                fixture.OwnerId,
                project.Id,
                CreateRequest()),

            ResearchDatasetAttachmentCommandStatus
                .ProjectNotFound);

        Assert.Equal(0, resolver.Calls);

        Assert.Equal(
            0,
            await database.DatasetAttachments
                .CountAsync(attachment =>
                    attachment.ProjectId == project.Id));

        AssertContextClean(database);
    }

    // ---------------------------------------------------
    // Project deletion during dataset authorization
    // ---------------------------------------------------

    [Fact]
    public async Task ProjectStateIsRevalidatedAfterAuthorization()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var resolver =
            new RecordingResolver(
                database,

                async (request, cancellationToken) =>
                {
                    // Simulate a project being deleted
                    // while authorization is in progress.

                    await using var deletionDatabase =
                        await CreateContextAsync();

                    var service =
                        new ResearchProjectService(
                            deletionDatabase,
                            TimeProvider.System);

                    var deletion =
                        await service.DeleteOwnedAsync(
                            fixture.OwnerId,
                            project.Id,
                            new DeleteResearchProjectRequest(
                                project.Version),
                            cancellationToken);

                    Assert.True(deletion.IsSuccess);

                    // Authorization succeeds, but
                    // the project is no longer active.

                    return request;
                });

        using var timeout =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(30));

        var result =
            await CreateWriter(database, resolver)
                .CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest(),
                    timeout.Token);

        AssertFailure(
            result,
            ResearchDatasetAttachmentCommandStatus
                .ProjectNotFound);

        Assert.Equal(1, resolver.Calls);

        AssertContextClean(database);

        await using var verification =
            await CreateContextAsync();

        var deleted =
            await verification.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == project.Id);

        Assert.True(deleted.IsDeleted);

        Assert.Equal(
            project.Version + 1,
            deleted.Version);

        Assert.Equal(
            project.CurrentRevisionId,
            deleted.CurrentRevisionId);

        Assert.Equal(
            0,
            await verification.DatasetAttachments
                .CountAsync(attachment =>
                    attachment.ProjectId == project.Id));
    }

    // ---------------------------------------------------
    // Alias uniqueness and independent project scope
    // ---------------------------------------------------

    [Fact]
    public async Task AliasesAreUniqueAcrossFormatsWithinProject()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var first =
            await SeedProjectAsync(
                fixture.OwnerId,
                "First Dataset Project");

        var second =
            await SeedProjectAsync(
                fixture.OwnerId,
                "Second Dataset Project");

        await using var database =
            await CreateContextAsync();

        var firstResolver =
            CreateAllowedResolver(
                database,
                fixture.OwnerId,
                first.Id);

        var writer =
            CreateWriter(database, firstResolver);

        var csv =
            AssertSuccess(
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    first.Id,
                    CreateRequest()));

        // A different format must not bypass
        // the existing alias uniqueness invariant.

        AssertFailure(
            await writer.CreateOwnedAsync(
                fixture.OwnerId,
                first.Id,
                CreateRequest(
                    format: DatasetFormat.Parquet)),

            ResearchDatasetAttachmentCommandStatus
                .AliasConflict);

        var parquet =
            AssertSuccess(
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    first.Id,
                    CreateRequest(
                        "aapl_parquet",
                        DatasetFormat.Parquet)));

        Assert.NotEqual(csv.Id, parquet.Id);

        Assert.Equal(
            csv.DatasetId,
            parquet.DatasetId);

        Assert.Equal(
            csv.DatasetVersion,
            parquet.DatasetVersion);

        // The same alias is available in another project.

        var secondWriter =
            CreateWriter(
                database,
                CreateAllowedResolver(
                    database,
                    fixture.OwnerId,
                    second.Id));

        var independent =
            AssertSuccess(
                await secondWriter.CreateOwnedAsync(
                    fixture.OwnerId,
                    second.Id,
                    CreateRequest()));

        Assert.Equal(csv.Alias, independent.Alias);

        Assert.NotEqual(csv.Id, independent.Id);

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            first,
            expectedAttachments: 2);

        await AssertProjectUnchangedAsync(
            second,
            expectedAttachments: 1);
    }

    // ---------------------------------------------------
    // Maximum attachment collection capacity
    // ---------------------------------------------------

    [Fact]
    public async Task CreationEnforcesThirtyTwoAttachmentLimit()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        // Prepare exactly 31 domain-valid test records.

        await using (var seed =
            await CreateContextAsync())
        {
            var domainProject =
                await seed.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.Id == project.Id);

            for (var index = 1; index <= 31; index++)
            {
                var timestamp =
                    DateTime.UtcNow;

                if (timestamp < domainProject.UpdatedAtUtc)
                {
                    timestamp = domainProject.UpdatedAtUtc;
                }

                seed.DatasetAttachments.Add(
                    DatasetAttachment.Create(
                        domainProject,
                        DatasetId,
                        DatasetVersion,
                        $"prices_{index:D2}",
                        DatasetFormat.Csv,
                        timestamp));
            }

            await seed.SaveChangesAsync();
        }

        await using var database =
            await CreateContextAsync();

        var writer =
            CreateWriter(
                database,

                CreateAllowedResolver(
                    database,
                    fixture.OwnerId,
                    project.Id));

        var last =
            AssertSuccess(
                await writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    CreateRequest("prices_32")));

        Assert.Equal(
            "prices_32.csv",
            last.LogicalFileName);

        AssertFailure(
            await writer.CreateOwnedAsync(
                fixture.OwnerId,
                project.Id,
                CreateRequest("prices_33")),

            ResearchDatasetAttachmentCommandStatus
                .LimitExceeded);

        AssertFailure(
            await writer.CreateOwnedAsync(
                fixture.OwnerId,
                project.Id,
                CreateRequest(
                    "prices_32",
                    DatasetFormat.Parquet)),

            ResearchDatasetAttachmentCommandStatus
                .AliasConflict);

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 32);
    }

    // ---------------------------------------------------
    // Transaction rollback after actual persistence
    // ---------------------------------------------------

    [Fact]
    public async Task FailureAfterInsertRollsBackAttachment()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        var interceptor =
            new FailAfterInsertInterceptor();

        await using (var database =
            await CreateContextAsync(interceptor))
        {
            var writer =
                CreateWriter(
                    database,

                    CreateAllowedResolver(
                        database,
                        fixture.OwnerId,
                        project.Id));

            var exception =
                await Assert.ThrowsAsync<
                    InvalidOperationException>(
                        () => writer.CreateOwnedAsync(
                            fixture.OwnerId,
                            project.Id,
                            CreateRequest()));

            Assert.Equal(
                FailureMessage,
                exception.Message);

            Assert.True(interceptor.InsertObserved);

            AssertContextClean(database);
        }

        // The SQL insert occurred, but the
        // transaction did not commit.

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0);

        // A later request may reuse the same alias.

        await using var retryDatabase =
            await CreateContextAsync();

        var retryWriter =
            CreateWriter(
                retryDatabase,

                CreateAllowedResolver(
                    retryDatabase,
                    fixture.OwnerId,
                    project.Id));

        AssertSuccess(
            await retryWriter.CreateOwnedAsync(
                fixture.OwnerId,
                project.Id,
                CreateRequest()));

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 1);
    }

    // ---------------------------------------------------
    // Authorization failure and cancellation
    // ---------------------------------------------------

    [Fact]
    public async Task ResolverFailuresAndCancellationDoNotPersistAttachments()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var expected =
            new InvalidOperationException(
                "Dataset authorization provider unavailable.");

        var failingResolver =
            new RecordingResolver(
                database,

                (_, _) =>
                    Task.FromException<
                        ResearchDatasetAccessResolution?>(
                            expected));

        var observed =
            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => CreateWriter(
                            database,
                            failingResolver)
                        .CreateOwnedAsync(
                            fixture.OwnerId,
                            project.Id,
                            CreateRequest()));

        Assert.Same(expected, observed);

        Assert.Equal(1, failingResolver.Calls);

        AssertContextClean(database);

        using var cancellation =
            new CancellationTokenSource();

        var cancellingResolver =
            new RecordingResolver(
                database,

                (request, _) =>
                {
                    cancellation.Cancel();

                    // Deliberately return a successful
                    // resolution despite cancellation.
                    //
                    // The writer must still stop.

                    return Task.FromResult<
                        ResearchDatasetAccessResolution?>(
                            request);
                });

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => CreateWriter(
                        database,
                        cancellingResolver)
                    .CreateOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        CreateRequest(),
                        cancellation.Token));

        Assert.Equal(1, cancellingResolver.Calls);

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0);
    }

    // ---------------------------------------------------
    // Owner, transaction and context guards
    // ---------------------------------------------------

    [Fact]
    public async Task WriterRejectsInvalidOwnerAndMutationContext()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var resolver =
            CreateAllowedResolver(
                database,
                fixture.OwnerId,
                project.Id);

        var writer =
            CreateWriter(database, resolver);

        var request = CreateRequest();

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
            await database.Database.BeginTransactionAsync())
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

        database.ResearchProjects.Add(pendingProject);

        await Assert.ThrowsAsync<
            InvalidOperationException>(
                () => writer.CreateOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    request));

        // Unrelated changes must not be committed.

        Assert.Equal(
            EntityState.Added,
            database.Entry(pendingProject).State);

        database.Entry(pendingProject).State =
            EntityState.Detached;

        Assert.Equal(0, resolver.Calls);

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0);
    }
}
