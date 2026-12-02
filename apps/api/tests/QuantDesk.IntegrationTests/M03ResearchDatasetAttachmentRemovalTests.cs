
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

public sealed class M03ResearchDatasetAttachmentRemovalTests
{
    private const string DatasetId = "equities-aapl";

    private const string DatasetVersion = "v2026-12-01";

    private const string EntryPointId = "dataset-research-main";

    private const string FailureMessage =
        "Injected attachment deletion failure.";

    // ---------------------------------------------------
    // Controlled authorization implementations
    // ---------------------------------------------------

    private sealed class AllowedResolver(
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

    private sealed class RejectResolverCalls
        : IResearchDatasetAccessResolver
    {
        public int Calls { get; private set; }

        public Task<ResearchDatasetAccessResolution?>
            ResolveAuthorizedAsync(
                Guid ownerUserId,
                Guid projectId,
                string datasetId,
                string datasetVersion,
                DatasetFormat format,
                CancellationToken cancellationToken = default)
        {
            Calls++;

            throw new InvalidOperationException(
                "Attachment reads and deletion must not contact the dataset resolver.");
        }
    }

    // ---------------------------------------------------
    // Transaction rollback infrastructure
    // ---------------------------------------------------

    private sealed class FailAfterDeleteInterceptor
        : SaveChangesInterceptor
    {
        private bool _deleting;

        public bool DeleteObserved { get; private set; }

        public override ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            Assert.NotNull(eventData.Context);

            _deleting =
                eventData.Context!
                    .ChangeTracker
                    .Entries<DatasetAttachment>()
                    .Any(entry =>
                        entry.State == EntityState.Deleted);

            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (_deleting)
            {
                Assert.NotNull(
                    eventData.Context?
                        .Database.CurrentTransaction);

                Assert.True(result > 0);

                DeleteObserved = true;

                throw new InvalidOperationException(
                    FailureMessage);
            }

            return ValueTask.FromResult(result);
        }
    }

    // ---------------------------------------------------
    // Database and application service helpers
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

