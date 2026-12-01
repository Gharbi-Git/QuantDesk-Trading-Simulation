
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchWorkspaceSaveHttpTests
{
    private static string WorkspacePath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}/workspace";
    }

    private static object FileNode(
        string id,
        string name,
        string content,
        string? parentId = null)
    {
        return new
        {
            id,
            parentId,
            name,
            kind = "file",
            content
        };
    }

    private static object FolderNode(
        string id,
        string name,
        string? parentId = null)
    {
        return new
        {
            id,
            parentId,
            name,
            kind = "folder",
            content = (string?)null
        };
    }

    private static string SaveBody(
        Guid? expectedRevisionId,
        params object[] nodes)
    {
        return JsonSerializer.Serialize(
            new
            {
                expectedRevisionId,
                workspace = new
                {
                    nodes
                }
            });
    }

    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
            HttpClient client,
            string name,
            string template = "blank")
    {
        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var body = JsonSerializer.Serialize(
            new
            {
                name,
                template,
                blueprintVersion = "1.0"
            });

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                M03ResearchHttpFixture.ProjectsPath,
                body,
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

    private static Task<HttpResponseMessage> PutAsync(
        HttpClient client,
        Guid projectId,
        string? token,
        Guid? expectedRevisionId,
        params object[] nodes)
    {
        return M03ResearchHttpFixture.SendAsync(
            client,
            HttpMethod.Put,
            WorkspacePath(projectId),
            SaveBody(expectedRevisionId, nodes),
            token);
    }

    private static async Task<ResearchWorkspaceSaveResponse>
        ReadSaveAsync(HttpResponseMessage response)
    {
        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        var result =
            await response.Content
                .ReadFromJsonAsync<
                    ResearchWorkspaceSaveResponse>();

        Assert.NotNull(result);

        return result!;
    }

    private static async Task<ResearchWorkspaceResponse>
        LoadAsync(
            HttpClient client,
            Guid projectId)
    {
        using var response =
            await client.GetAsync(
                WorkspacePath(projectId));

        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);

        var result =
            await response.Content
                .ReadFromJsonAsync<
                    ResearchWorkspaceResponse>();

        Assert.NotNull(result);

        return result!;
    }

    private static async Task AssertErrorAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        Assert.Equal(
            expectedStatus,
            response.StatusCode);

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        using var document =
            JsonDocument.Parse(
                await response.Content
                    .ReadAsStringAsync());

        Assert.Equal(
            expectedCode,
            document.RootElement
                .GetProperty("code")
                .GetString());
    }

    private static async Task AssertPersistenceCountsAsync(
        Guid projectId,
        int expectedRevisions,
        int expectedArchives)
    {
        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        Assert.Equal(
            expectedRevisions,
            await database.WorkspaceRevisions
                .CountAsync(revision =>
                    revision.ProjectId == projectId));

        Assert.Equal(
            expectedArchives,
            await database.SourceArchives
                .CountAsync(archive =>
                    archive.ProjectId == projectId));
    }

    [Fact]
    public async Task SavingCreatesRevisionAndIdenticalSaveIsNoOp()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "Workspace Save");

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        const string source =
            "# Volatilité\r\n"
            + "label = \"Σ — تقلب\"\r\n"
            + "print(label)\r\n";

        var folder =
            FolderNode("research-folder", "research");

        var file =
            FileNode(
                "research-file",
                "main.py",
                source,
                "research-folder");

        using var response =
            await PutAsync(
                client,
                project.Id,
                token,
                project.CurrentRevisionId,
                folder,
                file);

        var saved =
            await ReadSaveAsync(response);

        Assert.True(
            saved.CreatedNewRevision);

        Assert.Equal(
            2L,
            saved.Project.Version);

        Assert.Equal(
            2L,
            saved.Project.CurrentRevisionNumber);

        Assert.Equal(
            2L,
            saved.Revision.RevisionNumber);

        Assert.Equal(
            saved.Revision.Id,
            saved.Project.CurrentRevisionId);

        Assert.NotEqual(
            project.CurrentRevisionId,
            saved.Project.CurrentRevisionId);

        Assert.Equal(
            "blank",
            saved.Project.Template);

        Assert.Equal(
            "1.0",
            saved.Project.BlueprintVersion);

        var loaded =
            await LoadAsync(
                client,
                project.Id);

        Assert.Equal(
            saved.Project,
            loaded.Project);

        Assert.Equal(
            saved.Revision,
            loaded.Revision);

        Assert.Equal(
            2,
            loaded.Workspace.Nodes.Count);

        var restoredFile =
            Assert.Single(
                loaded.Workspace.Nodes,
                node => node.Id == "research-file");

        Assert.Equal(
            source,
            restoredFile.Content);

        Assert.Equal(
            "research-folder",
            restoredFile.ParentId);

        var restoredFolder =
            Assert.Single(
                loaded.Workspace.Nodes,
                node => node.Id == "research-folder");

        Assert.Null(
            restoredFolder.Content);

        // Node ordering is not a meaningful
        // workspace modification.

        using var repeatedResponse =
            await PutAsync(
                client,
                project.Id,
                token,
                saved.Revision.Id,
                file,
                folder);

        var repeated =
            await ReadSaveAsync(repeatedResponse);

        Assert.False(
            repeated.CreatedNewRevision);

        Assert.Equal(
            saved.Project,
            repeated.Project);

        Assert.Equal(
            saved.Revision,
            repeated.Revision);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 2,
            expectedArchives: 2);
    }

    [Fact]
    public async Task LegacyProjectCanSaveFirstRevision()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        Guid projectId;

        await using (var database =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            var legacy =
                ResearchProject.Create(
                    fixture.OwnerId,
                    "Legacy Workspace",
                    ResearchProjectTemplate.Momentum,
                    DateTime.UtcNow);

            database.ResearchProjects.Add(legacy);

            await database.SaveChangesAsync();

            projectId = legacy.Id;
        }

        using var client =
            fixture.CreateOwnerClient();

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        using var response =
            await PutAsync(
                client,
                projectId,
                token,
                null,
                FileNode(
                    "legacy-main",
                    "main.py",
                    "print('research')\n"));

        var saved =
            await ReadSaveAsync(response);

        Assert.True(
            saved.CreatedNewRevision);

        Assert.Equal(
            1L,
            saved.Project.Version);

        Assert.Equal(
            1L,
            saved.Project.CurrentRevisionNumber);

        Assert.Equal(
            "momentum",
            saved.Project.Template);

        Assert.Null(
            saved.Project.BlueprintVersion);

        await AssertPersistenceCountsAsync(
            projectId,
            expectedRevisions: 1,
            expectedArchives: 1);
    }

    [Fact]
    public async Task StaleRevisionCannotOverwriteWinningWorkspace()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var first =
            fixture.CreateOwnerClient();

        using var second =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                first,
                "Concurrent Editors");

        var firstToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(first);

        var secondToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(second);

        var originalRevision =
            project.CurrentRevisionId;

        using var winningResponse =
            await PutAsync(
                first,
                project.Id,
                firstToken,
                originalRevision,
                FileNode(
                    "main",
                    "main.py",
                    "winner = True\n"));

        var winner =
            await ReadSaveAsync(winningResponse);

        using var staleResponse =
            await PutAsync(
                second,
                project.Id,
                secondToken,
                originalRevision,
                FileNode(
                    "main",
                    "main.py",
                    "winner = False\n"));

        await AssertErrorAsync(
            staleResponse,
            HttpStatusCode.Conflict,
            "WORKSPACE_REVISION_CONFLICT");

        // Null is valid only for a workspace that
        // has never had a saved revision.

        using var nullRevisionResponse =
            await PutAsync(
                second,
                project.Id,
                secondToken,
                null);

        await AssertErrorAsync(
            nullRevisionResponse,
            HttpStatusCode.Conflict,
            "WORKSPACE_REVISION_CONFLICT");

        var loaded =
            await LoadAsync(
                first,
                project.Id);

        Assert.Equal(
            winner.Revision.Id,
            loaded.Revision!.Id);

        var file =
            Assert.Single(
                loaded.Workspace.Nodes);

        Assert.Equal(
            "winner = True\n",
            file.Content);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 2,
            expectedArchives: 2);
    }

    [Fact]
    public async Task ForeignMissingAndDeletedProjectsCannotBeSaved()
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
                "Private Workspace");

        var ownerToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(owner);

        var otherToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(other);

        var node =
            FileNode(
                "unauthorized-file",
                "main.py",
                "unauthorized = True\n");

        using var foreign =
            await PutAsync(
                other,
                project.Id,
                otherToken,
                project.CurrentRevisionId,
                node);

        using var missing =
            await PutAsync(
                owner,
                Guid.NewGuid(),
                ownerToken,
                project.CurrentRevisionId,
                node);

        await AssertErrorAsync(
            foreign,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");

        await AssertErrorAsync(
            missing,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");

        Assert.Equal(
            await missing.Content.ReadAsStringAsync(),
            await foreign.Content.ReadAsStringAsync());

        using var deletion =
            await M03ResearchHttpFixture.SendAsync(
                owner,
                HttpMethod.Delete,
                M03ResearchHttpFixture.ProjectPath(
                    project.Id)
                    + $"?expectedVersion={project.Version}",
                csrfToken: ownerToken);

        Assert.Equal(
            HttpStatusCode.NoContent,
            deletion.StatusCode);

        using var deleted =
            await PutAsync(
                owner,
                project.Id,
                ownerToken,
                project.CurrentRevisionId,
                node);

        await AssertErrorAsync(
            deleted,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");

        Assert.Equal(
            await missing.Content.ReadAsStringAsync(),
            await deleted.Content.ReadAsStringAsync());

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 1,
            expectedArchives: 1);
    }

    [Fact]
    public async Task SavingRequiresValidAntiforgeryToken()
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
                "CSRF Workspace");

        var ownerToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(owner);

        var foreignToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(other);

        string?[] invalidTokens =
        [
            null,
            "invalid-token",
            foreignToken
        ];

        foreach (var token in invalidTokens)
        {
            using var response =
                await PutAsync(
                    owner,
                    project.Id,
                    token,
                    project.CurrentRevisionId,
                    FileNode(
                        "main",
                        "main.py",
                        "print('invalid')"));

            await AssertErrorAsync(
                response,
                HttpStatusCode.BadRequest,
                "INVALID_CSRF_TOKEN");
        }

        using var cookieLess =
            fixture.CreateOwnerClient();

        using var cookieLessResponse =
            await PutAsync(
                cookieLess,
                project.Id,
                ownerToken,
                project.CurrentRevisionId);

        await AssertErrorAsync(
            cookieLessResponse,
            HttpStatusCode.BadRequest,
            "INVALID_CSRF_TOKEN");

        var preserved =
            await LoadAsync(
                owner,
                project.Id);

        Assert.Equal(
            project,
            preserved.Project);

        Assert.Empty(
            preserved.Workspace.Nodes);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 1,
            expectedArchives: 1);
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
    public async Task SavingEnforcesPlayerAuthorization(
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
                "Protected Save");

        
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
            await PutAsync(
                client,
                project.Id,
                null,
                project.CurrentRevisionId,
                FileNode(
                    "main",
                    "main.py",
                    "unauthorized = True\n"));

        Assert.Equal(
            (HttpStatusCode)expectedStatus,
            response.StatusCode);

        var preserved =
            await LoadAsync(
                owner,
                project.Id);

        Assert.Equal(
            project,
            preserved.Project);

        Assert.Empty(
            preserved.Workspace.Nodes);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 1,
            expectedArchives: 1);
    }

    [Fact]
    public async Task InvalidWorkspaceRequestsAreRejectedWithoutPersistence()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "Invalid Workspace Requests");

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var revisionId =
            project.CurrentRevisionId!.Value
                .ToString("D");

        var invalidBodies = new[]
        {
            // Missing expected revision.

            """
            {"workspace":{"nodes":[]}}
            """,

            // Missing workspace.

            """
            {"expectedRevisionId":"REVISION"}
            """,

            // Null workspace.

            """
            {"expectedRevisionId":"REVISION","workspace":null}
            """,

            // Missing nodes.

            """
            {"expectedRevisionId":"REVISION","workspace":{}}
            """,

            // Null nodes.

            """
            {"expectedRevisionId":"REVISION","workspace":{"nodes":null}}
            """,

            // Incorrect revision identifier.

            """
            {"expectedRevisionId":"not-a-guid","workspace":{"nodes":[]}}
            """,

            // Empty revision identifier.

            """
            {"expectedRevisionId":"00000000-0000-0000-0000-000000000000","workspace":{"nodes":[]}}
            """,

            // Unknown top-level property.

            """
            {"expectedRevisionId":"REVISION","workspace":{"nodes":[]},"ownerUserId":"injected"}
            """,

            // Unknown workspace property.

            """
            {"expectedRevisionId":"REVISION","workspace":{"nodes":[],"archive":"injected"}}
            """,

            // Duplicate revision property.

            """
            {"expectedRevisionId":"REVISION","expectedRevisionId":null,"workspace":{"nodes":[]}}
            """,

            // Duplicate nodes property.

            """
            {"expectedRevisionId":"REVISION","workspace":{"nodes":[],"nodes":[]}}
            """,

            // Incorrect property casing.

            """
            {"ExpectedRevisionId":"REVISION","workspace":{"nodes":[]}}
            """,

            // Null workspace node.

            """
            {"expectedRevisionId":"REVISION","workspace":{"nodes":[null]}}
            """,

            // Missing explicit parentId.

            """
            {
              "expectedRevisionId":"REVISION",
              "workspace":{
                "nodes":[
                  {
                    "id":"main",
                    "name":"main.py",
                    "kind":"file",
                    "content":"print(1)"
                  }
                ]
              }
            }
            """,

            // Missing explicit content.

            """
            {
              "expectedRevisionId":"REVISION",
              "workspace":{
                "nodes":[
                  {
                    "id":"folder",
                    "parentId":null,
                    "name":"research",
                    "kind":"folder"
                  }
                ]
              }
            }
            """,

            // Unknown node property.

            """
            {
              "expectedRevisionId":"REVISION",
              "workspace":{
                "nodes":[
                  {
                    "id":"main",
                    "parentId":null,
                    "name":"main.py",
                    "kind":"file",
                    "content":"print(1)",
                    "physicalPath":"injected"
                  }
                ]
              }
            }
            """,

            // Duplicate node identifier property.

            """
            {
              "expectedRevisionId":"REVISION",
              "workspace":{
                "nodes":[
                  {
                    "id":"main",
                    "id":"other",
                    "parentId":null,
                    "name":"main.py",
                    "kind":"file",
                    "content":"print(1)"
                  }
                ]
              }
            }
            """,

            // Unknown node kind.

            SaveBody(
                project.CurrentRevisionId,
                new
                {
                    id = "main",
                    parentId = (string?)null,
                    name = "main.py",
                    kind = "binary",
                    content = "invalid"
                }),

            // Node kinds are case-sensitive.

            SaveBody(
                project.CurrentRevisionId,
                new
                {
                    id = "main",
                    parentId = (string?)null,
                    name = "main.py",
                    kind = "FILE",
                    content = "invalid"
                }),

            // Files cannot have null content.

            SaveBody(
                project.CurrentRevisionId,
                new
                {
                    id = "main",
                    parentId = (string?)null,
                    name = "main.py",
                    kind = "file",
                    content = (string?)null
                }),

            // Folders cannot have source content.

            SaveBody(
                project.CurrentRevisionId,
                new
                {
                    id = "folder",
                    parentId = (string?)null,
                    name = "research",
                    kind = "folder",
                    content = "invalid"
                }),

            // Invalid node identifier.

            SaveBody(
                project.CurrentRevisionId,
                FileNode(
                    "",
                    "main.py",
                    "print(1)")),

            // Path traversal attempt.

            SaveBody(
                project.CurrentRevisionId,
                FileNode(
                    "main",
                    "../main.py",
                    "print(1)")),

            // Absolute filesystem path.

            SaveBody(
                project.CurrentRevisionId,
                FileNode(
                    "main",
                    "/main.py",
                    "print(1)")),

            // Windows reserved filename.

            SaveBody(
                project.CurrentRevisionId,
                FileNode(
                    "main",
                    "CON.py",
                    "print(1)")),

            // Duplicate node identities.

            SaveBody(
                project.CurrentRevisionId,
                FileNode(
                    "duplicate",
                    "first.py",
                    "print(1)"),

                FileNode(
                    "duplicate",
                    "second.py",
                    "print(2)")),

            // Case-insensitive path collision.

            SaveBody(
                project.CurrentRevisionId,
                FileNode(
                    "first",
                    "main.py",
                    "print(1)"),

                FileNode(
                    "second",
                    "MAIN.py",
                    "print(2)")),

            // Missing parent folder.

            SaveBody(
                project.CurrentRevisionId,
                FileNode(
                    "main",
                    "main.py",
                    "print(1)",
                    "missing-parent")),

            // A file cannot be a parent.

            SaveBody(
                project.CurrentRevisionId,
                FileNode(
                    "parent-file",
                    "parent.py",
                    "print(1)"),

                FileNode(
                    "child-file",
                    "child.py",
                    "print(2)",
                    "parent-file")),

            // Self-referencing folder.

            SaveBody(
                project.CurrentRevisionId,
                FolderNode(
                    "folder",
                    "research",
                    "folder")),

            // Cyclic folder relationships.

            SaveBody(
                project.CurrentRevisionId,
                FolderNode(
                    "first",
                    "first",
                    "second"),

                FolderNode(
                    "second",
                    "second",
                    "first")),

            // Too many workspace nodes.

            SaveBody(
                project.CurrentRevisionId,
                Enumerable.Range(0, 512)
                    .Select(index =>
                        FileNode(
                            $"file-{index}",
                            $"file_{index}.py",
                            ""))
                    .ToArray()),

            // Individual source file limit exceeded.

            SaveBody(
                project.CurrentRevisionId,
                FileNode(
                    "oversized",
                    "oversized.py",
                    new string(
                        'x',
                        2 * 1024 * 1024 + 1))),

            // Malformed JSON.

            """{"expectedRevisionId":""",

            // JSON null is not a workspace request.

            "null",

            // Arrays are not workspace requests.

            "[]",

            // Empty request.

            ""
        };

        foreach (var invalidBody in invalidBodies)
        {
            var body = invalidBody.Replace(
                "REVISION",
                revisionId,
                StringComparison.Ordinal);

            using var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    WorkspacePath(project.Id),
                    body,
                    token);

            await AssertErrorAsync(
                response,
                HttpStatusCode.BadRequest,
                "INVALID_WORKSPACE");
        }

        var preserved =
            await LoadAsync(
                client,
                project.Id);

        Assert.Equal(
            project,
            preserved.Project);

        Assert.Empty(
            preserved.Workspace.Nodes);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 1,
            expectedArchives: 1);
    }

    [Fact]
    public async Task UnsupportedMediaTypeIsRejected()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "Unsupported Media Type");

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        using var request =
            new HttpRequestMessage(
                HttpMethod.Put,
                WorkspacePath(project.Id));

        request.Content =
            new StringContent(
                SaveBody(project.CurrentRevisionId),
                Encoding.UTF8,
                "text/plain");

        request.Headers.Add(
            "X-CSRF-TOKEN",
            token);

        using var response =
            await client.SendAsync(request);

        await AssertErrorAsync(
            response,
            HttpStatusCode.UnsupportedMediaType,
            "UNSUPPORTED_CONTENT_TYPE");

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 1,
            expectedArchives: 1);
    }

    [Fact]
    public async Task EmptyProjectIdentifierReturnsNotFound()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        using var response =
            await PutAsync(
                client,
                Guid.Empty,
                token,
                null);

        await AssertErrorAsync(
            response,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");
    }

    [Fact]
    public async Task OversizedHttpPayloadIsRejected()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "HTTP Payload Limit");

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        const int maximumRequestBytes =
            64 * 1024 * 1024;

        using var request =
            new HttpRequestMessage(
                HttpMethod.Put,
                WorkspacePath(project.Id));

        // The transport limit must reject the request
        // before attempting JSON deserialization.

        request.Content =
            new ByteArrayContent(
                new byte[maximumRequestBytes + 1]);

        request.Content.Headers.ContentType =
            new System.Net.Http.Headers
                .MediaTypeHeaderValue(
                    "application/json");

        request.Headers.Add(
            "X-CSRF-TOKEN",
            token);

        using var response =
            await client.SendAsync(request);

        await AssertErrorAsync(
            response,
            (HttpStatusCode)413,
            "WORKSPACE_REQUEST_TOO_LARGE");

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 1,
            expectedArchives: 1);
    }

    [Fact]
    public async Task ArchiveLimitFailureDoesNotCreateRevision()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "Archive Size Limit");

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        // Six files containing high-entropy Base64.
        //
        // Each file is exactly 2 MiB of ASCII text.
        // The combined source size remains within the
        // workspace domain quota, while the resulting
        // compressed archive should exceed 8 MiB.

        var random =
            new Random(2026);

        var nodes =
            new List<object>();

        for (var index = 0; index < 6; index++)
        {
            var bytes =
                new byte[1536 * 1024];

            random.NextBytes(bytes);

            var content =
                Convert.ToBase64String(bytes);

            Assert.Equal(
                2 * 1024 * 1024,
                content.Length);

            nodes.Add(
                FileNode(
                    $"large-file-{index}",
                    $"large_file_{index}.txt",
                    content));
        }

        using var response =
            await PutAsync(
                client,
                project.Id,
                token,
                project.CurrentRevisionId,
                nodes.ToArray());

        await AssertErrorAsync(
            response,
            (HttpStatusCode)413,
            "WORKSPACE_ARCHIVE_LIMIT_EXCEEDED");

        var preserved =
            await LoadAsync(
                client,
                project.Id);

        Assert.Equal(
            project,
            preserved.Project);

        Assert.Empty(
            preserved.Workspace.Nodes);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 1,
            expectedArchives: 1);
    }

    [Fact]
    public async Task WorkspaceCanBeClearedAndRepeatedEmptySaveIsNoOp()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "Clear Workspace",
                "modular");

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        // Blueprints describe the initial structure.
        // Users may remove every generated file.

        using var response =
            await PutAsync(
                client,
                project.Id,
                token,
                project.CurrentRevisionId);

        var cleared =
            await ReadSaveAsync(response);

        Assert.True(
            cleared.CreatedNewRevision);

        Assert.Equal(
            2L,
            cleared.Project.CurrentRevisionNumber);

        Assert.Equal(
            2L,
            cleared.Project.Version);

        Assert.Equal(
            "modular",
            cleared.Project.Template);

        Assert.Equal(
            "1.0",
            cleared.Project.BlueprintVersion);

        // An empty workspace still has a valid
        // manifest-only source archive.

        Assert.Equal(
            1,
            cleared.Revision.EntryCount);

        var loaded =
            await LoadAsync(
                client,
                project.Id);

        Assert.Empty(
            loaded.Workspace.Nodes);

        Assert.Equal(
            cleared.Revision,
            loaded.Revision);

        using var repeatedResponse =
            await PutAsync(
                client,
                project.Id,
                token,
                cleared.Revision.Id);

        var repeated =
            await ReadSaveAsync(
                repeatedResponse);

        Assert.False(
            repeated.CreatedNewRevision);

        Assert.Equal(
            cleared.Project,
            repeated.Project);

        Assert.Equal(
            cleared.Revision,
            repeated.Revision);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedRevisions: 2,
            expectedArchives: 2);
    }
}
