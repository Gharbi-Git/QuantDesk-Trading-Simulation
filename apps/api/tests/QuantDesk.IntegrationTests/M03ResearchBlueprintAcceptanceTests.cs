
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Blueprints;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchBlueprintAcceptanceTests
{
    private const string BlueprintsPath =
        "/api/research/blueprints";

    private static readonly DateTime LegacyTimestamp =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static ResearchWorkspaceService CreateWorkspaceService(
        QuantDeskDbContext database)
    {
        return new ResearchWorkspaceService(
            database,
            new ZipSourceArchiveReader(),
            new ZipSourceArchiveWriter(),
            TimeProvider.System);
    }

    private static ResearchWorkspaceHistoryService CreateHistoryService(
        QuantDeskDbContext database)
    {
        return new ResearchWorkspaceHistoryService(
            database,
            new ZipSourceArchiveReader());
    }

    private static async Task<ResearchProjectResponse> ReadProjectAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus)
    {
        Assert.Equal(
            expectedStatus,
            response.StatusCode);

        var project =
            await response.Content
                .ReadFromJsonAsync<ResearchProjectResponse>();

        Assert.NotNull(project);

        return project!;
    }

    private static async Task<ResearchProjectResponse> CreateProjectAsync(
        HttpClient client,
        string name,
        string identifier,
        string version)
    {
        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var body = JsonSerializer.Serialize(
            new
            {
                name,
                template = identifier,
                blueprintVersion = version
            });

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                M03ResearchHttpFixture.ProjectsPath,
                body,
                token);

        var project = await ReadProjectAsync(
            response,
            HttpStatusCode.Created);

        Assert.Equal(
            M03ResearchHttpFixture.ProjectPath(project.Id),
            response.Headers.Location?.OriginalString);

        Assert.NotEqual(
            Guid.Empty,
            project.Id);

        Assert.Equal(
            identifier,
            project.Template);

        Assert.Equal(
            version,
            project.BlueprintVersion);

        Assert.Equal(
            1L,
            project.Version);

        Assert.Equal(
            1L,
            project.CurrentRevisionNumber);

        Assert.NotNull(
            project.CurrentRevisionId);

        Assert.NotEqual(
            Guid.Empty,
            project.CurrentRevisionId.Value);

        return project;
    }

    private static void AssertSameWorkspace(
        WorkspaceSnapshot expected,
        WorkspaceSnapshot actual)
    {
        Assert.Equal(
            expected.Nodes.Count,
            actual.Nodes.Count);

        foreach (var expectedNode in expected.Nodes)
        {
            var actualNode =
                actual.GetNode(expectedNode.Id);

            Assert.Equal(
                expectedNode.Id,
                actualNode.Id);

            Assert.Equal(
                expectedNode.ParentId,
                actualNode.ParentId);

            Assert.Equal(
                expectedNode.Name,
                actualNode.Name);

            Assert.Equal(
                expectedNode.Kind,
                actualNode.Kind);

            Assert.Equal(
                expectedNode.Content,
                actualNode.Content);

            Assert.Equal(
                expected.GetPath(expectedNode.Id),
                actual.GetPath(actualNode.Id));
        }
    }

    [Theory]
    [InlineData("blank", 0)]
    [InlineData("exploratory", 6)]
    [InlineData("modular", 13)]
    [InlineData("experiment", 10)]
    [InlineData("pipeline", 10)]
    public async Task DiscoveredBlueprintMatchesPersistedWorkspace(
        string identifier,
        int expectedNodeCount)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        // Step 1:
        // Discover the blueprint through the public API.

        using var discoveryResponse =
            await client.GetAsync(
                $"{BlueprintsPath}/{identifier}");

        Assert.Equal(
            HttpStatusCode.OK,
            discoveryResponse.StatusCode);

        Assert.True(
            discoveryResponse.Headers.CacheControl
                ?.NoStore == true);

        using var discovery =
            JsonDocument.Parse(
                await discoveryResponse.Content
                    .ReadAsStringAsync());

        var blueprint =
            discovery.RootElement;

        var discoveredIdentifier =
            blueprint.GetProperty("identifier")
                .GetString();

        var discoveredVersion =
            blueprint.GetProperty("version")
                .GetString();

        Assert.Equal(
            identifier,
            discoveredIdentifier);

        Assert.Equal(
            "1.0",
            discoveredVersion);

        var advertisedNodes =
            blueprint.GetProperty("nodes")
                .EnumerateArray()
                .ToArray();

        Assert.Equal(
            expectedNodeCount,
            advertisedNodes.Length);

        // Step 2:
        // Create a project using the discovered
        // identifier and exact advertised version.

        var created =
            await CreateProjectAsync(
                client,
                $"Acceptance {identifier}",
                discoveredIdentifier!,
                discoveredVersion!);

        // Step 3:
        // Open an independent database context.
        //
        // This verifies committed persistence,
        // rather than tracked in-memory entities.

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var persistedProject =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(project =>
                    project.Id == created.Id);

        Assert.Equal(
            fixture.OwnerId,
            persistedProject.OwnerUserId);

        Assert.Equal(
            created.BlueprintVersion,
            persistedProject.BlueprintVersion);

        Assert.Equal(
            created.CurrentRevisionId,
            persistedProject.CurrentRevisionId);

        Assert.Equal(
            1L,
            persistedProject.CurrentRevisionNumber);

        Assert.Equal(
            1L,
            persistedProject.Version);

        var revision =
            await database.WorkspaceRevisions
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.ProjectId == created.Id);

        Assert.Equal(
            created.CurrentRevisionId,
            revision.Id);

        Assert.Equal(
            1L,
            revision.RevisionNumber);

        var archive =
            await database.SourceArchives
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.ProjectId == created.Id);

        Assert.Equal(
            revision.SourceArchiveId,
            archive.Id);

        Assert.Equal(
            expectedNodeCount + 1,
            archive.EntryCount);

        Assert.True(
            archive.VerifyIntegrity());

        // Step 4:
        // Load the workspace through the existing
        // application workspace service.

        var workspaceService =
            CreateWorkspaceService(database);

        var loaded =
            await workspaceService.LoadOwnedAsync(
                fixture.OwnerId,
                created.Id);

        Assert.NotNull(loaded);

        Assert.NotNull(loaded!.Revision);

        Assert.Equal(
            created.CurrentRevisionId,
            loaded.Revision!.Id);

        Assert.Equal(
            expectedNodeCount,
            loaded.Workspace.Nodes.Count);

        // Step 5:
        // Verify every advertised path and node kind
        // against the actual persisted workspace.

        var actualNodes =
            loaded.Workspace.Nodes.ToDictionary(
                node =>
                    loaded.Workspace.GetPath(node.Id),
                StringComparer.Ordinal);

        foreach (var advertisedNode in advertisedNodes)
        {
            var path =
                advertisedNode.GetProperty("path")
                    .GetString();

            var kind =
                advertisedNode.GetProperty("kind")
                    .GetString();

            Assert.False(
                string.IsNullOrWhiteSpace(path));

            Assert.True(
                actualNodes.TryGetValue(
                    path!,
                    out var actualNode));

            Assert.NotNull(actualNode);

            var actualKind = actualNode!.Kind switch
            {
                WorkspaceNodeKind.File => "file",

                WorkspaceNodeKind.Folder => "folder",

                _ => throw new InvalidOperationException(
                    "Unexpected workspace node kind.")
            };

            Assert.Equal(
                kind,
                actualKind);

            if (actualNode.IsFile)
            {
                Assert.False(
                    string.IsNullOrWhiteSpace(
                        actualNode.Content));
            }
            else
            {
                Assert.Null(
                    actualNode.Content);
            }
        }

        var entryPoint =
            blueprint.GetProperty("suggestedEntryPoint")
                .GetString();

        if (entryPoint is not null)
        {
            Assert.True(
                actualNodes.TryGetValue(
                    entryPoint,
                    out var entryNode));

            Assert.NotNull(entryNode);

            Assert.True(
                entryNode!.IsPythonFile);
        }

        // Step 6:
        // Independently generate the expected scaffold
        // and compare exact node identities and content.

        var selection =
            ResearchBlueprintSelection.Create(
                discoveredIdentifier!,
                discoveredVersion!);

        var expectedWorkspace =
            new ResearchWorkspaceScaffoldGenerator(
                new ResearchBlueprintCatalog())
                    .Generate(selection);

        AssertSameWorkspace(
            expectedWorkspace,
            loaded.Workspace);

        // Step 7:
        // Verify that revision history exposes
        // the original immutable workspace.

        var historyService =
            CreateHistoryService(database);

        var history =
            await historyService.ListOwnedAsync(
                fixture.OwnerId,
                created.Id);

        Assert.NotNull(history);

        Assert.False(history!.HasMore);

        var historyItem =
            Assert.Single(history.Items);

        Assert.Equal(
            revision.Id,
            historyItem.Id);

        var historical =
            await historyService.LoadRevisionOwnedAsync(
                fixture.OwnerId,
                created.Id,
                revision.Id);

        Assert.NotNull(historical);

        AssertSameWorkspace(
            loaded.Workspace,
            historical!.Workspace);

        // Step 8:
        // Verify that another player cannot access
        // the current or historical workspace.

        Assert.Null(
            await workspaceService.LoadOwnedAsync(
                fixture.OtherOwnerId,
                created.Id));

        Assert.Null(
            await historyService.ListOwnedAsync(
                fixture.OtherOwnerId,
                created.Id));

        Assert.Null(
            await historyService.LoadRevisionOwnedAsync(
                fixture.OtherOwnerId,
                created.Id,
                revision.Id));

        // The blueprint itself must remain metadata-only.
        // Project creation must not automatically configure
        // executions or attach research datasets.

        Assert.False(
            await database.RunConfigurations
                .AnyAsync(configuration =>
                    configuration.ProjectId == created.Id));

        Assert.False(
            await database.DatasetAttachments
                .AnyAsync(attachment =>
                    attachment.ProjectId == created.Id));

        using var getResponse =
            await client.GetAsync(
                M03ResearchHttpFixture.ProjectPath(
                    created.Id));

        var returnedProject =
            await ReadProjectAsync(
                getResponse,
                HttpStatusCode.OK);

        Assert.Equal(
            created,
            returnedProject);
    }

    [Theory]
    [InlineData(
        ResearchProjectTemplate.Blank,
        "blank")]

    [InlineData(
        ResearchProjectTemplate.Momentum,
        "momentum")]

    [InlineData(
        ResearchProjectTemplate.Options,
        "options")]
    public async Task LegacyProjectsRemainReadableWithoutFalseProvenance(
        ResearchProjectTemplate template,
        string identifier)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        Guid projectId;

        // Seed a genuine legacy metadata-only project.
        //
        // We deliberately use the old domain factory,
        // rather than the new production HTTP endpoint.

        await using (var database =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            var legacyProject =
                ResearchProject.Create(
                    fixture.OwnerId,
                    $"Legacy {identifier}",
                    template,
                    LegacyTimestamp);

            Assert.Null(
                legacyProject.BlueprintVersion);

            database.ResearchProjects.Add(
                legacyProject);

            await database.SaveChangesAsync();

            projectId = legacyProject.Id;
        }

        using var client =
            fixture.CreateOwnerClient();

        var path =
            M03ResearchHttpFixture.ProjectPath(
                projectId);

        // Existing projects must remain accessible
        // through the current production API.

        using var response =
            await client.GetAsync(path);

        var returned =
            await ReadProjectAsync(
                response,
                HttpStatusCode.OK);

        Assert.Equal(
            projectId,
            returned.Id);

        Assert.Equal(
            identifier,
            returned.Template);

        Assert.Null(
            returned.BlueprintVersion);

        Assert.Null(
            returned.CurrentRevisionId);

        Assert.Equal(
            0L,
            returned.CurrentRevisionNumber);

        Assert.Equal(
            0L,
            returned.Version);

        // The listing endpoint must preserve the
        // same historical blueprint metadata.

        using var listResponse =
            await client.GetAsync(
                M03ResearchHttpFixture.ProjectsPath);

        Assert.Equal(
            HttpStatusCode.OK,
            listResponse.StatusCode);

        using var list =
            JsonDocument.Parse(
                await listResponse.Content
                    .ReadAsStringAsync());

        var item = Assert.Single(
            list.RootElement
                .GetProperty("items")
                .EnumerateArray()
                .ToArray());

        Assert.Equal(
            projectId,
            item.GetProperty("id")
                .GetGuid());

        Assert.Equal(
            identifier,
            item.GetProperty("template")
                .GetString());

        Assert.Equal(
            JsonValueKind.Null,
            item.GetProperty("blueprintVersion")
                .ValueKind);

        // Reading a legacy project must not silently
        // generate a workspace or assign version 1.0.

        await using var verification =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(verification);

        var workspaceService =
            CreateWorkspaceService(verification);

        var loaded =
            await workspaceService.LoadOwnedAsync(
                fixture.OwnerId,
                projectId);

        Assert.NotNull(loaded);

        Assert.Null(
            loaded!.Revision);

        Assert.Empty(
            loaded.Workspace.Nodes);

        Assert.Null(
            loaded.Project.BlueprintVersion);

        Assert.False(
            await verification.SourceArchives
                .AnyAsync(archive =>
                    archive.ProjectId == projectId));

        Assert.False(
            await verification.WorkspaceRevisions
                .AnyAsync(revision =>
                    revision.ProjectId == projectId));

        // Retired identifiers remain readable,
        // but must not be accepted for new creation.

        if (template is ResearchProjectTemplate.Momentum
            or ResearchProjectTemplate.Options)
        {
            var token =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            var body = JsonSerializer.Serialize(
                new
                {
                    name = "Retired Blueprint Attempt",
                    template = identifier,
                    blueprintVersion = "1.0"
                });

            using var retiredResponse =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    M03ResearchHttpFixture.ProjectsPath,
                    body,
                    token);

            Assert.Equal(
                HttpStatusCode.BadRequest,
                retiredResponse.StatusCode);

            using var error =
                JsonDocument.Parse(
                    await retiredResponse.Content
                        .ReadAsStringAsync());

            Assert.Equal(
                "INVALID_INPUT",
                error.RootElement
                    .GetProperty("code")
                    .GetString());
        }

        Assert.Equal(
            1,
            await verification.ResearchProjects
                .CountAsync(project =>
                    project.OwnerUserId == fixture.OwnerId));
    }

    [Fact]
    public async Task EditingWorkspacePreservesBlueprintProvenanceAndHistory()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var created =
            await CreateProjectAsync(
                client,
                "Editable Quantitative Research",
                "modular",
                "1.0");

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var workspaceService =
            CreateWorkspaceService(database);

        var initial =
            await workspaceService.LoadOwnedAsync(
                fixture.OwnerId,
                created.Id);

        Assert.NotNull(initial);

        Assert.NotNull(initial!.Revision);

        var initialRevisionId =
            initial.Revision!.Id;

        Assert.Equal(
            13,
            initial.Workspace.Nodes.Count);

        // Users own the generated workspace and may
        // freely extend its research architecture.

        var newFile =
            WorkspaceNode.CreateFile(
                "acceptance-research-note",
                null,
                "research_notes.py",
                "\"\"\"User-authored research notes.\"\"\"\n");

        var modifiedWorkspace =
            WorkspaceSnapshot.Create(
                initial.Workspace.Nodes.Append(
                    newFile));

        var result =
            await workspaceService.SaveOwnedAsync(
                fixture.OwnerId,
                created.Id,
                new SaveResearchWorkspaceRequest(
                    initialRevisionId,
                    modifiedWorkspace));

        Assert.True(
            result.IsSuccess);

        // Verify the committed result using another
        // independent persistence context.

        await using var verification =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(verification);

        var verificationService =
            CreateWorkspaceService(verification);

        var current =
            await verificationService.LoadOwnedAsync(
                fixture.OwnerId,
                created.Id);

        Assert.NotNull(current);

        Assert.NotNull(current!.Revision);

        Assert.Equal(
            2L,
            current.Project.Version);

        Assert.Equal(
            2L,
            current.Project.CurrentRevisionNumber);

        Assert.Equal(
            ResearchProjectTemplate.Modular,
            current.Project.Template);

        Assert.Equal(
            "1.0",
            current.Project.BlueprintVersion);

        Assert.NotEqual(
            initialRevisionId,
            current.Revision!.Id);

        Assert.Equal(
            14,
            current.Workspace.Nodes.Count);

        AssertSameWorkspace(
            modifiedWorkspace,
            current.Workspace);

        // Revision 1 remains immutable.

        var historyService =
            CreateHistoryService(verification);

        var original =
            await historyService.LoadRevisionOwnedAsync(
                fixture.OwnerId,
                created.Id,
                initialRevisionId);

        Assert.NotNull(original);

        Assert.Equal(
            13,
            original!.Workspace.Nodes.Count);

        Assert.DoesNotContain(
            original.Workspace.Nodes,
            node => node.Id == newFile.Id);

        AssertSameWorkspace(
            initial.Workspace,
            original.Workspace);

        var history =
            await historyService.ListOwnedAsync(
                fixture.OwnerId,
                created.Id);

        Assert.NotNull(history);

        Assert.Equal(
            2,
            history!.Items.Count);

        Assert.Equal(
            new long[] { 2, 1 },
            history.Items
                .Select(item =>
                    item.RevisionNumber)
                .ToArray());

        Assert.False(history.HasMore);

        Assert.Equal(
            2,
            await verification.SourceArchives
                .CountAsync(archive =>
                    archive.ProjectId == created.Id));

        // Saving an unchanged workspace must not
        // produce a redundant revision.

        var unchanged =
            await verificationService.SaveOwnedAsync(
                fixture.OwnerId,
                created.Id,
                new SaveResearchWorkspaceRequest(
                    current.Revision.Id,
                    current.Workspace));

        Assert.True(
            unchanged.IsSuccess);

        Assert.Equal(
            2,
            await verification.WorkspaceRevisions
                .CountAsync(revision =>
                    revision.ProjectId == created.Id));

        // Public project metadata must expose the
        // updated revision but unchanged provenance.

        using var response =
            await client.GetAsync(
                M03ResearchHttpFixture.ProjectPath(
                    created.Id));

        var returned =
            await ReadProjectAsync(
                response,
                HttpStatusCode.OK);

        Assert.Equal(
            "modular",
            returned.Template);

        Assert.Equal(
            "1.0",
            returned.BlueprintVersion);

        Assert.Equal(
            2L,
            returned.Version);

        Assert.Equal(
            2L,
            returned.CurrentRevisionNumber);

        Assert.Equal(
            current.Revision.Id,
            returned.CurrentRevisionId);
    }
}
