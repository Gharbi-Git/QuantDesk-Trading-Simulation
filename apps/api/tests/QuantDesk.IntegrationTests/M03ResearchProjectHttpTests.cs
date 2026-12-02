
using System.Net;
using System.Text.Json;
using QuantDesk.Api.Research;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchProjectHttpTests
{
    private const string ProjectsPath =
        M03ResearchHttpFixture.ProjectsPath;

    private static string CreateBody(
        string name,
        string template = "blank",
        string blueprintVersion = "1.0")
    {
        return JsonSerializer.Serialize(
            new
            {
                name,
                template,
                blueprintVersion
            });
    }

    private static string RenameBody(
        string name,
        long expectedVersion)
    {
        return JsonSerializer.Serialize(
            new
            {
                name,
                expectedVersion
            });
    }

    private static async Task AssertErrorAsync(
        HttpResponseMessage response,
        HttpStatusCode status,
        string code)
    {
        Assert.Equal(status, response.StatusCode);

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        Assert.Equal(
            code,
            document.RootElement
                .GetProperty("code")
                .GetString());

        Assert.False(
            string.IsNullOrWhiteSpace(
                document.RootElement
                    .GetProperty("error")
                    .GetString()));
    }

    private static async Task<ResearchProjectResponse>
        ReadProjectAsync(
            HttpResponseMessage response,
            HttpStatusCode expectedStatus)
    {
        Assert.Equal(expectedStatus, response.StatusCode);

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var root = document.RootElement;

        // Public responses must not disclose
        // private persistence metadata.

        Assert.False(
            root.TryGetProperty("ownerUserId", out _));

        Assert.False(
            root.TryGetProperty("normalizedName", out _));

        Assert.False(
            root.TryGetProperty("deletedAtUtc", out _));

        Assert.False(
            root.TryGetProperty("content", out _));

        var project =
            root.Deserialize<ResearchProjectResponse>(
                new JsonSerializerOptions(
                    JsonSerializerDefaults.Web));

        Assert.NotNull(project);

        return project!;
    }

    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
            HttpClient client,
            string token,
            string name,
            string template = "blank",
            string blueprintVersion = "1.0")
    {
        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                ProjectsPath,
                CreateBody(
                    name,
                    template,
                    blueprintVersion),
                token);

        var project = await ReadProjectAsync(
            response,
            HttpStatusCode.Created);

        Assert.Equal(
            M03ResearchHttpFixture.ProjectPath(
                project.Id),
            response.Headers.Location?.OriginalString);

        // Every newly created project must have
        // an initial immutable workspace revision.

        Assert.NotEqual(Guid.Empty, project.Id);

        Assert.Equal(template, project.Template);

        Assert.Equal(
            blueprintVersion,
            project.BlueprintVersion);

        Assert.Equal(1L, project.Version);

        Assert.Equal(
            1L,
            project.CurrentRevisionNumber);

        Assert.NotNull(project.CurrentRevisionId);

        Assert.NotEqual(
            Guid.Empty,
            project.CurrentRevisionId.Value);

        return project;
    }

    private static async Task<JsonDocument>
        GetProjectListAsync(
            HttpClient client,
            string query = "")
    {
        using var response = await client.GetAsync(
            ProjectsPath + query);

        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        return JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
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
    public async Task EveryEndpointEnforcesAuthenticationAndRole(
        string? role,
        string identityKind,
        int expectedStatus)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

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
            fixture.CreateClient(role, claim);

        var path =
            M03ResearchHttpFixture.ProjectPath(
                Guid.NewGuid());

        var operations =
            new (HttpMethod Method,
                 string Path,
                 string? Body)[]
            {
                (
                    HttpMethod.Get,
                    ProjectsPath,
                    null
                ),
                (
                    HttpMethod.Post,
                    ProjectsPath,
                    CreateBody("Unauthorized")
                ),
                (
                    HttpMethod.Get,
                    path,
                    null
                ),
                (
                    HttpMethod.Patch,
                    path,
                    RenameBody("Unauthorized", 1)
                ),
                (
                    HttpMethod.Delete,
                    path + "?expectedVersion=1",
                    null
                )
            };

        foreach (var operation in operations)
        {
            using var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    operation.Method,
                    operation.Path,
                    operation.Body);

            Assert.Equal(
                (HttpStatusCode)expectedStatus,
                response.StatusCode);
        }

        // No unauthorized request may create data.

        using var owner =
            fixture.CreateOwnerClient();

        using var list =
            await GetProjectListAsync(owner);

        Assert.Equal(
            0,
            list.RootElement
                .GetProperty("items")
                .GetArrayLength());
    }

    [Fact]
    public async Task PlayerCanCompleteProjectLifecycle()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var created = await CreateProjectAsync(
            client,
            token,
            "Volatility Research",
            "modular");

        Assert.NotEqual(
            Guid.Empty,
            created.Id);

        Assert.Equal(
            "Volatility Research",
            created.Name);

        Assert.Equal(
            "modular",
            created.Template);

        Assert.Equal(
            "1.0",
            created.BlueprintVersion);

        Assert.Equal(
            1L,
            created.Version);

        Assert.Equal(
            1L,
            created.CurrentRevisionNumber);

        Assert.NotNull(
            created.CurrentRevisionId);

        Assert.NotEqual(
            Guid.Empty,
            created.CurrentRevisionId.Value);

        Assert.Equal(
            DateTimeKind.Utc,
            created.CreatedAtUtc.Kind);

        var path =
            M03ResearchHttpFixture.ProjectPath(
                created.Id);

        using (var response =
            await client.GetAsync(path))
        {
            var loaded = await ReadProjectAsync(
                response,
                HttpStatusCode.OK);

            Assert.Equal(created, loaded);

            Assert.True(
                response.Headers.CacheControl
                    ?.NoStore == true);
        }

        using (var list =
            await GetProjectListAsync(
                client,
                "?offset=0&limit=1"))
        {
            var root = list.RootElement;

            var item = Assert.Single(
                root.GetProperty("items")
                    .EnumerateArray()
                    .ToArray());

            Assert.Equal(
                created.Id,
                item.GetProperty("id").GetGuid());

            Assert.Equal(
                "modular",
                item.GetProperty("template").GetString());

            Assert.Equal(
                "1.0",
                item.GetProperty("blueprintVersion").GetString());

            Assert.Equal(
                1L,
                item.GetProperty("version").GetInt64());

            Assert.Equal(
                1L,
                item.GetProperty("currentRevisionNumber")
                    .GetInt64());

            Assert.Equal(
                created.CurrentRevisionId.Value,
                item.GetProperty("currentRevisionId")
                    .GetGuid());

            Assert.False(
                item.TryGetProperty(
                    "ownerUserId",
                    out _));

            Assert.Equal(
                0,
                root.GetProperty("offset").GetInt32());

            Assert.Equal(
                1,
                root.GetProperty("limit").GetInt32());

            Assert.False(
                root.GetProperty("hasMore").GetBoolean());
        }

        ResearchProjectResponse renamed;

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Patch,
                path,
                RenameBody(
                    "Advanced Volatility Research",
                    created.Version),
                token))
        {
            renamed = await ReadProjectAsync(
                response,
                HttpStatusCode.OK);
        }

        Assert.Equal(
            created.Id,
            renamed.Id);

        Assert.Equal(
            "Advanced Volatility Research",
            renamed.Name);

        Assert.Equal(
            2L,
            renamed.Version);

        Assert.Equal(
            created.CreatedAtUtc,
            renamed.CreatedAtUtc);

        // Renaming changes project metadata but must
        // not change the workspace revision or blueprint.

        Assert.Equal(
            created.Template,
            renamed.Template);

        Assert.Equal(
            created.BlueprintVersion,
            renamed.BlueprintVersion);

        Assert.Equal(
            created.CurrentRevisionId,
            renamed.CurrentRevisionId);

        Assert.Equal(
            created.CurrentRevisionNumber,
            renamed.CurrentRevisionNumber);

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Delete,
                path + $"?expectedVersion={renamed.Version}",
                csrfToken: token))
        {
            Assert.Equal(
                HttpStatusCode.NoContent,
                response.StatusCode);

            Assert.Empty(
                await response.Content.ReadAsByteArrayAsync());
        }

        using (var response =
            await client.GetAsync(path))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "PROJECT_NOT_FOUND");
        }

        using (var list =
            await GetProjectListAsync(client))
        {
            Assert.Equal(
                0,
                list.RootElement
                    .GetProperty("items")
                    .GetArrayLength());
        }

        using (var repeatedDelete =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Delete,
                path + $"?expectedVersion={renamed.Version + 1}",
                csrfToken: token))
        {
            await AssertErrorAsync(
                repeatedDelete,
                HttpStatusCode.NotFound,
                "PROJECT_NOT_FOUND");
        }

        // Soft deletion releases the active name.

        var replacement = await CreateProjectAsync(
            client,
            token,
            renamed.Name,
            "modular");

        Assert.NotEqual(
            created.Id,
            replacement.Id);

        Assert.NotEqual(
            created.CurrentRevisionId,
            replacement.CurrentRevisionId);

        Assert.Equal(
            1L,
            replacement.Version);

        Assert.Equal(
            1L,
            replacement.CurrentRevisionNumber);
    }

    [Fact]
    public async Task ForeignPlayerCannotReadRenameOrDeleteProject()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var owner =
            fixture.CreateOwnerClient();

        using var other =
            fixture.CreateOtherOwnerClient();

        var ownerToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(owner);

        var otherToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(other);

        var project = await CreateProjectAsync(
            owner,
            ownerToken,
            "Private Research");

        var path =
            M03ResearchHttpFixture.ProjectPath(
                project.Id);

        var missingPath =
            M03ResearchHttpFixture.ProjectPath(
                Guid.NewGuid());

        using var missing =
            await other.GetAsync(missingPath);

        using var denied =
            await other.GetAsync(path);

        await AssertErrorAsync(
            missing,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");

        await AssertErrorAsync(
            denied,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");

        // The foreign project and nonexistent project
        // have identical public error representations.

        Assert.Equal(
            await missing.Content.ReadAsStringAsync(),
            await denied.Content.ReadAsStringAsync());

        using (var rename =
            await M03ResearchHttpFixture.SendAsync(
                other,
                HttpMethod.Patch,
                path,
                RenameBody(
                    "Unauthorized Rename",
                    project.Version),
                otherToken))
        {
            await AssertErrorAsync(
                rename,
                HttpStatusCode.NotFound,
                "PROJECT_NOT_FOUND");
        }

        using (var deletion =
            await M03ResearchHttpFixture.SendAsync(
                other,
                HttpMethod.Delete,
                path + $"?expectedVersion={project.Version}",
                csrfToken: otherToken))
        {
            await AssertErrorAsync(
                deletion,
                HttpStatusCode.NotFound,
                "PROJECT_NOT_FOUND");
        }

        using (var list =
            await GetProjectListAsync(other))
        {
            Assert.Equal(
                0,
                list.RootElement
                    .GetProperty("items")
                    .GetArrayLength());
        }

        using var ownerResponse =
            await owner.GetAsync(path);

        var preserved = await ReadProjectAsync(
            ownerResponse,
            HttpStatusCode.OK);

        Assert.Equal(project, preserved);
    }

    [Fact]
    public async Task EveryMutationRequiresValidCsrfToken()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        using var other =
            fixture.CreateOtherOwnerClient();

        var validToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var foreignToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(other);

        var project = await CreateProjectAsync(
            client,
            validToken,
            "CSRF Research");

        var path =
            M03ResearchHttpFixture.ProjectPath(
                project.Id);

        var mutations =
            new (HttpMethod Method,
                 string Path,
                 string? Body)[]
            {
                (
                    HttpMethod.Post,
                    ProjectsPath,
                    CreateBody("Invalid CSRF Create")
                ),
                (
                    HttpMethod.Patch,
                    path,
                    RenameBody(
                        "Invalid CSRF Rename",
                        project.Version)
                ),
                (
                    HttpMethod.Delete,
                    path + $"?expectedVersion={project.Version}",
                    null
                )
            };

        string?[] invalidTokens =
        [
            null,
            "invalid-csrf-token",
            foreignToken
        ];

        foreach (var mutation in mutations)
        {
            foreach (var token in invalidTokens)
            {
                using var response =
                    await M03ResearchHttpFixture.SendAsync(
                        client,
                        mutation.Method,
                        mutation.Path,
                        mutation.Body,
                        token);

                await AssertErrorAsync(
                    response,
                    HttpStatusCode.BadRequest,
                    "INVALID_CSRF_TOKEN");
            }
        }

        // A token without its corresponding
        // antiforgery cookie must also be rejected.

        using var cookieLessClient =
            fixture.CreateOwnerClient();

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                cookieLessClient,
                HttpMethod.Post,
                ProjectsPath,
                CreateBody("Missing CSRF Cookie"),
                validToken))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.BadRequest,
                "INVALID_CSRF_TOKEN");
        }

        using var preservedResponse =
            await client.GetAsync(path);

        var preserved = await ReadProjectAsync(
            preservedResponse,
            HttpStatusCode.OK);

        Assert.Equal(project, preserved);

        using var list =
            await GetProjectListAsync(client);

        Assert.Equal(
            1,
            list.RootElement
                .GetProperty("items")
                .GetArrayLength());
    }

    [Fact]
    public async Task InvalidPayloadsAndPaginationAreRejected()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var invalidCreates = new[]
        {
            // Missing template.

            """
            {"name":"Invalid","blueprintVersion":"1.0"}
            """,

            // Unknown template.

            """
            {"name":"Invalid","template":"UNKNOWN","blueprintVersion":"1.0"}
            """,

            // Incorrect template casing.

            """
            {"name":"Invalid","template":"Options","blueprintVersion":"1.0"}
            """,

            """
            {"name":"Invalid","template":"MODULAR","blueprintVersion":"1.0"}
            """,

            // Incorrect template JSON type.

            """
            {"name":"Invalid","template":1,"blueprintVersion":"1.0"}
            """,

            // Invalid project names with valid blueprints.

            """
            {"name":" ","template":"blank","blueprintVersion":"1.0"}
            """,

            """
            {"name":"Invalid/Name","template":"blank","blueprintVersion":"1.0"}
            """,

            // Missing blueprint version.

            """
            {"name":"Research","template":"blank"}
            """,

            // Null blueprint version.

            """
            {"name":"Research","template":"blank","blueprintVersion":null}
            """,

            // Unsupported blueprint version.

            """
            {"name":"Research","template":"modular","blueprintVersion":"2.0"}
            """,

            // Empty blueprint version.

            """
            {"name":"Research","template":"modular","blueprintVersion":""}
            """,

            // Incorrect blueprint version JSON type.

            """
            {"name":"Research","template":"modular","blueprintVersion":1}
            """,

            // Retired blueprint identifiers.

            """
            {"name":"Research","template":"momentum","blueprintVersion":"1.0"}
            """,

            """
            {"name":"Research","template":"options","blueprintVersion":"1.0"}
            """,

            // Attempt to inject an untrusted owner.

            JsonSerializer.Serialize(
                new
                {
                    name = "Injected Owner",
                    template = "blank",
                    blueprintVersion = "1.0",
                    ownerUserId = fixture.OtherOwnerId
                }),

            // Attempt to inject persistence metadata.

            JsonSerializer.Serialize(
                new
                {
                    name = "Injected Revision",
                    template = "blank",
                    blueprintVersion = "1.0",
                    currentRevisionId = Guid.NewGuid()
                }),

            // Malformed JSON.

            """{"name":"Malformed","template":"""
        };

        foreach (var body in invalidCreates)
        {
            using var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    ProjectsPath,
                    body,
                    token);

            Assert.Equal(
                HttpStatusCode.BadRequest,
                response.StatusCode);
        }

        var project = await CreateProjectAsync(
            client,
            token,
            "Valid Research");

        var path =
            M03ResearchHttpFixture.ProjectPath(
                project.Id);

        var invalidRenames = new[]
        {
            """{"name":"Missing Version"}""",

            """{"name":"Null Version","expectedVersion":null}""",

            """{"name":"Negative","expectedVersion":-1}""",

            """{"name":"Wrong Type","expectedVersion":"1"}""",

            RenameBody(
                " ",
                project.Version),

            JsonSerializer.Serialize(
                new
                {
                    name = "Injected Owner",
                    expectedVersion = project.Version,
                    ownerUserId = fixture.OtherOwnerId
                }),

            // Blueprint provenance cannot be changed
            // through a project rename request.

            JsonSerializer.Serialize(
                new
                {
                    name = "Injected Blueprint",
                    expectedVersion = project.Version,
                    template = "pipeline"
                }),

            JsonSerializer.Serialize(
                new
                {
                    name = "Injected Blueprint Version",
                    expectedVersion = project.Version,
                    blueprintVersion = "2.0"
                })
        };

        foreach (var body in invalidRenames)
        {
            using var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Patch,
                    path,
                    body,
                    token);

            Assert.Equal(
                HttpStatusCode.BadRequest,
                response.StatusCode);
        }

        foreach (var query in new[]
        {
            "",
            "?expectedVersion=-1",
            "?expectedVersion=invalid"
        })
        {
            using var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Delete,
                    path + query,
                    csrfToken: token);

            Assert.Equal(
                HttpStatusCode.BadRequest,
                response.StatusCode);
        }

        foreach (var query in new[]
        {
            "?offset=-1",
            "?limit=0",
            "?limit=101",
            "?limit=invalid"
        })
        {
            using var response =
                await client.GetAsync(
                    ProjectsPath + query);

            Assert.Equal(
                HttpStatusCode.BadRequest,
                response.StatusCode);
        }

        using var list =
            await GetProjectListAsync(client);

        Assert.Equal(
            1,
            list.RootElement
                .GetProperty("items")
                .GetArrayLength());

        using var preservedResponse =
            await client.GetAsync(path);

        var preserved = await ReadProjectAsync(
            preservedResponse,
            HttpStatusCode.OK);

        Assert.Equal(project, preserved);
    }

    [Fact]
    public async Task DuplicateNamesReturnOwnerScopedConflict()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        using var other =
            fixture.CreateOtherOwnerClient();

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var otherToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(other);

        var first = await CreateProjectAsync(
            client,
            token,
            "Factor Research",
            "modular");

        Assert.Equal(
            "modular",
            first.Template);

        Assert.Equal(
            "1.0",
            first.BlueprintVersion);

        using (var duplicate =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                ProjectsPath,
                CreateBody(
                    "FACTOR RESEARCH",
                    "experiment"),
                token))
        {
            await AssertErrorAsync(
                duplicate,
                HttpStatusCode.Conflict,
                "PROJECT_NAME_CONFLICT");
        }

        // Another owner may use the same project name.

        var foreign = await CreateProjectAsync(
            other,
            otherToken,
            "Factor Research");

        Assert.NotEqual(
            first.Id,
            foreign.Id);

        Assert.NotEqual(
            first.CurrentRevisionId,
            foreign.CurrentRevisionId);

        var second = await CreateProjectAsync(
            client,
            token,
            "Second Research");

        var secondPath =
            M03ResearchHttpFixture.ProjectPath(
                second.Id);

        using (var conflict =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Patch,
                secondPath,
                RenameBody(
                    "Factor Research",
                    second.Version),
                token))
        {
            await AssertErrorAsync(
                conflict,
                HttpStatusCode.Conflict,
                "PROJECT_NAME_CONFLICT");
        }

        using var response =
            await client.GetAsync(secondPath);

        var preserved = await ReadProjectAsync(
            response,
            HttpStatusCode.OK);

        Assert.Equal(second, preserved);
    }

    [Fact]
    public async Task StaleRenameAndDeleteReturnVersionConflict()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var first =
            fixture.CreateOwnerClient();

        using var second =
            fixture.CreateOwnerClient();

        var firstToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(first);

        var secondToken =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(second);

        var original = await CreateProjectAsync(
            first,
            firstToken,
            "Original Research",
            "experiment");

        Assert.Equal(
            1L,
            original.Version);

        Assert.Equal(
            1L,
            original.CurrentRevisionNumber);

        var path =
            M03ResearchHttpFixture.ProjectPath(
                original.Id);

        // Simulate another browser tab loading
        // the same original project version.

        using (var response =
            await second.GetAsync(path))
        {
            var loaded = await ReadProjectAsync(
                response,
                HttpStatusCode.OK);

            Assert.Equal(original, loaded);
        }

        ResearchProjectResponse winner;

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                first,
                HttpMethod.Patch,
                path,
                RenameBody(
                    "Winning Research",
                    original.Version),
                firstToken))
        {
            winner = await ReadProjectAsync(
                response,
                HttpStatusCode.OK);
        }

        Assert.Equal(
            2L,
            winner.Version);

        Assert.Equal(
            original.CurrentRevisionId,
            winner.CurrentRevisionId);

        Assert.Equal(
            original.CurrentRevisionNumber,
            winner.CurrentRevisionNumber);

        Assert.Equal(
            original.Template,
            winner.Template);

        Assert.Equal(
            original.BlueprintVersion,
            winner.BlueprintVersion);

        using (var stale =
            await M03ResearchHttpFixture.SendAsync(
                second,
                HttpMethod.Patch,
                path,
                RenameBody(
                    "Stale Research",
                    original.Version),
                secondToken))
        {
            await AssertErrorAsync(
                stale,
                HttpStatusCode.Conflict,
                "PROJECT_VERSION_CONFLICT");
        }

        using (var staleDelete =
            await M03ResearchHttpFixture.SendAsync(
                second,
                HttpMethod.Delete,
                path + $"?expectedVersion={original.Version}",
                csrfToken: secondToken))
        {
            await AssertErrorAsync(
                staleDelete,
                HttpStatusCode.Conflict,
                "PROJECT_VERSION_CONFLICT");
        }

        using var finalResponse =
            await first.GetAsync(path);

        var persisted = await ReadProjectAsync(
            finalResponse,
            HttpStatusCode.OK);

        Assert.Equal(winner, persisted);

        Assert.Equal(
            "Winning Research",
            persisted.Name);
    }
}
