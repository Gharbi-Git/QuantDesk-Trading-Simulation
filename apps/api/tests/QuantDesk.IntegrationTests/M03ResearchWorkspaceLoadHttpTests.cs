
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Application.Blueprints;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchWorkspaceLoadHttpTests
{
    private static string WorkspacePath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}/workspace";
    }

    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
            HttpClient client,
            string name,
            string identifier)
    {
        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var json = JsonSerializer.Serialize(
            new
            {
                name,
                template = identifier,
                blueprintVersion = "1.0"
            });

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                M03ResearchHttpFixture.ProjectsPath,
                json,
                token);

        Assert.Equal(
            HttpStatusCode.Created,
            response.StatusCode);

        var project =
            await response.Content
                .ReadFromJsonAsync<ResearchProjectResponse>();

        Assert.NotNull(project);

        return project!;
    }

    private static async Task<ResearchWorkspaceResponse>
        ReadWorkspaceAsync(
            HttpResponseMessage response)
    {
        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);

        Assert.True(
            response.Headers.CacheControl
                ?.NoStore == true);

        var workspace =
            await response.Content
                .ReadFromJsonAsync<ResearchWorkspaceResponse>();

        Assert.NotNull(workspace);

        return workspace!;
    }

    private static async Task AssertProjectNotFoundAsync(
        HttpResponseMessage response)
    {
        Assert.Equal(
            HttpStatusCode.NotFound,
            response.StatusCode);

        Assert.True(
            response.Headers.CacheControl
                ?.NoStore == true);

        using var document =
            JsonDocument.Parse(
                await response.Content
                    .ReadAsStringAsync());

        Assert.Equal(
            "PROJECT_NOT_FOUND",
            document.RootElement
                .GetProperty("code")
                .GetString());
    }

    private static void AssertWorkspaceMatches(
        WorkspaceSnapshot expected,
        ResearchWorkspaceContentResponse actual)
    {
        Assert.Equal(
            expected.Nodes.Count,
            actual.Nodes.Count);

        var actualNodes = actual.Nodes.ToDictionary(
            node => node.Id,
            StringComparer.Ordinal);

        foreach (var expectedNode in expected.Nodes)
        {
            Assert.True(
                actualNodes.TryGetValue(
                    expectedNode.Id,
                    out var actualNode));

            Assert.NotNull(actualNode);

            Assert.Equal(
                expectedNode.Id,
                actualNode!.Id);

            Assert.Equal(
                expectedNode.ParentId,
                actualNode.ParentId);

            Assert.Equal(
                expectedNode.Name,
                actualNode.Name);

            Assert.Equal(
                expectedNode.IsFile
                    ? "file"
                    : "folder",
                actualNode.Kind);

            Assert.Equal(
                expectedNode.Content,
                actualNode.Content);
        }
    }

    [Theory]
    [InlineData("blank", 0)]
    [InlineData("exploratory", 6)]
    [InlineData("modular", 13)]
    [InlineData("experiment", 10)]
    [InlineData("pipeline", 10)]
    public async Task PlayerCanLoadPersistedBlueprintWorkspace(
        string identifier,
        int expectedNodeCount)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var created =
            await CreateProjectAsync(
                client,
                $"Workspace {identifier}",
                identifier);

        using var response =
            await client.GetAsync(
                WorkspacePath(created.Id));

        var loaded =
            await ReadWorkspaceAsync(response);

        // Project metadata must agree with
        // the production creation response.

        Assert.Equal(
            created,
            loaded.Project);

        Assert.NotNull(
            loaded.Revision);

        Assert.Equal(
            created.CurrentRevisionId,
            loaded.Revision!.Id);

        Assert.Equal(
            created.Id,
            loaded.Revision.ProjectId);

        Assert.Equal(
            1L,
            loaded.Revision.RevisionNumber);

        Assert.Equal(
            "1.0",
            loaded.Revision.FormatVersion);

        Assert.Equal(
            expectedNodeCount + 1,
            loaded.Revision.EntryCount);

        Assert.Equal(
            expectedNodeCount,
            loaded.Workspace.Nodes.Count);

        // Compare exact node identities,
        // hierarchy, names and source contents.

        var selection =
            ResearchBlueprintSelection.Create(
                identifier,
                "1.0");

        var expectedWorkspace =
            new ResearchWorkspaceScaffoldGenerator(
                new ResearchBlueprintCatalog())
                    .Generate(selection);

        AssertWorkspaceMatches(
            expectedWorkspace,
            loaded.Workspace);

        // Independently verify the persisted
        // archive metadata.

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var archive =
            await database.SourceArchives
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.ProjectId == created.Id);

        Assert.Equal(
            archive.Digest,
            loaded.Revision.ArchiveDigest);

        Assert.Equal(
            archive.CompressedSizeBytes,
            loaded.Revision.CompressedSizeBytes);

        Assert.Equal(
            archive.UncompressedSizeBytes,
            loaded.Revision.UncompressedSizeBytes);

        // Verify that private implementation
        // details are absent from the HTTP response.

        using var document =
            JsonDocument.Parse(
                await response.Content
                    .ReadAsStringAsync());

        var root = document.RootElement;

        var projectJson =
            root.GetProperty("project");

        var revisionJson =
            root.GetProperty("revision");

        Assert.False(
            projectJson.TryGetProperty(
                "ownerUserId",
                out _));

        Assert.False(
            projectJson.TryGetProperty(
                "normalizedName",
                out _));

        Assert.False(
            revisionJson.TryGetProperty(
                "sourceArchiveId",
                out _));

        Assert.False(
            revisionJson.TryGetProperty(
                "content",
                out _));

        // Loading is read-only.
        // Repeated requests must not create revisions.

        using var repeatedResponse =
            await client.GetAsync(
                WorkspacePath(created.Id));

        var repeated =
            await ReadWorkspaceAsync(
                repeatedResponse);

        Assert.Equal(
            loaded.Project,
            repeated.Project);

        Assert.Equal(
            loaded.Revision,
            repeated.Revision);

        AssertWorkspaceMatches(
            expectedWorkspace,
            repeated.Workspace);

        Assert.Equal(
            1,
            await database.WorkspaceRevisions
                .CountAsync(revision =>
                    revision.ProjectId == created.Id));

        Assert.Equal(
            1,
            await database.SourceArchives
                .CountAsync(candidate =>
                    candidate.ProjectId == created.Id));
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
    public async Task LegacyUnsavedProjectsReturnEmptyWorkspace(
        ResearchProjectTemplate template,
        string identifier)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        Guid projectId;

        await using (var database =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            var project =
                ResearchProject.Create(
                    fixture.OwnerId,
                    $"Legacy {identifier}",
                    template,
                    DateTime.UtcNow);

            database.ResearchProjects.Add(project);

            await database.SaveChangesAsync();

            projectId = project.Id;
        }

        using var client =
            fixture.CreateOwnerClient();

        using var response =
            await client.GetAsync(
                WorkspacePath(projectId));

        var loaded =
            await ReadWorkspaceAsync(response);

        Assert.Equal(
            projectId,
            loaded.Project.Id);

        Assert.Equal(
            identifier,
            loaded.Project.Template);

        Assert.Null(
            loaded.Project.BlueprintVersion);

        Assert.Null(
            loaded.Project.CurrentRevisionId);

        Assert.Equal(
            0L,
            loaded.Project.CurrentRevisionNumber);

        Assert.Equal(
            0L,
            loaded.Project.Version);

        Assert.Null(
            loaded.Revision);

        Assert.Empty(
            loaded.Workspace.Nodes);

        using var document =
            JsonDocument.Parse(
                await response.Content
                    .ReadAsStringAsync());

        Assert.Equal(
            JsonValueKind.Null,
            document.RootElement
                .GetProperty("revision")
                .ValueKind);

        await using var verification =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(verification);

        Assert.False(
            await verification.SourceArchives
                .AnyAsync(archive =>
                    archive.ProjectId == projectId));

        Assert.False(
            await verification.WorkspaceRevisions
                .AnyAsync(revision =>
                    revision.ProjectId == projectId));
    }

    [Theory]
    [InlineData(null, "valid", 401)]
    [InlineData("ADMIN", "valid", 403)]
    [InlineData("SUPERUSER", "valid", 403)]
    [InlineData("PLAYER,ADMIN", "valid", 403)]
    [InlineData("PLAYER,SUPERUSER", "valid", 403)]
    [InlineData("PLAYER", "missing", 401)]
    [InlineData("PLAYER", "malformed", 401)]
    [InlineData("PLAYER", "empty", 401)]
    public async Task WorkspaceLoadingEnforcesPlayerAuthorization(
        string? role,
        string identityKind,
        int expectedStatus)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var owner =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                owner,
                "Protected Workspace",
                "modular");

        var claim = identityKind switch
        {
            "valid" =>
                fixture.OwnerId.ToString("D"),

            "missing" =>
                null,

            "malformed" =>
                "not-a-guid",

            "empty" =>
                Guid.Empty.ToString("D"),

            _ => throw new ArgumentOutOfRangeException(
                nameof(identityKind))
        };

        using var client =
            fixture.CreateClient(
                role,
                claim);

        using var response =
            await client.GetAsync(
                WorkspacePath(project.Id));

        Assert.Equal(
            (HttpStatusCode)expectedStatus,
            response.StatusCode);
    }

    [Fact]
    public async Task ForeignMissingAndDeletedProjectsAreIndistinguishable()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var owner =
            fixture.CreateOwnerClient();

        using var other =
            fixture.CreateOtherOwnerClient();

        var project =
            await CreateProjectAsync(
                owner,
                "Private Workspace",
                "modular");

        using var foreignResponse =
            await other.GetAsync(
                WorkspacePath(project.Id));

        using var missingResponse =
            await owner.GetAsync(
                WorkspacePath(Guid.NewGuid()));

        await AssertProjectNotFoundAsync(
            foreignResponse);

        await AssertProjectNotFoundAsync(
            missingResponse);

        var expectedError =
            await missingResponse.Content
                .ReadAsStringAsync();

        Assert.Equal(
            expectedError,
            await foreignResponse.Content
                .ReadAsStringAsync());

        // Verify the actual owner still has access.

        using var ownerResponse =
            await owner.GetAsync(
                WorkspacePath(project.Id));

        var loaded =
            await ReadWorkspaceAsync(
                ownerResponse);

        Assert.Equal(
            project.Id,
            loaded.Project.Id);

        // Soft deletion must remove workspace access
        // even though its archive remains persisted.

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(owner);

        using var deletion =
            await M03ResearchHttpFixture.SendAsync(
                owner,
                HttpMethod.Delete,
                M03ResearchHttpFixture.ProjectPath(
                    project.Id)
                    + $"?expectedVersion={project.Version}",
                csrfToken: token);

        Assert.Equal(
            HttpStatusCode.NoContent,
            deletion.StatusCode);

        using var deletedResponse =
            await owner.GetAsync(
                WorkspacePath(project.Id));

        await AssertProjectNotFoundAsync(
            deletedResponse);

        Assert.Equal(
            expectedError,
            await deletedResponse.Content
                .ReadAsStringAsync());

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        Assert.True(
            await database.SourceArchives
                .AnyAsync(archive =>
                    archive.ProjectId == project.Id));
    }

    [Fact]
    public async Task EmptyProjectIdentifierReturnsNotFound()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        using var response =
            await client.GetAsync(
                WorkspacePath(Guid.Empty));

        await AssertProjectNotFoundAsync(response);
    }

    [Fact]
    public async Task LoadingPreservesExactUserAuthoredSourceContent()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var created =
            await CreateProjectAsync(
                client,
                "Source Fidelity",
                "blank");

        // Include Unicode, indentation, Windows line
        // endings, quotes and a trailing newline.

        const string content =
            "# Analyse de volatilité\r\n"
            + "label = \"Σ — تقلب\"\r\n"
            + "if True:\r\n"
            + "    print(label)\r\n";

        var folder =
            WorkspaceNode.CreateFolder(
                "source-folder",
                null,
                "research");

        var file =
            WorkspaceNode.CreateFile(
                "source-file",
                folder.Id,
                "analyse.py",
                content);

        var workspace =
            WorkspaceSnapshot.Create(
                new[] { folder, file });

        // The PUT HTTP endpoint is not implemented yet.
        // Seed a new revision using the real workspace
        // application service.

        await using (var database =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            var service =
                new ResearchWorkspaceService(
                    database,
                    new ZipSourceArchiveReader(),
                    new ZipSourceArchiveWriter(),
                    TimeProvider.System);

            var result =
                await service.SaveOwnedAsync(
                    fixture.OwnerId,
                    created.Id,
                    new SaveResearchWorkspaceRequest(
                        created.CurrentRevisionId,
                        workspace));

            Assert.True(result.IsSuccess);
        }

        // Retrieve revision 2 through the HTTP API.

        using var response =
            await client.GetAsync(
                WorkspacePath(created.Id));

        var loaded =
            await ReadWorkspaceAsync(response);

        Assert.NotNull(
            loaded.Revision);

        Assert.Equal(
            2L,
            loaded.Revision!.RevisionNumber);

        Assert.Equal(
            2L,
            loaded.Project.Version);

        Assert.Equal(
            2L,
            loaded.Project.CurrentRevisionNumber);

        Assert.Equal(
            "blank",
            loaded.Project.Template);

        Assert.Equal(
            "1.0",
            loaded.Project.BlueprintVersion);

        AssertWorkspaceMatches(
            workspace,
            loaded.Workspace);

        var restoredFile =
            Assert.Single(
                loaded.Workspace.Nodes,
                node => node.Id == file.Id);

        Assert.Equal(
            content,
            restoredFile.Content);

        var restoredFolder =
            Assert.Single(
                loaded.Workspace.Nodes,
                node => node.Id == folder.Id);

        Assert.Null(
            restoredFolder.Content);

        Assert.Equal(
            folder.Id,
            restoredFile.ParentId);
    }
}