    private static IResearchDatasetAttachmentService
        CreateService(
            QuantDeskDbContext database,
            IResearchDatasetAccessResolver resolver)
    {
        return new ResearchDatasetAttachmentService(
            new ResearchDatasetAttachmentReader(database),

            new ResearchDatasetAttachmentWriter(
                database,
                resolver,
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

    private static async Task<ResearchProjectSnapshot>
        SeedProjectAsync(
            Guid ownerUserId,
            string name = "Dataset Removal Research",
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

            var created =
                await service.CreateOwnedAsync(
                    ownerUserId,
                    new CreateResearchBlueprintProjectRequest(
                        name,
                        "blank",
                        "1.0"));

            Assert.True(created.IsSuccess);
        }

        var persisted =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.OwnerUserId == ownerUserId &&
                    candidate.Name == name);

        return ResearchProjectSnapshot
            .FromProject(persisted);
    }

    private static async Task<ResearchDatasetAttachmentSnapshot>
        AttachAsync(
            IResearchDatasetAttachmentService service,
            Guid ownerUserId,
            Guid projectId,
            string alias = "aapl_prices",
            DatasetFormat format = DatasetFormat.Csv)
    {
        var result =
            await service.CreateOwnedAsync(
                ownerUserId,
                projectId,
                new CreateResearchDatasetAttachmentRequest(
                    DatasetId,
                    DatasetVersion,
                    alias,
                    format));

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
        int expectedAttachments,
        int expectedConfigurations = 0)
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
            expectedConfigurations,

            await database.RunConfigurations
                .CountAsync(configuration =>
                    configuration.ProjectId == original.Id));
    }

    // ---------------------------------------------------
    // Deletion without contacting Market Data
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovalPreservesOtherAttachmentsAndRequiresNoAuthorization(
        bool legacy)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(
                fixture.OwnerId,
                legacy: legacy);

        await using var database =
            await CreateContextAsync();

        var creationService =
            CreateService(
                database,
                new AllowedResolver(
                    fixture.OwnerId,
                    project.Id));

        var original =
            await AttachAsync(
                creationService,
                fixture.OwnerId,
                project.Id);

        var retained =
            await AttachAsync(
                creationService,
                fixture.OwnerId,
                project.Id,
                "aapl_parquet",
                DatasetFormat.Parquet);

        // Simulate a completely unavailable resolver.
        //
        // Any resolver invocation will fail the test.

        var resolver =
            new RejectResolverCalls();

        var service =
            CreateService(database, resolver);

        var before =
            await service.ListOwnedAsync(
                fixture.OwnerId,
                project.Id);

        Assert.NotNull(before);

        Assert.Equal(2, before!.Items.Count);

        // Deliberately track the target attachment.
        // Deletion must retrieve fresh committed state
        // instead of reusing this tracked entity.

        var previouslyTracked =
            await database.DatasetAttachments
                .SingleAsync(candidate =>
                    candidate.Id == original.Id);

        var removed =
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                project.Id,
                original.Id);

        Assert.True(removed.IsSuccess);

        Assert.Equal(
            original,
            removed.Attachment);

        Assert.Equal(
            EntityState.Detached,
            database.Entry(previouslyTracked).State);

        Assert.Null(
            await service.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                original.Id));

        Assert.Equal(
            retained,

            await service.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                retained.Id));

        var after =
            await service.ListOwnedAsync(
                fixture.OwnerId,
                project.Id);

        Assert.NotNull(after);

        Assert.Equal(
            retained,
            Assert.Single(after!.Items));

        // Repeated deletion returns a missing record,
        // rather than deleting another attachment.

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                project.Id,
                original.Id),

            ResearchDatasetAttachmentCommandStatus
                .AttachmentNotFound);

        Assert.Equal(0, resolver.Calls);

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 1);

        // The deleted alias is available for reuse.
        // A new attachment receives a new identity.

        var replacement =
            await AttachAsync(
                creationService,
                fixture.OwnerId,
                project.Id,
                original.Alias,
                DatasetFormat.Parquet);

        Assert.NotEqual(
            original.Id,
            replacement.Id);

        Assert.Equal(
            original.Alias,
            replacement.Alias);

        Assert.Equal(
            "aapl_prices.parquet",
            replacement.LogicalFileName);

        // An old DELETE request must not remove
        // the new attachment reusing its alias.

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                project.Id,
                original.Id),

            ResearchDatasetAttachmentCommandStatus
                .AttachmentNotFound);

        Assert.Equal(
            replacement,

            await service.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                replacement.Id));

        Assert.Equal(0, resolver.Calls);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 2);
    }

    // ---------------------------------------------------
    // Ownership, project scope and soft deletion
    // ---------------------------------------------------

    [Fact]
    public async Task RemovalRequiresAnActiveOwnedProject()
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

        var foreign =
            await SeedProjectAsync(
                fixture.OtherOwnerId,
                "Foreign Dataset Project");

        await using var database =
            await CreateContextAsync();

        var original =
            await AttachAsync(
                CreateService(
                    database,
                    new AllowedResolver(
                        fixture.OwnerId,
                        first.Id)),
                fixture.OwnerId,
                first.Id);

        var foreignAttachment =
            await AttachAsync(
                CreateService(
                    database,
                    new AllowedResolver(
                        fixture.OtherOwnerId,
                        foreign.Id)),
                fixture.OtherOwnerId,
                foreign.Id);

        var resolver =
            new RejectResolverCalls();

        var service =
            CreateService(database, resolver);

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OtherOwnerId,
                first.Id,
                original.Id),

            ResearchDatasetAttachmentCommandStatus
                .ProjectNotFound);

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                foreign.Id,
                foreignAttachment.Id),

            ResearchDatasetAttachmentCommandStatus
                .ProjectNotFound);

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                Guid.NewGuid(),
                original.Id),

            ResearchDatasetAttachmentCommandStatus
                .ProjectNotFound);

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                second.Id,
                original.Id),

            ResearchDatasetAttachmentCommandStatus
                .AttachmentNotFound);

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                first.Id,
                foreignAttachment.Id),

            ResearchDatasetAttachmentCommandStatus
                .AttachmentNotFound);

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                first.Id,
                Guid.NewGuid()),

            ResearchDatasetAttachmentCommandStatus
                .AttachmentNotFound);

        Assert.Equal(
            original,

            await service.GetOwnedAsync(
                fixture.OwnerId,
                first.Id,
                original.Id));

        // Soft-delete the parent project.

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

            Assert.True(deletion.IsSuccess);
        }

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                first.Id,
                original.Id),

            ResearchDatasetAttachmentCommandStatus
                .ProjectNotFound);

        Assert.Null(
            await service.ListOwnedAsync(
                fixture.OwnerId,
                first.Id));

        // Soft deletion preserves the underlying
        // attachment record.

        var persisted =
            await database.DatasetAttachments
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == original.Id);

        Assert.Equal(
            original,

            ResearchDatasetAttachmentSnapshot
                .FromAttachment(persisted));

        Assert.Equal(0, resolver.Calls);

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            second,
            expectedAttachments: 0);

        await AssertProjectUnchangedAsync(
            foreign,
            expectedAttachments: 1);
    }

    // ---------------------------------------------------
    // Capacity recovery
    // ---------------------------------------------------

    [Fact]
    public async Task RemovalReleasesAttachmentCapacity()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var service =
            CreateService(
                database,
                new AllowedResolver(
                    fixture.OwnerId,
                    project.Id));

        ResearchDatasetAttachmentSnapshot? first = null;

        for (var index = 1; index <= 32; index++)
        {
            var created =
                await AttachAsync(
                    service,
                    fixture.OwnerId,
                    project.Id,
                    $"prices_{index:D2}");

            first ??= created;
        }

        Assert.NotNull(first);

        var request =
            new CreateResearchDatasetAttachmentRequest(
                DatasetId,
                DatasetVersion,
                "replacement_prices",
                DatasetFormat.Csv);

        AssertFailure(
            await service.CreateOwnedAsync(
                fixture.OwnerId,
                project.Id,
                request),

            ResearchDatasetAttachmentCommandStatus
                .LimitExceeded);

        var deleted =
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                project.Id,
                first!.Id);

        Assert.True(deleted.IsSuccess);

        Assert.Equal(first, deleted.Attachment);

        var reduced =
            await service.ListOwnedAsync(
                fixture.OwnerId,
                project.Id);

        Assert.NotNull(reduced);

        Assert.Equal(31, reduced!.Items.Count);

        var replacement =
            await service.CreateOwnedAsync(
                fixture.OwnerId,
                project.Id,
                request);

        Assert.True(replacement.IsSuccess);

        Assert.NotNull(replacement.Attachment);

        Assert.NotEqual(
            first.Id,
            replacement.Attachment!.Id);

        var full =
            await service.ListOwnedAsync(
                fixture.OwnerId,
                project.Id);

        Assert.NotNull(full);

        Assert.Equal(32, full!.Items.Count);

        Assert.Equal(
            32,
            full.Items
                .Select(item => item.Id)
                .Distinct()
                .Count());

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 32);
    }

    // ---------------------------------------------------
    // Preservation of workspace and run configurations
    // ---------------------------------------------------

    [Fact]
    public async Task AttachmentRemovalDoesNotModifySourceOrRunConfigurations()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var initial =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var workspaceService =
            CreateWorkspaceService(database);

        const string source =
            "# Research input data\r\n"
            + "import pandas as pd\r\n"
            + "data = pd.read_csv('/datasets/aapl_prices.csv')\r\n";

        var workspace =
            WorkspaceSnapshot.Create(
                new[]
                {
                    WorkspaceNode.CreateFile(
                        EntryPointId,
                        null,
                        "main.py",
                        source)
                });

        var saved =
            await workspaceService.SaveOwnedAsync(
                fixture.OwnerId,
                initial.Id,
                new SaveResearchWorkspaceRequest(
                    initial.CurrentRevisionId,
                    workspace));

        Assert.True(saved.IsSuccess);

        Assert.NotNull(saved.Receipt);

        var project =
            saved.Receipt!.Project;

        var configurationService =
            new ResearchRunConfigurationService(
                new ResearchRunConfigurationReader(
                    database,
                    workspaceService),

                new ResearchRunConfigurationWriter(
                    database,
                    workspaceService,
                    TimeProvider.System));

        var configured =
            await configurationService.CreateOwnedAsync(
                fixture.OwnerId,
                project.Id,
                new CreateResearchRunConfigurationRequest(
                    "Equity Research",
                    EntryPointId,
                    ResearchExecutionMode.Research,
                    project.CurrentRevisionId!.Value,
                    "python-default",
                    "cpu-small",
                    "{\"seed\":42}"));

        Assert.True(configured.IsSuccess);

        Assert.NotNull(configured.Configuration);

        var configuration =
            configured.Configuration!;

        var attachmentService =
            CreateService(
                database,
                new AllowedResolver(
                    fixture.OwnerId,
                    project.Id));

        var attachment =
            await AttachAsync(
                attachmentService,
                fixture.OwnerId,
                project.Id);

        var removed =
            await attachmentService.DeleteOwnedAsync(
                fixture.OwnerId,
                project.Id,
                attachment.Id);

        Assert.True(removed.IsSuccess);

        // Verify all persisted state using
        // an independent database context.

        await using var verification =
            await CreateContextAsync();

        var verificationWorkspaceService =
            CreateWorkspaceService(verification);

        var loaded =
            await verificationWorkspaceService
                .LoadOwnedAsync(
                    fixture.OwnerId,
                    project.Id);

        Assert.NotNull(loaded);

        Assert.Equal(project, loaded!.Project);

        Assert.Equal(
            saved.Receipt.Revision,
            loaded.Revision);

        Assert.Equal(
            source,
            Assert.Single(loaded.Workspace.Nodes)
                .Content);

        var reader =
            new ResearchRunConfigurationReader(
                verification,
                verificationWorkspaceService);

        var retained =
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                configuration.Id);

        Assert.NotNull(retained);

        Assert.Equal(
            configuration,
            retained!.Configuration);

        Assert.True(
            retained.EntryPoint.IsAvailable);

        Assert.Equal(
            "main.py",
            retained.EntryPoint.Path);

        Assert.Equal(
            project.CurrentRevisionId,
            retained.WorkspaceRevisionId);

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0,
            expectedConfigurations: 1);
    }

    // ---------------------------------------------------
    // Rollback after an actual SQL DELETE
    // ---------------------------------------------------

    [Fact]
    public async Task FailedDeletionRollsBackAttachmentRemoval()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        ResearchDatasetAttachmentSnapshot original;

        await using (var seed =
            await CreateContextAsync())
        {
            original =
                await AttachAsync(
                    CreateService(
                        seed,
                        new AllowedResolver(
                            fixture.OwnerId,
                            project.Id)),
                    fixture.OwnerId,
                    project.Id);
        }

        var interceptor =
            new FailAfterDeleteInterceptor();

        var resolver =
            new RejectResolverCalls();

        await using (var database =
            await CreateContextAsync(interceptor))
        {
            var service =
                CreateService(database, resolver);

            var exception =
                await Assert.ThrowsAsync<
                    InvalidOperationException>(
                        () => service.DeleteOwnedAsync(
                            fixture.OwnerId,
                            project.Id,
                            original.Id));

            Assert.Equal(
                FailureMessage,
                exception.Message);

            Assert.True(interceptor.DeleteObserved);

            AssertContextClean(database);
        }

        // SQL deletion occurred, but the transaction
        // failed before committing.

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 1);

        await using var retryDatabase =
            await CreateContextAsync();

        var retryService =
            CreateService(retryDatabase, resolver);

        Assert.Equal(
            original,

            await retryService.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                original.Id));

        var retried =
            await retryService.DeleteOwnedAsync(
                fixture.OwnerId,
                project.Id,
                original.Id);

        Assert.True(retried.IsSuccess);

        Assert.Equal(
            original,
            retried.Attachment);

        Assert.Equal(0, resolver.Calls);

        AssertContextClean(retryDatabase);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0);
    }

    // ---------------------------------------------------
    // Identifier, cancellation and transaction guards
    // ---------------------------------------------------

    [Fact]
    public async Task RemovalRejectsInvalidMutationContexts()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(fixture.OwnerId);

        await using var database =
            await CreateContextAsync();

        var original =
            await AttachAsync(
                CreateService(
                    database,
                    new AllowedResolver(
                        fixture.OwnerId,
                        project.Id)),
                fixture.OwnerId,
                project.Id);

        var resolver =
            new RejectResolverCalls();

        var service =
            CreateService(database, resolver);

        await Assert.ThrowsAsync<ArgumentException>(
            () => service.DeleteOwnedAsync(
                Guid.Empty,
                project.Id,
                original.Id));

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                Guid.Empty,
                original.Id),

            ResearchDatasetAttachmentCommandStatus
                .InvalidInput);

        AssertFailure(
            await service.DeleteOwnedAsync(
                fixture.OwnerId,
                project.Id,
                Guid.Empty),

            ResearchDatasetAttachmentCommandStatus
                .InvalidInput);

        using var cancellation =
            new CancellationTokenSource();

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => service.DeleteOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    original.Id,
                    cancellation.Token));

        await using (var transaction =
            await database.Database.BeginTransactionAsync())
        {
            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => service.DeleteOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        original.Id));

            await transaction.RollbackAsync();
        }

        var pending =
            ResearchProject.Create(
                fixture.OwnerId,
                "Unrelated Pending Project",
                ResearchProjectTemplate.Blank,
                DateTime.UtcNow);

        database.ResearchProjects.Add(pending);

        await Assert.ThrowsAsync<
            InvalidOperationException>(
                () => service.DeleteOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    original.Id));

        Assert.Equal(
            EntityState.Added,
            database.Entry(pending).State);

        database.Entry(pending).State =
            EntityState.Detached;

        Assert.Equal(
            original,

            await service.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                original.Id));

        Assert.Equal(0, resolver.Calls);

        AssertContextClean(database);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 1);
    }
}
