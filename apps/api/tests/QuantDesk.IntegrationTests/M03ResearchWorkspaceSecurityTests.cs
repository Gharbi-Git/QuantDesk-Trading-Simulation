
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchWorkspaceSecurityTests
{
    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus = HttpStatusCode.OK)
        where T : class
    {
        var body =
            await response.Content.ReadAsStringAsync();

        Assert.True(
            response.StatusCode == expectedStatus,
            $"Expected HTTP {(int)expectedStatus}, " +
            $"received HTTP {(int)response.StatusCode}. " +
            $"Response body: {body}");

        var result =
            JsonSerializer.Deserialize<T>(
                body,
                WebJson);

        Assert.NotNull(result);

        return result!;
    }

    private static ResearchWorkspaceNodeResponse File(
        string id,
        string name,
        string? parentId = null)
    {
        return new ResearchWorkspaceNodeResponse(
            id,
            parentId,
            name,
            "file",
            "print('research')\n");
    }

    private static ResearchWorkspaceNodeResponse Folder(
        string id,
        string name,
        string? parentId = null)
    {
        return new ResearchWorkspaceNodeResponse(
            id,
            parentId,
            name,
            "folder",
            null);
    }

    private static ResearchWorkspaceNodeResponse[]
        CreateInvalidNodes(string scenario)
    {
        return scenario switch
        {
            // A node name must be one path segment.

            "parent-traversal" =>
            [
                File("file-1", "../outside.py")
            ],

            "embedded-separator" =>
            [
                File("file-1", "nested/main.py")
            ],

            "windows-separator" =>
            [
                File("file-1", @"nested\main.py")
            ],

            "absolute-path" =>
            [
                File("file-1", "/main.py")
            ],

            // Stable node identities must be unique.

            "duplicate-node-id" =>
            [
                File("file-1", "first.py"),
                File("file-1", "second.py")
            ],

            // Sibling names must be unique.

            "duplicate-sibling-name" =>
            [
                File("file-1", "main.py"),
                File("file-2", "main.py")
            ],

            // Every non-root node requires a parent.

            "missing-parent" =>
            [
                File(
                    "file-1",
                    "main.py",
                    "missing-folder")
            ],

            // Files cannot contain child nodes.

            "file-as-parent" =>
            [
                File("file-1", "main.py"),

                File(
                    "file-2",
                    "child.py",
                    "file-1")
            ],

            // Workspace hierarchy must be acyclic.

            "self-cycle" =>
            [
                Folder(
                    "folder-1",
                    "src",
                    "folder-1")
            ],

            "multi-node-cycle" =>
            [
                Folder(
                    "folder-1",
                    "src",
                    "folder-2"),

                Folder(
                    "folder-2",
                    "models",
                    "folder-1")
            ],

            _ => throw new ArgumentOutOfRangeException(
                nameof(scenario))
        };
    }

    private static async Task<ResearchWorkspaceResponse>
        LoadWorkspaceAsync(
            HttpClient client,
            Guid projectId)
    {
        var path =
            M03ResearchHttpFixture.ProjectPath(projectId)
            + "/workspace";

        using var response =
            await client.GetAsync(path);

        return await ReadAsync<
            ResearchWorkspaceResponse>(
                response);
    }

    private static async Task AssertPersistenceUnchangedAsync(
        ResearchWorkspaceResponse original)
    {
        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var projectId = original.Project.Id;

        var project =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == projectId);

        Assert.Equal(
            original.Project.Version,
            project.Version);

        Assert.Equal(
            original.Project.CurrentRevisionId,
            project.CurrentRevisionId);

        Assert.Equal(
            original.Project.CurrentRevisionNumber,
            project.CurrentRevisionNumber);

        Assert.Equal(
            original.Project.UpdatedAtUtc,
            project.UpdatedAtUtc);

        var revisions =
            await database.WorkspaceRevisions
                .AsNoTracking()
                .Where(revision =>
                    revision.ProjectId == projectId)
                .ToArrayAsync();

        var revision = Assert.Single(revisions);

        Assert.Equal(
            original.Revision!.Id,
            revision.Id);

        var archives =
            await database.SourceArchives
                .AsNoTracking()
                .Where(archive =>
                    archive.ProjectId == projectId)
                .ToArrayAsync();

        var archive = Assert.Single(archives);

        Assert.Equal(
            revision.SourceArchiveId,
            archive.Id);

        Assert.True(
            archive.VerifyIntegrity());
    }

    [Theory]
    [InlineData("parent-traversal")]
    [InlineData("embedded-separator")]
    [InlineData("windows-separator")]
    [InlineData("absolute-path")]
    [InlineData("duplicate-node-id")]
    [InlineData("duplicate-sibling-name")]
    [InlineData("missing-parent")]
    [InlineData("file-as-parent")]
    [InlineData("self-cycle")]
    [InlineData("multi-node-cycle")]
    public async Task InvalidWorkspaceCannotModifyPersistentSource(
        string scenario)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        // Create a valid versioned project.

        var createJson =
            JsonSerializer.Serialize(
                new
                {
                    name = "Workspace Security Audit",
                    template = "modular",
                    blueprintVersion = "1.0"
                },
                WebJson);

        using var createdResponse =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                M03ResearchHttpFixture.ProjectsPath,
                createJson,
                csrf);

        var project =
            await ReadAsync<ResearchProjectResponse>(
                createdResponse,
                HttpStatusCode.Created);

        var original =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        Assert.NotNull(original.Revision);

        Assert.Equal(
            1L,
            original.Project.CurrentRevisionNumber);

        // Submit an invalid workspace structure.

        var maliciousWorkspace =
            new ResearchWorkspaceContentResponse(
                CreateInvalidNodes(scenario));

        var saveJson =
            JsonSerializer.Serialize(
                new
                {
                    expectedRevisionId =
                        original.Revision!.Id,

                    workspace = maliciousWorkspace
                },
                WebJson);

        var path =
            M03ResearchHttpFixture.ProjectPath(
                project.Id)
            + "/workspace";

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Put,
                path,
                saveJson,
                csrf);

        var error =
            await ReadAsync<ResearchProjectErrorResponse>(
                response,
                HttpStatusCode.BadRequest);

        Assert.Equal(
            "INVALID_WORKSPACE",
            error.Code);

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        // The original source remains accessible.

        var current =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        Assert.Equal(
            original.Project,
            current.Project);

        Assert.Equal(
            original.Revision,
            current.Revision);

        Assert.Equal(
            original.Workspace.Nodes
                .OrderBy(
                    node => node.Id,
                    StringComparer.Ordinal)
                .ToArray(),

            current.Workspace.Nodes
                .OrderBy(
                    node => node.Id,
                    StringComparer.Ordinal)
                .ToArray());

        // Independently verify committed database state.
        //
        // Rejection must not create an orphan archive
        // or an additional workspace revision.

        await AssertPersistenceUnchangedAsync(
            original);
    }
}
