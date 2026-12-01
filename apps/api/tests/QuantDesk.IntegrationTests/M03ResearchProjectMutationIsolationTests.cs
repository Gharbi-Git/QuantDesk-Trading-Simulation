
using System.Net;
using System.Net.Http.Json;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchProjectMutationIsolationTests
{
    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
            M03ResearchHttpFixture fixture)
    {
        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        const string json = """
            {
                "name": "Isolation Audit Project",
                "template": "modular",
                "blueprintVersion": "1.0"
            }
            """;

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                M03ResearchHttpFixture.ProjectsPath,
                json,
                csrf);

        Assert.Equal(
            HttpStatusCode.Created,
            response.StatusCode);

        var project =
            await response.Content
                .ReadFromJsonAsync<ResearchProjectResponse>();

        Assert.NotNull(project);

        return project!;
    }

    private static Task<ResearchProjectCommandResult>
        MutateAsync(
            ResearchProjectService service,
            ResearchProject project,
            string operation)
    {
        return operation switch
        {
            "create" => service.CreateOwnedAsync(
                project.OwnerUserId,
                new CreateResearchProjectRequest(
                    "Unexpected New Project",
                    ResearchProjectTemplate.Blank)),

            "rename" => service.RenameOwnedAsync(
                project.OwnerUserId,
                project.Id,
                new RenameResearchProjectRequest(
                    "Unexpected Rename",
                    project.Version)),

            "delete" => service.DeleteOwnedAsync(
                project.OwnerUserId,
                project.Id,
                new DeleteResearchProjectRequest(
                    project.Version)),

            _ => throw new ArgumentOutOfRangeException(
                nameof(operation))
        };
    }

    private static async Task<ResearchProject>
        ReadCommittedProjectAsync(
            QuantDeskDbContext database,
            Guid projectId)
    {
        return await database.ResearchProjects
            .AsNoTracking()
            .SingleAsync(
                project => project.Id == projectId);
    }

    // ---------------------------------------------------
    // Stale change-tracker state
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleTrackedProjectCannotAcceptOldVersion(
        bool delete)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var original =
            await CreateProjectAsync(fixture);

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        // Intentionally retain an old tracked entity.

        var tracked =
            await database.ResearchProjects
                .SingleAsync(
                    project => project.Id == original.Id);

        var originalVersion = tracked.Version;

        var originalName = tracked.Name;

        // Commit a concurrent mutation using an
        // independent database context.

        await using (var otherDatabase =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(otherDatabase);

            var concurrentService =
                new ResearchProjectService(
                    otherDatabase,
                    TimeProvider.System);

            var concurrentResult =
                await concurrentService.RenameOwnedAsync(
                    tracked.OwnerUserId,
                    tracked.Id,
                    new RenameResearchProjectRequest(
                        "Concurrent Rename",
                        originalVersion));

            Assert.True(concurrentResult.IsSuccess);
        }

        // The first context still contains the old
        // entity and its original version.

        Assert.Equal(
            originalVersion,
            tracked.Version);

        var service =
            new ResearchProjectService(
                database,
                TimeProvider.System);

        // Renaming to the stale entity's existing name
        // would otherwise appear to be a no-op.

        var result = delete
            ? await service.DeleteOwnedAsync(
                tracked.OwnerUserId,
                tracked.Id,
                new DeleteResearchProjectRequest(
                    originalVersion))

            : await service.RenameOwnedAsync(
                tracked.OwnerUserId,
                tracked.Id,
                new RenameResearchProjectRequest(
                    originalName,
                    originalVersion));

        Assert.Equal(
            ResearchProjectCommandStatus.VersionConflict,
            result.Status);

        Assert.Equal(
            EntityState.Detached,
            database.Entry(tracked).State);

        var committed =
            await ReadCommittedProjectAsync(
                database,
                original.Id);

        Assert.Equal(
            "Concurrent Rename",
            committed.Name);

        Assert.Equal(
            originalVersion + 1,
            committed.Version);

        Assert.Null(committed.DeletedAtUtc);
    }

    // ---------------------------------------------------
    // Independent unit-of-work enforcement
    // ---------------------------------------------------

    [Theory]
    [InlineData("create")]
    [InlineData("rename")]
    [InlineData("delete")]
    public async Task ProjectMutationRejectsPendingChanges(
        string operation)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var original =
            await CreateProjectAsync(fixture);

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var tracked =
            await database.ResearchProjects
                .SingleAsync(
                    project => project.Id == original.Id);

        tracked.Rename(
            "Uncommitted Local Change",
            tracked.UpdatedAtUtc.AddSeconds(1));

        Assert.True(
            database.ChangeTracker.HasChanges());

        var service =
            new ResearchProjectService(
                database,
                TimeProvider.System);

        await Assert.ThrowsAsync<
            InvalidOperationException>(
                () => MutateAsync(
                    service,
                    tracked,
                    operation));

        // The service must not commit or discard
        // another operation's pending changes.

        Assert.True(
            database.ChangeTracker.HasChanges());

        Assert.Equal(
            "Uncommitted Local Change",
            tracked.Name);

        var committed =
            await ReadCommittedProjectAsync(
                database,
                original.Id);

        Assert.Equal(
            original.Name,
            committed.Name);

        Assert.Equal(
            original.Version,
            committed.Version);

        Assert.Null(committed.DeletedAtUtc);

        Assert.Equal(
            1,
            await database.ResearchProjects.CountAsync(
                project =>
                    project.OwnerUserId ==
                    tracked.OwnerUserId));

        // Discard only this test's pending changes.

        database.ChangeTracker.Clear();
    }

    // ---------------------------------------------------
    // Local and ambient transaction boundaries
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MutationServicesRejectExternalTransactions(
        bool ambient)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        var original =
            await CreateProjectAsync(fixture);

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var project =
            await ReadCommittedProjectAsync(
                database,
                original.Id);

        var projectService =
            new ResearchProjectService(
                database,
                TimeProvider.System);

        var workspaceService =
            new ResearchWorkspaceService(
                database,
                new ZipSourceArchiveReader(),
                new ZipSourceArchiveWriter(),
                TimeProvider.System);

        var workspaceRequest =
            new SaveResearchWorkspaceRequest(
                project.CurrentRevisionId,
                WorkspaceSnapshot.Create(
                    Array.Empty<WorkspaceNode>()));

        async Task VerifyRejectedAsync()
        {
            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => MutateAsync(
                        projectService,
                        project,
                        "create"));

            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => MutateAsync(
                        projectService,
                        project,
                        "rename"));

            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => MutateAsync(
                        projectService,
                        project,
                        "delete"));

            await Assert.ThrowsAsync<
                InvalidOperationException>(
                    () => workspaceService.SaveOwnedAsync(
                        project.OwnerUserId,
                        project.Id,
                        workspaceRequest));
        }

        if (ambient)
        {
            using var scope =
                new TransactionScope(
                    TransactionScopeOption.RequiresNew,
                    TransactionScopeAsyncFlowOption.Enabled);

            await VerifyRejectedAsync();
        }
        else
        {
            await using var transaction =
                await database.Database
                    .BeginTransactionAsync();

            await VerifyRejectedAsync();

            await transaction.RollbackAsync();
        }

        var committed =
            await ReadCommittedProjectAsync(
                database,
                project.Id);

        Assert.Equal(
            original.Name,
            committed.Name);

        Assert.Equal(
            original.Version,
            committed.Version);

        Assert.Equal(
            original.CurrentRevisionId,
            committed.CurrentRevisionId);

        Assert.Equal(
            original.CurrentRevisionNumber,
            committed.CurrentRevisionNumber);

        Assert.Null(committed.DeletedAtUtc);
    }
}
