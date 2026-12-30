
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

public sealed class M03ResearchWorkspaceConcurrencyTests
{
    // Synchronize two independent transactions before the first
    // contended operation: INSERT for creation, row lock for saves.

    private sealed class ConcurrentWriteGate
    {
        private readonly TaskCompletionSource<bool> _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _arrived;

        public int Arrived =>
            Volatile.Read(ref _arrived);

        public async Task ArriveAsync(
            CancellationToken cancellationToken)
        {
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

            // A missing participant must fail the
            // test rather than cause an indefinite hang.

            await _release.Task.WaitAsync(
                TimeSpan.FromSeconds(20),
                cancellationToken);
        }
    }

    private sealed class CreationWriteBarrierInterceptor(
        ConcurrentWriteGate gate)
        : SaveChangesInterceptor
    {
        private int _entered;

        public override async ValueTask<InterceptionResult<int>>
            SavingChangesAsync(
                DbContextEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _entered, 1) == 0)
            {
                var database = eventData.Context;

                Assert.NotNull(database);

                // Both operations must have entered
                // a real database transaction.

                Assert.NotNull(
                    database!.Database.CurrentTransaction);

                await gate.ArriveAsync(
                    cancellationToken);
            }

            return result;
        }
    }

    private sealed class ProjectLockBarrierInterceptor(
        ConcurrentWriteGate gate)
        : DbCommandInterceptor
    {
        private int _entered;

        public override async ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(
                    "FROM research_projects",
                    StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains(
                    "FOR UPDATE",
                    StringComparison.OrdinalIgnoreCase)
                && Interlocked.Exchange(ref _entered, 1) == 0)
            {
                // Both writers are inside independent transactions, but
                // neither has acquired its project lock yet.
                Assert.NotNull(eventData.Context?.Database.CurrentTransaction);

                await gate.ArriveAsync(cancellationToken);
            }

            // Do not suppress the SQL. PostgreSQL still arbitrates the lock.
            return result;
        }
    }

    private static async Task<QuantDeskDbContext>
        CreateConcurrentContextAsync(
            ConcurrentWriteGate gate,
            bool lockExistingProject)
    {
        // Obtain the connection string exclusively
        // through the existing guarded test helper.

        await using var guarded =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(guarded);

        var connectionString =
            guarded.Database.GetConnectionString()
            ?? throw new InvalidOperationException(
                "Missing M03 test connection string.");

        // Creation has no existing project row to lock. Synchronize
        // before its first SaveChangesAsync instead.
        IInterceptor interceptor = lockExistingProject
            ? new ProjectLockBarrierInterceptor(gate)
            : new CreationWriteBarrierInterceptor(gate);

        var options =
            new DbContextOptionsBuilder<QuantDeskDbContext>()
                .UseNpgsql(connectionString)
                .AddInterceptors(interceptor)
                .Options;

        var database =
            new QuantDeskDbContext(options);

        try
        {
            // Verify the actual connection again before
            // allowing the test to modify any records.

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

    private static ResearchBlueprintProjectCreationService
        CreateBlueprintService(
            QuantDeskDbContext database)
    {
        var catalog =
            new ResearchBlueprintCatalog();

        var generator =
            new ResearchWorkspaceScaffoldGenerator(
                catalog);

        return new ResearchBlueprintProjectCreationService(
            database,
            generator,
            new ZipSourceArchiveWriter(),
            TimeProvider.System);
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

    private static WorkspaceSnapshot CreateWorkspace(
        string source)
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "research-main",
                    null,
                    "main.py",
                    source)
            });
    }

    private static async Task AssertRevisionGraphAsync(
        QuantDeskDbContext database,
        Guid projectId,
        long expectedRevisionNumber)
    {
        var project =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == projectId);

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
            expectedRevisionNumber,
            project.CurrentRevisionNumber);

        Assert.Equal(
            checked((int)expectedRevisionNumber),
            revisions.Length);

        Assert.Equal(
            revisions.Length,
            archives.Length);

        Assert.Equal(
            revisions[^1].Id,
            project.CurrentRevisionId);

        // The committed revision numbers must be
        // contiguous, starting at revision 1.

        Assert.Equal(
            Enumerable.Range(1, revisions.Length)
                .Select(number => (long)number)
                .ToArray(),

            revisions.Select(revision =>
                revision.RevisionNumber)
                .ToArray());

        var referencedArchiveIds =
            revisions.Select(revision =>
                revision.SourceArchiveId)
                .ToHashSet();

        var persistedArchiveIds =
            archives.Select(archive =>
                archive.Id)
                .ToHashSet();

        // Every committed revision must have its
        // own archive, with no unreferenced archives.

        Assert.Equal(
            revisions.Length,
            referencedArchiveIds.Count);

        Assert.True(
            referencedArchiveIds.SetEquals(
                persistedArchiveIds));

        var reader =
            new ZipSourceArchiveReader();

        foreach (var archive in archives)
        {
            Assert.True(
                archive.VerifyIntegrity());

            // Verify both digest integrity and
            // actual structural archive readability.

            Assert.NotNull(
                reader.Read(archive));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentCreationRespectsOwnerNameUniqueness(
        bool sameOwner)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var gate =
            new ConcurrentWriteGate();

        using var timeout =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(60));

        await using var firstDatabase =
            await CreateConcurrentContextAsync(gate, lockExistingProject: false);

        await using var secondDatabase =
            await CreateConcurrentContextAsync(gate, lockExistingProject: false);

        var firstOwner =
            fixture.OwnerId;

        var secondOwner =
            sameOwner
                ? fixture.OwnerId
                : fixture.OtherOwnerId;

        var firstService =
            CreateBlueprintService(firstDatabase);

        var secondService =
            CreateBlueprintService(secondDatabase);

        const string projectName =
            "Concurrent Quantitative Research";

        // Both requests use the same name.
        //
        // For one owner, only one may succeed.
        // For different owners, both must succeed.

        var firstTask =
            firstService.CreateOwnedAsync(
                firstOwner,
                new CreateResearchBlueprintProjectRequest(
                    projectName,
                    "modular",
                    "1.0"),
                timeout.Token);

        var secondTask =
            secondService.CreateOwnedAsync(
                secondOwner,
                new CreateResearchBlueprintProjectRequest(
                    projectName,
                    "modular",
                    "1.0"),
                timeout.Token);

        var results =
            await Task.WhenAll(
                firstTask,
                secondTask);

        // Confirm that both operations reached
        // the synchronization gate.

        Assert.Equal(2, gate.Arrived);

        if (sameOwner)
        {
            Assert.Single(
                results,
                result => result.IsSuccess);

            var rejected =
                Assert.Single(
                    results,
                    result => !result.IsSuccess);

            Assert.Equal(
                ResearchProjectCommandStatus.NameConflict,
                rejected.Status);
        }
        else
        {
            Assert.All(
                results,
                result => Assert.True(result.IsSuccess));
        }

        // Inspect committed state using an
        // independent verification context.

        await using var verification =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(verification);

        var projects =
            await verification.ResearchProjects
                .AsNoTracking()
                .Where(project =>
                    project.OwnerUserId == fixture.OwnerId ||
                    project.OwnerUserId == fixture.OtherOwnerId)
                .ToArrayAsync();

        Assert.Equal(
            sameOwner ? 1 : 2,
            projects.Length);

        foreach (var project in projects)
        {
            Assert.Equal(
                projectName,
                project.Name);

            Assert.Equal(
                ResearchProjectTemplate.Modular,
                project.Template);

            Assert.Equal(
                "1.0",
                project.BlueprintVersion);

            Assert.Equal(
                1L,
                project.Version);

            Assert.False(project.IsDeleted);

            await AssertRevisionGraphAsync(
                verification,
                project.Id,
                expectedRevisionNumber: 1);

            var workspaceService =
                CreateWorkspaceService(verification);

            var loaded =
                await workspaceService.LoadOwnedAsync(
                    project.OwnerUserId,
                    project.Id);

            Assert.NotNull(loaded);

            Assert.Equal(
                13,
                loaded!.Workspace.Nodes.Count);
        }

        if (sameOwner)
        {
            Assert.Equal(
                fixture.OwnerId,
                Assert.Single(projects).OwnerUserId);
        }
        else
        {
            Assert.Single(
                projects,
                project =>
                    project.OwnerUserId == fixture.OwnerId);

            Assert.Single(
                projects,
                project =>
                    project.OwnerUserId == fixture.OtherOwnerId);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentWorkspaceSavesCommitOnlyOneRevision(
        bool legacyUnsaved)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        Guid projectId;

        Guid? initialRevisionId;

        long initialRevisionNumber;

        // Prepare committed project state before
        // starting the competing transactions.

        await using (var seed =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(seed);

            if (legacyUnsaved)
            {
                var legacy =
                    ResearchProject.Create(
                        fixture.OwnerId,
                        "Concurrent Legacy Workspace",
                        ResearchProjectTemplate.Blank,
                        DateTime.UtcNow);

                seed.ResearchProjects.Add(legacy);

                await seed.SaveChangesAsync();
            }
            else
            {
                var creation =
                    CreateBlueprintService(seed);

                var result =
                    await creation.CreateOwnedAsync(
                        fixture.OwnerId,
                        new CreateResearchBlueprintProjectRequest(
                            "Concurrent Blueprint Workspace",
                            "blank",
                            "1.0"));

                Assert.True(result.IsSuccess);
            }

            var project =
                await seed.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.OwnerUserId ==
                        fixture.OwnerId);

            projectId = project.Id;

            initialRevisionId =
                project.CurrentRevisionId;

            initialRevisionNumber =
                project.CurrentRevisionNumber;

            Assert.Equal(
                legacyUnsaved ? 0L : 1L,
                initialRevisionNumber);

            Assert.Equal(
                initialRevisionNumber,
                project.Version);
        }

        var gate =
            new ConcurrentWriteGate();

        using var timeout =
            new CancellationTokenSource(
                TimeSpan.FromSeconds(60));

        await using var firstDatabase =
            await CreateConcurrentContextAsync(gate, lockExistingProject: true);

        await using var secondDatabase =
            await CreateConcurrentContextAsync(gate, lockExistingProject: true);

        var firstService =
            CreateWorkspaceService(firstDatabase);

        var secondService =
            CreateWorkspaceService(secondDatabase);

        const string firstSource =
            "# Research transaction A\n"
            + "winner = 'A'\n";

        const string secondSource =
            "# Research transaction B\n"
            + "winner = 'B'\n";

        var firstWorkspace =
            CreateWorkspace(firstSource);

        var secondWorkspace =
            CreateWorkspace(secondSource);

        // Both operations use precisely the same
        // expected revision identifier.

        var firstTask =
            firstService.SaveOwnedAsync(
                fixture.OwnerId,
                projectId,
                new SaveResearchWorkspaceRequest(
                    initialRevisionId,
                    firstWorkspace),
                timeout.Token);

        var secondTask =
            secondService.SaveOwnedAsync(
                fixture.OwnerId,
                projectId,
                new SaveResearchWorkspaceRequest(
                    initialRevisionId,
                    secondWorkspace),
                timeout.Token);

        var results =
            await Task.WhenAll(
                firstTask,
                secondTask);

        Assert.Equal(2, gate.Arrived);

        // We do not assume which transaction wins.
        // PostgreSQL determines the actual winner.

        var winner =
            Assert.Single(
                results,
                result => result.IsSuccess);

        var loser =
            Assert.Single(
                results,
                result => !result.IsSuccess);

        Assert.True(
            loser.Status is
                ResearchWorkspaceSaveStatus.RevisionConflict
                or ResearchWorkspaceSaveStatus.VersionConflict,
            $"Unexpected losing status: {loser.Status}");

        Assert.NotNull(winner.Receipt);

        var receipt =
            winner.Receipt!;

        Assert.True(
            receipt.CreatedNewRevision);

        var expectedRevisionNumber =
            initialRevisionNumber + 1;

        Assert.Equal(
            expectedRevisionNumber,
            receipt.Revision.RevisionNumber);

        Assert.Equal(
            expectedRevisionNumber,
            receipt.Project.Version);

        var expectedSource =
            results[0].IsSuccess
                ? firstSource
                : secondSource;

        await using var verification =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(verification);

        // The losing transaction must leave neither
        // an extra archive nor an extra revision.

        await AssertRevisionGraphAsync(
            verification,
            projectId,
            expectedRevisionNumber);

        var workspaceService =
            CreateWorkspaceService(verification);

        var current =
            await workspaceService.LoadOwnedAsync(
                fixture.OwnerId,
                projectId);

        Assert.NotNull(current);

        Assert.NotNull(current!.Revision);

        Assert.Equal(
            receipt.Project,
            current.Project);

        Assert.Equal(
            receipt.Revision,
            current.Revision);

        var currentFile =
            Assert.Single(
                current.Workspace.Nodes);

        Assert.Equal(
            "research-main",
            currentFile.Id);

        Assert.Equal(
            "main.py",
            currentFile.Name);

        Assert.Equal(
            expectedSource,
            currentFile.Content);

        // Blueprint provenance must survive
        // concurrent workspace modifications.

        Assert.Equal(
            legacyUnsaved ? null : "1.0",
            current.Project.BlueprintVersion);

        Assert.Equal(
            ResearchProjectTemplate.Blank,
            current.Project.Template);

        // If an initial revision existed, it must
        // remain unchanged and readable.

        if (initialRevisionId.HasValue)
        {
            var history =
                new ResearchWorkspaceHistoryService(
                    verification,
                    new ZipSourceArchiveReader());

            var original =
                await history.LoadRevisionOwnedAsync(
                    fixture.OwnerId,
                    projectId,
                    initialRevisionId.Value);

            Assert.NotNull(original);

            Assert.Equal(
                1L,
                original!.Revision.RevisionNumber);

            Assert.Empty(
                original.Workspace.Nodes);
        }
    }
}
