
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

public sealed class M03ResearchDatasetAttachmentReadTests
{
    // ---------------------------------------------------
    // Test-only query observation and synchronization
    // ---------------------------------------------------

    private sealed class AttachmentReadInterceptor(
        bool pauseFirstAttachmentRead = false)
        : DbCommandInterceptor
    {
        private int _attachmentReads;

        public int AttachmentReads =>
            Volatile.Read(ref _attachmentReads);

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
            // Dataset attachment metadata must not
            // require workspace or configuration queries.

            Assert.False(
                command.CommandText.Contains(
                    "source_archives",
                    StringComparison.OrdinalIgnoreCase));

            Assert.False(
                command.CommandText.Contains(
                    "workspace_revisions",
                    StringComparison.OrdinalIgnoreCase));

            Assert.False(
                command.CommandText.Contains(
                    "run_configurations",
                    StringComparison.OrdinalIgnoreCase));

            if (command.CommandText.Contains(
                    "FROM dataset_attachments",
                    StringComparison.OrdinalIgnoreCase))
            {
                var count =
                    Interlocked.Increment(
                        ref _attachmentReads);

                if (pauseFirstAttachmentRead && count == 1)
                {
                    Assert.NotNull(
                        eventData.Context?
                            .Database.CurrentTransaction);

                    Reached.TrySetResult(true);

                    await Released.Task.WaitAsync(
                        TimeSpan.FromSeconds(40),
                        cancellationToken);
                }
            }

            return result;
        }
    }

    // ---------------------------------------------------
    // Database helpers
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

    private static DateTime GetUtcTimestamp()
    {
        var now = DateTime.UtcNow;

        return new DateTime(
            now.Ticks - now.Ticks % 10,
            DateTimeKind.Utc);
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
            var project =
                ResearchProject.Create(
                    ownerUserId,
                    name,
                    ResearchProjectTemplate.Blank,
                    GetUtcTimestamp());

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

        return ResearchProjectSnapshot.FromProject(
            persisted);
    }

    // Until Phase 4.8C implements authorized
    // creation, seed attachment metadata using
    // the existing domain entity.
    //
    // This is test infrastructure only.

    private static async Task<ResearchDatasetAttachmentSnapshot>
        SeedAttachmentAsync(
            Guid ownerUserId,
            Guid projectId,
            string datasetId,
            string datasetVersion,
            string alias,
            DatasetFormat format)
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

        var timestamp =
            GetUtcTimestamp();

        if (timestamp < project.UpdatedAtUtc)
        {
            timestamp = project.UpdatedAtUtc;
        }

        var attachment =
            DatasetAttachment.Create(
                project,
                datasetId,
                datasetVersion,
                alias,
                format,
                timestamp);

        database.DatasetAttachments.Add(
            attachment);

        await database.SaveChangesAsync();

        var persisted =
            await database.DatasetAttachments
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == attachment.Id);

        return ResearchDatasetAttachmentSnapshot
            .FromAttachment(persisted);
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
    // Empty attachment collections
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyAttachmentCollectionsAreReadable(
        bool legacy)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(
                fixture.OwnerId,
                "Empty Dataset Collection",
                legacy);

        var interceptor =
            new AttachmentReadInterceptor();

        await using var database =
            await CreateContextAsync(interceptor);

        var reader =
            new ResearchDatasetAttachmentReader(
                database);

        var list =
            await reader.ListOwnedAsync(
                fixture.OwnerId,
                project.Id);

        Assert.NotNull(list);

        Assert.Equal(
            project.Id,
            list!.ProjectId);

        Assert.Empty(list.Items);

        var missing =
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                Guid.NewGuid());

        Assert.Null(missing);

        Assert.Equal(
            2,
            interceptor.AttachmentReads);

        Assert.Empty(
            database.ChangeTracker.Entries());

        Assert.Null(
            database.Database.CurrentTransaction);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0);
    }

    // ---------------------------------------------------
    // Attachment metadata, ordering and independence
    // from workspace revision state
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListAndDetailPreserveExactDatasetReferences(
        bool legacy)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(
                fixture.OwnerId,
                "Dataset Metadata Research",
                legacy);

        // Create attachments in non-alphabetical order.

        var options =
            await SeedAttachmentAsync(
                fixture.OwnerId,
                project.Id,
                "options-spx",
                "v2026-12-01",
                "options_chain",
                DatasetFormat.Parquet);

        var equities =
            await SeedAttachmentAsync(
                fixture.OwnerId,
                project.Id,
                "equities-aapl",
                "v2026-12-01",
                "aapl_prices",
                DatasetFormat.Csv);

        // The same dataset version may be attached
        // under a different logical alias.

        var alternative =
            await SeedAttachmentAsync(
                fixture.OwnerId,
                project.Id,
                "equities-aapl",
                "v2026-12-01",
                "aapl_research",
                DatasetFormat.Parquet);

        var interceptor =
            new AttachmentReadInterceptor();

        await using var database =
            await CreateContextAsync(interceptor);

        var reader =
            new ResearchDatasetAttachmentReader(
                database);

        var list =
            await reader.ListOwnedAsync(
                fixture.OwnerId,
                project.Id);

        Assert.NotNull(list);

        Assert.Equal(
            project.Id,
            list!.ProjectId);

        Assert.Equal(
            new[]
            {
                equities,
                alternative,
                options
            },
            list.Items.ToArray());

        Assert.Equal(
            "aapl_prices.csv",
            list.Items[0].LogicalFileName);

        Assert.Equal(
            "aapl_research.parquet",
            list.Items[1].LogicalFileName);

        Assert.Equal(
            "options_chain.parquet",
            list.Items[2].LogicalFileName);

        Assert.Equal(
            equities.DatasetId,
            alternative.DatasetId);

        Assert.Equal(
            equities.DatasetVersion,
            alternative.DatasetVersion);

        Assert.NotEqual(
            equities.Id,
            alternative.Id);

        Assert.All(
            list.Items,
            attachment =>
            {
                Assert.Equal(
                    project.Id,
                    attachment.ProjectId);

                Assert.Equal(
                    "v2026-12-01",
                    attachment.DatasetVersion);

                Assert.Equal(
                    DateTimeKind.Utc,
                    attachment.CreatedAtUtc.Kind);
            });

        // The list requires only one attachment query.

        Assert.Equal(
            1,
            interceptor.AttachmentReads);

        var detail =
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                options.Id);

        Assert.Equal(options, detail);

        Assert.Equal(
            2,
            interceptor.AttachmentReads);

        var missing =
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                Guid.NewGuid());

        Assert.Null(missing);

        Assert.Equal(
            3,
            interceptor.AttachmentReads);

        Assert.Empty(
            database.ChangeTracker.Entries());

        Assert.Null(
            database.Database.CurrentTransaction);

        // Reads must not modify project metadata,
        // workspace history or configuration state.

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 3);
    }

    // ---------------------------------------------------
    // Ownership, project isolation and soft deletion
    // ---------------------------------------------------

    [Fact]
    public async Task AttachmentReadsEnforceOwnershipAndProjectScope()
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

        var firstAttachment =
            await SeedAttachmentAsync(
                fixture.OwnerId,
                first.Id,
                "equities-aapl",
                "v2026-12-01",
                "prices",
                DatasetFormat.Csv);

        var foreignAttachment =
            await SeedAttachmentAsync(
                fixture.OtherOwnerId,
                foreign.Id,
                "equities-msft",
                "v2026-12-01",
                "prices",
                DatasetFormat.Csv);

        var interceptor =
            new AttachmentReadInterceptor();

        await using var database =
            await CreateContextAsync(interceptor);

        var reader =
            new ResearchDatasetAttachmentReader(
                database);

        // Foreign and nonexistent projects must
        // not expose attachment metadata.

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
                firstAttachment.Id));

        Assert.Null(
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                foreign.Id,
                foreignAttachment.Id));

        // Ownership must be checked before
        // issuing an attachment query.

        Assert.Equal(
            0,
            interceptor.AttachmentReads);

        // Owning both projects does not permit
        // cross-project attachment retrieval.

        Assert.Null(
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                second.Id,
                firstAttachment.Id));

        Assert.Null(
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                first.Id,
                foreignAttachment.Id));

        var accessible =
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                first.Id,
                firstAttachment.Id);

        Assert.Equal(
            firstAttachment,
            accessible);

        var countBeforeDeletion =
            interceptor.AttachmentReads;

        // Soft-delete the parent project using
        // the production research project service.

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

        Assert.Null(
            await reader.ListOwnedAsync(
                fixture.OwnerId,
                first.Id));

        Assert.Null(
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                first.Id,
                firstAttachment.Id));

        Assert.Equal(
            countBeforeDeletion,
            interceptor.AttachmentReads);

        // Soft deletion preserves attachment
        // metadata, but owner-scoped reads deny access.

        await using var verification =
            await CreateContextAsync();

        var retained =
            await verification.DatasetAttachments
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == firstAttachment.Id);

        Assert.Equal(
            firstAttachment,
            ResearchDatasetAttachmentSnapshot
                .FromAttachment(retained));

        await AssertProjectUnchangedAsync(
            second,
            expectedAttachments: 0);

        await AssertProjectUnchangedAsync(
            foreign,
            expectedAttachments: 1);
    }

    // ---------------------------------------------------
    // Invalid identifiers, cancellation and context guards
    // ---------------------------------------------------

    [Fact]
    public async Task ReaderValidatesIdentifiersAndTransactionOwnership()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(
                fixture.OwnerId,
                "Dataset Reader Validation");

        var interceptor =
            new AttachmentReadInterceptor();

        await using var database =
            await CreateContextAsync(interceptor);

        var reader =
            new ResearchDatasetAttachmentReader(
                database);

        await Assert.ThrowsAsync<ArgumentException>(
            () => reader.ListOwnedAsync(
                Guid.Empty,
                project.Id));

        await Assert.ThrowsAsync<ArgumentException>(
            () => reader.GetOwnedAsync(
                Guid.Empty,
                project.Id,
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
                project.Id,
                Guid.Empty));

        using var cancellation =
            new CancellationTokenSource();

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => reader.ListOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    cancellation.Token));

        await Assert.ThrowsAnyAsync<
            OperationCanceledException>(
                () => reader.GetOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    Guid.NewGuid(),
                    cancellation.Token));

        await using (var transaction =
            await database.Database.BeginTransactionAsync())
        {
            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => reader.ListOwnedAsync(
                        fixture.OwnerId,
                        project.Id));

            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => reader.GetOwnedAsync(
                        fixture.OwnerId,
                        project.Id,
                        Guid.NewGuid()));

            await transaction.RollbackAsync();
        }

        Assert.Equal(
            0,
            interceptor.AttachmentReads);

        Assert.Empty(
            database.ChangeTracker.Entries());

        Assert.Null(
            database.Database.CurrentTransaction);

        await AssertProjectUnchangedAsync(
            project,
            expectedAttachments: 0);
    }

    // ---------------------------------------------------
    // Consistent reads during concurrent project deletion
    // ---------------------------------------------------

    [Fact]
    public async Task AttachmentReadUsesConsistentProjectSnapshot()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var project =
            await SeedProjectAsync(
                fixture.OwnerId,
                "Concurrent Dataset Read");

        var attachment =
            await SeedAttachmentAsync(
                fixture.OwnerId,
                project.Id,
                "equities-aapl",
                "v2026-12-01",
                "aapl_prices",
                DatasetFormat.Csv);

        var interceptor =
            new AttachmentReadInterceptor(
                pauseFirstAttachmentRead: true);

        using var timeout =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(60));

        await using var database =
            await CreateContextAsync(interceptor);

        var reader =
            new ResearchDatasetAttachmentReader(
                database);

        // The reader will establish its ownership
        // snapshot before pausing at the attachment query.

        var pendingRead =
            reader.ListOwnedAsync(
                fixture.OwnerId,
                project.Id,
                timeout.Token);

        try
        {
            await interceptor.Reached.Task.WaitAsync(
                TimeSpan.FromSeconds(20),
                timeout.Token);

            // Delete the project in an independent
            // transaction while the read is in progress.

            await using var mutationDatabase =
                await CreateContextAsync();

            var projectService =
                new ResearchProjectService(
                    mutationDatabase,
                    TimeProvider.System);

            var deletion =
                await projectService.DeleteOwnedAsync(
                    fixture.OwnerId,
                    project.Id,
                    new DeleteResearchProjectRequest(
                        project.Version),
                    timeout.Token);

            Assert.True(deletion.IsSuccess);

            Assert.False(pendingRead.IsCompleted);
        }
        finally
        {
            interceptor.Released.TrySetResult(true);

            await pendingRead;
        }

        // The in-flight read remains consistent
        // with its earlier authorized database snapshot.

        var earlier =
            await pendingRead;

        Assert.NotNull(earlier);

        Assert.Equal(
            project.Id,
            earlier!.ProjectId);

        Assert.Equal(
            attachment,
            Assert.Single(earlier.Items));

        Assert.Equal(
            1,
            interceptor.AttachmentReads);

        // A newly started request observes
        // the committed project deletion.

        Assert.Null(
            await reader.ListOwnedAsync(
                fixture.OwnerId,
                project.Id,
                timeout.Token));

        Assert.Null(
            await reader.GetOwnedAsync(
                fixture.OwnerId,
                project.Id,
                attachment.Id,
                timeout.Token));

        Assert.Equal(
            1,
            interceptor.AttachmentReads);

        Assert.Empty(
            database.ChangeTracker.Entries());

        Assert.Null(
            database.Database.CurrentTransaction);

        // The original attachment remains persisted.

        await using var verification =
            await CreateContextAsync();

        var persisted =
            await verification.DatasetAttachments
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == attachment.Id);

        Assert.Equal(
            attachment,
            ResearchDatasetAttachmentSnapshot
                .FromAttachment(persisted));
    }
}
