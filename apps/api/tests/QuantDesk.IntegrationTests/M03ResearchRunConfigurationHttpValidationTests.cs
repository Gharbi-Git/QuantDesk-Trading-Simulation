
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchRunConfigurationHttpValidationTests
{
    private const int MaximumRequestBytes =
        256 * 1024;

    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    private sealed record ProjectSeed(
        ResearchProjectResponse Project,
        string MainFileId,
        string AlternativeFileId,
        string NotesFileId);

    // ---------------------------------------------------
    // HTTP and database fixture helpers
    // ---------------------------------------------------

    private static async Task WithFixtureAsync(
        Func<M03ResearchHttpFixture, Task> test)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        try
        {
            await test(fixture);
        }
        finally
        {
            // Configuration foreign keys are restrictive.
            // Remove fixture-owned configurations before
            // the shared fixture removes its projects.

            await using var database =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            var ownerId = fixture.OwnerId;
            var otherOwnerId = fixture.OtherOwnerId;

            await database.RunConfigurations
                .Where(configuration =>
                    database.ResearchProjects.Any(project =>
                        project.Id == configuration.ProjectId &&
                        (
                            project.OwnerUserId == ownerId ||
                            project.OwnerUserId == otherOwnerId
                        )))
                .ExecuteDeleteAsync();
        }
    }

    private static string CollectionPath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}"
            + "/run-configurations";
    }

    private static string DetailPath(
        Guid projectId,
        Guid configurationId)
    {
        return
            $"{CollectionPath(projectId)}/{configurationId:D}";
    }

    private static string WorkspacePath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}"
            + "/workspace";
    }

    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus)
        where T : class
    {
        Assert.Equal(
            expectedStatus,
            response.StatusCode);

        var body =
            await response.Content.ReadFromJsonAsync<T>();

        Assert.NotNull(body);

        return body!;
    }

    private static async Task AssertErrorAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        var error =
            await ReadAsync<ResearchProjectErrorResponse>(
                response,
                expectedStatus);

        Assert.Equal(
            expectedCode,
            error.Code);

        Assert.False(
            string.IsNullOrWhiteSpace(error.Error));

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);
    }

    private static async Task<ProjectSeed> CreateProjectAsync(
        HttpClient client,
        string csrf,
        string name)
    {
        var body =
            JsonSerializer.Serialize(
                new
                {
                    name,
                    template = "modular",
                    blueprintVersion = "1.0"
                },
                WebJson);

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                "/api/research/projects",
                body,
                csrf);

        var project =
            await ReadAsync<ResearchProjectResponse>(
                response,
                HttpStatusCode.Created);

        Assert.NotNull(
            project.CurrentRevisionId);

        using var workspaceResponse =
            await client.GetAsync(
                WorkspacePath(project.Id));

        var workspace =
            await ReadAsync<ResearchWorkspaceResponse>(
                workspaceResponse,
                HttpStatusCode.OK);

        var main =
            Assert.Single(
                workspace.Workspace.Nodes,
                node =>
                    node.Kind == "file" &&
                    node.Name == "main.py" &&
                    node.ParentId is null);

        var alternative =
            Assert.Single(
                workspace.Workspace.Nodes,
                node =>
                    node.Kind == "file" &&
                    node.Name == "__init__.py");

        var notes =
            Assert.Single(
                workspace.Workspace.Nodes,
                node =>
                    node.Kind == "file" &&
                    node.Name == "README.md");

        return new ProjectSeed(
            project,
            main.Id,
            alternative.Id,
            notes.Id);
    }

    private static string ConfigurationBody(
        ProjectSeed seed,
        string name,
        long? expectedVersion = null,
        string? entryPointId = null,
        Guid? revisionId = null,
        string mode = "research")
    {
        var body =
            new Dictionary<string, object?>
            {
                ["name"] = name,

                ["entryPointFileId"] =
                    entryPointId ?? seed.MainFileId,

                ["mode"] = mode,

                ["expectedRevisionId"] =
                    revisionId ?? seed.Project.CurrentRevisionId,

                ["environmentProfileId"] =
                    "python-default",

                ["resourceProfileId"] =
                    "cpu-small",

                ["parameters"] =
                    new
                    {
                        seed = 42
                    }
            };

        if (expectedVersion.HasValue)
        {
            body["expectedVersion"] =
                expectedVersion.Value;
        }

        return JsonSerializer.Serialize(
            body,
            WebJson);
    }

    private static async Task<
        ResearchRunConfigurationResponse>
        CreateConfigurationAsync(
            HttpClient client,
            string csrf,
            ProjectSeed seed,
            string name = "Original Research")
    {
        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                CollectionPath(seed.Project.Id),
                ConfigurationBody(seed, name),
                csrf);

        return await ReadAsync<
            ResearchRunConfigurationResponse>(
                response,
                HttpStatusCode.Created);
    }

    private static async Task<
        ResearchRunConfigurationListResponse>
        ListAsync(
            HttpClient client,
            Guid projectId)
    {
        using var response =
            await client.GetAsync(
                CollectionPath(projectId));

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        return await ReadAsync<
            ResearchRunConfigurationListResponse>(
                response,
                HttpStatusCode.OK);
    }

    private static async Task<
        ResearchRunConfigurationViewResponse>
        GetAsync(
            HttpClient client,
            Guid projectId,
            Guid configurationId)
    {
        using var response =
            await client.GetAsync(
                DetailPath(
                    projectId,
                    configurationId));

        return await ReadAsync<
            ResearchRunConfigurationViewResponse>(
                response,
                HttpStatusCode.OK);
    }

    private static void AssertSameConfiguration(
        ResearchRunConfigurationResponse expected,
        ResearchRunConfigurationResponse actual)
    {
        // JsonElement equality is not structural record
        // equality, so compare its JSON independently.

        Assert.True(
            JsonElement.DeepEquals(
                expected.Parameters,
                actual.Parameters));

        Assert.Equal(
            expected with
            {
                Parameters = actual.Parameters
            },
            actual);
    }

    private static async Task AssertProjectUnchangedAsync(
        HttpClient client,
        ResearchProjectResponse original)
    {
        using var response =
            await client.GetAsync(
                WorkspacePath(original.Id));

        var workspace =
            await ReadAsync<ResearchWorkspaceResponse>(
                response,
                HttpStatusCode.OK);

        Assert.Equal(
            original,
            workspace.Project);

        Assert.Equal(
            original.CurrentRevisionId,
            workspace.Revision?.Id);

        Assert.Equal(
            original.CurrentRevisionNumber,
            workspace.Revision?.RevisionNumber);
    }

    private static string AddProperty(
        string json,
        string property)
    {
        return json[..^1]
            + ","
            + property
            + "}";
    }

    // ---------------------------------------------------
    // Authentication and role protection
    // ---------------------------------------------------

    [Theory]
    [InlineData(null, null, 401)]
    [InlineData("ADMIN", "owner", 403)]
    [InlineData("SUPERUSER", "owner", 403)]
    [InlineData("PLAYER,ADMIN", "owner", 403)]
    [InlineData("PLAYER,SUPERUSER", "owner", 403)]
    [InlineData("PLAYER", null, 401)]
    [InlineData("PLAYER", "not-a-guid", 401)]
    [InlineData(
        "PLAYER",
        "00000000-0000-0000-0000-000000000000",
        401)]
    public Task AllRoutesRequireEligiblePlayerIdentity(
        string? role,
        string? claim,
        int expectedStatus)
    {
        return WithFixtureAsync(async fixture =>
        {
            var userClaim =
                claim == "owner"
                    ? fixture.OwnerId.ToString("D")
                    : claim;

            using var client =
                fixture.CreateClient(
                    role,
                    userClaim);

            var projectId = Guid.NewGuid();
            var configurationId = Guid.NewGuid();

            var collection =
                CollectionPath(projectId);

            var detail =
                DetailPath(
                    projectId,
                    configurationId);

            var requests =
                new[]
                {
                    (
                        HttpMethod.Get,
                        collection
                    ),
                    (
                        HttpMethod.Get,
                        detail
                    ),
                    (
                        HttpMethod.Post,
                        collection
                    ),
                    (
                        HttpMethod.Put,
                        detail
                    ),
                    (
                        HttpMethod.Delete,
                        $"{detail}?expectedVersion=0"
                    )
                };

            foreach (var (method, path) in requests)
            {
                var json =
                    method == HttpMethod.Post ||
                    method == HttpMethod.Put
                        ? "{}"
                        : null;

                using var response =
                    await M03ResearchHttpFixture.SendAsync(
                        client,
                        method,
                        path,
                        json);

                Assert.Equal(
                    (HttpStatusCode)expectedStatus,
                    response.StatusCode);
            }
        });
    }

    // ---------------------------------------------------
    // Ownership, project isolation and soft deletion
    // ---------------------------------------------------

    [Fact]
    public Task RoutesEnforceOwnershipAndProjectScope()
    {
        return WithFixtureAsync(async fixture =>
        {
            using var owner =
                fixture.CreateOwnerClient();

            using var other =
                fixture.CreateOtherOwnerClient();

            var ownerCsrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(owner);

            var otherCsrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(other);

            var first =
                await CreateProjectAsync(
                    owner,
                    ownerCsrf,
                    "Private Configuration Project");

            var second =
                await CreateProjectAsync(
                    owner,
                    ownerCsrf,
                    "Second Configuration Project");

            var configuration =
                await CreateConfigurationAsync(
                    owner,
                    ownerCsrf,
                    first);

            var collection =
                CollectionPath(first.Project.Id);

            var detail =
                DetailPath(
                    first.Project.Id,
                    configuration.Id);

            using (var response =
                await other.GetAsync(collection))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            using (var response =
                await other.GetAsync(detail))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "RUN_CONFIGURATION_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    other,
                    HttpMethod.Post,
                    collection,
                    ConfigurationBody(
                        first,
                        "Foreign Creation"),
                    otherCsrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    other,
                    HttpMethod.Put,
                    detail,
                    ConfigurationBody(
                        first,
                        "Foreign Update",
                        configuration.Version),
                    otherCsrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    other,
                    HttpMethod.Delete,
                    $"{detail}?expectedVersion={configuration.Version}",
                    null,
                    otherCsrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            // Owning both projects does not allow a
            // configuration ID to be moved between them.

            var mismatchedDetail =
                DetailPath(
                    second.Project.Id,
                    configuration.Id);

            using (var response =
                await owner.GetAsync(mismatchedDetail))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "RUN_CONFIGURATION_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    owner,
                    HttpMethod.Put,
                    mismatchedDetail,
                    ConfigurationBody(
                        second,
                        "Cross Project Update",
                        configuration.Version),
                    ownerCsrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "RUN_CONFIGURATION_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    owner,
                    HttpMethod.Delete,
                    $"{mismatchedDetail}?expectedVersion={configuration.Version}",
                    null,
                    ownerCsrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "RUN_CONFIGURATION_NOT_FOUND");
            }

            var retained =
                await GetAsync(
                    owner,
                    first.Project.Id,
                    configuration.Id);

            AssertSameConfiguration(
                configuration,
                retained.Configuration);

            Assert.Empty(
                (await ListAsync(
                    owner,
                    second.Project.Id)).Items);

            // Soft-delete the parent research project.

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    owner,
                    HttpMethod.Delete,
                    $"{M03ResearchHttpFixture.ProjectPath(first.Project.Id)}"
                    + $"?expectedVersion={first.Project.Version}",
                    null,
                    ownerCsrf))
            {
                Assert.Equal(
                    HttpStatusCode.NoContent,
                    response.StatusCode);
            }

            using (var response =
                await owner.GetAsync(collection))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            using (var response =
                await owner.GetAsync(detail))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "RUN_CONFIGURATION_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    owner,
                    HttpMethod.Post,
                    collection,
                    ConfigurationBody(
                        first,
                        "Deleted Project Creation"),
                    ownerCsrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    owner,
                    HttpMethod.Put,
                    detail,
                    ConfigurationBody(
                        first,
                        "Deleted Project Update",
                        configuration.Version),
                    ownerCsrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    owner,
                    HttpMethod.Delete,
                    $"{detail}?expectedVersion={configuration.Version}",
                    null,
                    ownerCsrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            // Parent soft deletion preserves its
            // configuration record in PostgreSQL.

            await using var database =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            var persisted =
                await database.RunConfigurations
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.Id == configuration.Id);

            Assert.Equal(
                configuration.Name,
                persisted.Name);

            Assert.Equal(
                configuration.Version,
                persisted.Version);
        });
    }

    // ---------------------------------------------------
    // CSRF protection
    // ---------------------------------------------------

    [Fact]
    public Task AllMutationsRequireValidCsrfTokens()
    {
        return WithFixtureAsync(async fixture =>
        {
            using var client =
                fixture.CreateOwnerClient();

            var csrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            var project =
                await CreateProjectAsync(
                    client,
                    csrf,
                    "CSRF Configuration Research");

            var original =
                await CreateConfigurationAsync(
                    client,
                    csrf,
                    project);

            var collection =
                CollectionPath(project.Project.Id);

            var detail =
                DetailPath(
                    project.Project.Id,
                    original.Id);

            string?[] rejectedTokens =
            [
                null,
                "invalid-csrf-token"
            ];

            foreach (var rejectedToken in rejectedTokens)
            {
                using (var response =
                    await M03ResearchHttpFixture.SendAsync(
                        client,
                        HttpMethod.Post,
                        collection,
                        ConfigurationBody(
                            project,
                            "Rejected Creation"),
                        rejectedToken))
                {
                    await AssertErrorAsync(
                        response,
                        HttpStatusCode.BadRequest,
                        "INVALID_CSRF_TOKEN");
                }

                using (var response =
                    await M03ResearchHttpFixture.SendAsync(
                        client,
                        HttpMethod.Put,
                        detail,
                        ConfigurationBody(
                            project,
                            "Rejected Update",
                            original.Version),
                        rejectedToken))
                {
                    await AssertErrorAsync(
                        response,
                        HttpStatusCode.BadRequest,
                        "INVALID_CSRF_TOKEN");
                }

                using (var response =
                    await M03ResearchHttpFixture.SendAsync(
                        client,
                        HttpMethod.Delete,
                        $"{detail}?expectedVersion={original.Version}",
                        null,
                        rejectedToken))
                {
                    await AssertErrorAsync(
                        response,
                        HttpStatusCode.BadRequest,
                        "INVALID_CSRF_TOKEN");
                }
            }

            var list =
                await ListAsync(
                    client,
                    project.Project.Id);

            AssertSameConfiguration(
                original,
                Assert.Single(list.Items).Configuration);

            await AssertProjectUnchangedAsync(
                client,
                project.Project);
        });
    }

    // ---------------------------------------------------
    // Malformed and invalid JSON bodies
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task InvalidJsonRequestsDoNotModifyConfigurationState(
        bool update)
    {
        return WithFixtureAsync(async fixture =>
        {
            using var client =
                fixture.CreateOwnerClient();

            var csrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            var project =
                await CreateProjectAsync(
                    client,
                    csrf,
                    "Strict JSON Configuration Research");

            var original =
                await CreateConfigurationAsync(
                    client,
                    csrf,
                    project);

            var method =
                update
                    ? HttpMethod.Put
                    : HttpMethod.Post;

            var path =
                update
                    ? DetailPath(
                        project.Project.Id,
                        original.Id)
                    : CollectionPath(project.Project.Id);

            var valid =
                ConfigurationBody(
                    project,
                    "Candidate Research",
                    update ? original.Version : null);

            var invalidPayloads =
                new List<string>
                {
                    "",
                    "{",
                    "null",
                    "[]",
                    "{}",

                    AddProperty(
                        valid,
                        "\"unexpected\":true"),

                    AddProperty(
                        valid,
                        "\"ownerUserId\":\"foreign-owner\""),

                    AddProperty(
                        valid,
                        "\"name\":\"Duplicate Property\""),

                    valid.Replace(
                        "\"name\"",
                        "\"Name\"",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"mode\":\"research\"",
                        "\"mode\":2",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"mode\":\"research\"",
                        "\"mode\":\"Research\"",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"mode\":\"research\",",
                        "",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"mode\":\"research\"",
                        "\"mode\":\"unknown\"",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"name\":\"Candidate Research\"",
                        "\"name\":null",
                        StringComparison.Ordinal),

                    valid.Replace(
                        project.Project.CurrentRevisionId!
                            .Value.ToString("D"),
                        Guid.Empty.ToString("D"),
                        StringComparison.Ordinal),

                    valid.Replace(
                        project.Project.CurrentRevisionId!
                            .Value.ToString("D"),
                        "invalid-revision-id",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"parameters\":{\"seed\":42}",
                        "\"parameters\":[]",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"parameters\":{\"seed\":42}",
                        "\"parameters\":\"{}\"",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"parameters\":{\"seed\":42}",
                        "\"parameters\":{\"seed\":1,\"seed\":2}",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"parameters\":{\"seed\":42}",
                        "\"parameters\":{\"value\":9007199254740992}",
                        StringComparison.Ordinal),

                    valid.Replace(
                        "\"parameters\":{\"seed\":42}",
                        "\"parameters\":{\"value\":\""
                        + new string('x', 8193)
                        + "\"}",
                        StringComparison.Ordinal)
                };

            if (update)
            {
                invalidPayloads.Add(
                    valid.Replace(
                        "\"expectedVersion\":0",
                        "\"expectedVersion\":\"0\"",
                        StringComparison.Ordinal));

                invalidPayloads.Add(
                    valid.Replace(
                        "\"expectedVersion\":0",
                        "\"expectedVersion\":-1",
                        StringComparison.Ordinal));

                invalidPayloads.Add(
                    valid.Replace(
                        "\"expectedVersion\":0",
                        "\"expectedVersion\":0.5",
                        StringComparison.Ordinal));

                invalidPayloads.Add(
                    valid.Replace(
                        ",\"expectedVersion\":0",
                        "",
                        StringComparison.Ordinal));

                invalidPayloads.Add(
                    AddProperty(
                        valid,
                        "\"expectedVersion\":1"));
            }

            foreach (var payload in invalidPayloads)
            {
                using var response =
                    await M03ResearchHttpFixture.SendAsync(
                        client,
                        method,
                        path,
                        payload,
                        csrf);

                await AssertErrorAsync(
                    response,
                    HttpStatusCode.BadRequest,
                    "INVALID_RUN_CONFIGURATION");
            }

            var list =
                await ListAsync(
                    client,
                    project.Project.Id);

            AssertSameConfiguration(
                original,
                Assert.Single(list.Items).Configuration);

            await AssertProjectUnchangedAsync(
                client,
                project.Project);
        });
    }

    // ---------------------------------------------------
    // Request content type and transport limits
    // ---------------------------------------------------

    private sealed class UnknownLengthJsonContent
        : HttpContent
    {
        private readonly byte[] _bytes;

        public UnknownLengthJsonContent(string json)
        {
            _bytes =
                Encoding.UTF8.GetBytes(json);

            Headers.ContentType =
                new System.Net.Http.Headers
                    .MediaTypeHeaderValue(
                        "application/json");
        }

        protected override bool TryComputeLength(
            out long length)
        {
            length = 0;

            return false;
        }

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context)
        {
            return stream.WriteAsync(
                _bytes,
                0,
                _bytes.Length);
        }
    }

    private static async Task<HttpResponseMessage>
        SendContentAsync(
            HttpClient client,
            HttpMethod method,
            string path,
            HttpContent content,
            string csrf)
    {
        using var request =
            new HttpRequestMessage(method, path);

        request.Content = content;

        request.Headers.TryAddWithoutValidation(
            "X-CSRF-TOKEN",
            csrf);

        return await client.SendAsync(request);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task JsonMutationsEnforceContentTypeAndBodyLimit(
        bool update)
    {
        return WithFixtureAsync(async fixture =>
        {
            using var client =
                fixture.CreateOwnerClient();

            var csrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            var project =
                await CreateProjectAsync(
                    client,
                    csrf,
                    "Transport Limit Research");

            var original =
                await CreateConfigurationAsync(
                    client,
                    csrf,
                    project);

            var method =
                update
                    ? HttpMethod.Put
                    : HttpMethod.Post;

            var path =
                update
                    ? DetailPath(
                        project.Project.Id,
                        original.Id)
                    : CollectionPath(project.Project.Id);

            var valid =
                ConfigurationBody(
                    project,
                    "Transport Candidate",
                    update ? original.Version : null);

            // Incorrect media type.

            using (var response =
                await SendContentAsync(
                    client,
                    method,
                    path,
                    new StringContent(
                        valid,
                        Encoding.UTF8,
                        "text/plain"),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.UnsupportedMediaType,
                    "UNSUPPORTED_CONTENT_TYPE");
            }

            // Build valid JSON padded with whitespace
            // to exactly the configured transport limit.

            var paddingLength =
                MaximumRequestBytes -
                Encoding.UTF8.GetByteCount(valid);

            Assert.True(paddingLength > 0);

            var exactLimitBody =
                valid + new string(' ', paddingLength);

            var oversizedBody =
                exactLimitBody + " ";

            Assert.Equal(
                MaximumRequestBytes,
                Encoding.UTF8.GetByteCount(
                    exactLimitBody));

            Assert.Equal(
                MaximumRequestBytes + 1,
                Encoding.UTF8.GetByteCount(
                    oversizedBody));

            // Known Content-Length exceeds the limit.

            using (var response =
                await SendContentAsync(
                    client,
                    method,
                    path,
                    new StringContent(
                        oversizedBody,
                        Encoding.UTF8,
                        "application/json"),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.RequestEntityTooLarge,
                    "RUN_CONFIGURATION_REQUEST_TOO_LARGE");
            }

            // HttpContent without a computed length.
            // The endpoint must still reject the
            // oversized received body.

            using (var content =
                new UnknownLengthJsonContent(
                    oversizedBody))
            {
                Assert.Null(
                    content.Headers.ContentLength);

                using var response =
                    await SendContentAsync(
                        client,
                        method,
                        path,
                        content,
                        csrf);

                await AssertErrorAsync(
                    response,
                    HttpStatusCode.RequestEntityTooLarge,
                    "RUN_CONFIGURATION_REQUEST_TOO_LARGE");
            }

            // Rejected transport requests must not
            // create or modify configurations.

            var before =
                await ListAsync(
                    client,
                    project.Project.Id);

            AssertSameConfiguration(
                original,
                Assert.Single(before.Items).Configuration);

            // Exactly 256 KiB is permitted when the
            // actual JSON and domain values are valid.

            using var acceptedResponse =
                await SendContentAsync(
                    client,
                    method,
                    path,
                    new StringContent(
                        exactLimitBody,
                        Encoding.UTF8,
                        "application/json"),
                    csrf);

            var accepted =
                await ReadAsync<
                    ResearchRunConfigurationResponse>(
                        acceptedResponse,
                        update
                            ? HttpStatusCode.OK
                            : HttpStatusCode.Created);

            Assert.Equal(
                "Transport Candidate",
                accepted.Name);

            Assert.Equal(
                update ? original.Version + 1 : 0L,
                accepted.Version);

            var after =
                await ListAsync(
                    client,
                    project.Project.Id);

            Assert.Equal(
                update ? 1 : 2,
                after.Items.Count);

            await AssertProjectUnchangedAsync(
                client,
                project.Project);
        });
    }

    // ---------------------------------------------------
    // Strict DELETE version parsing
    // ---------------------------------------------------

    [Fact]
    public Task DeleteRejectsMalformedAndStaleExpectedVersions()
    {
        return WithFixtureAsync(async fixture =>
        {
            using var client =
                fixture.CreateOwnerClient();

            var csrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            var project =
                await CreateProjectAsync(
                    client,
                    csrf,
                    "Deletion Version Research");

            var original =
                await CreateConfigurationAsync(
                    client,
                    csrf,
                    project);

            var detail =
                DetailPath(
                    project.Project.Id,
                    original.Id);

            var invalidQueries =
                new[]
                {
                    "",
                    "?expectedVersion=",
                    "?expectedVersion=-1",
                    "?expectedVersion=abc",
                    "?expectedVersion=0.5",
                    "?expectedVersion=9223372036854775808",
                    "?expectedVersion=0&expectedVersion=0",
                    "?expectedVersion=0&expectedVersion=1",
                    "?expectedVersion=%200",
                    "?expectedVersion=%2B0"
                };

            foreach (var query in invalidQueries)
            {
                using var response =
                    await M03ResearchHttpFixture.SendAsync(
                        client,
                        HttpMethod.Delete,
                        detail + query,
                        null,
                        csrf);

                await AssertErrorAsync(
                    response,
                    HttpStatusCode.BadRequest,
                    "INVALID_EXPECTED_VERSION");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Delete,
                    $"{detail}?expectedVersion={original.Version + 1}",
                    null,
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.Conflict,
                    "RUN_CONFIGURATION_VERSION_CONFLICT");
            }

            var retained =
                await GetAsync(
                    client,
                    project.Project.Id,
                    original.Id);

            AssertSameConfiguration(
                original,
                retained.Configuration);

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Delete,
                    $"{detail}?expectedVersion={original.Version}",
                    null,
                    csrf))
            {
                Assert.Equal(
                    HttpStatusCode.NoContent,
                    response.StatusCode);
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Delete,
                    $"{detail}?expectedVersion={original.Version}",
                    null,
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "RUN_CONFIGURATION_NOT_FOUND");
            }

            Assert.Empty(
                (await ListAsync(
                    client,
                    project.Project.Id)).Items);

            await AssertProjectUnchangedAsync(
                client,
                project.Project);
        });
    }

    // ---------------------------------------------------
    // Name and version conflicts
    // ---------------------------------------------------

    [Fact]
    public Task ConfigurationConflictsReturnStableHttpErrors()
    {
        return WithFixtureAsync(async fixture =>
        {
            using var client =
                fixture.CreateOwnerClient();

            var csrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            var project =
                await CreateProjectAsync(
                    client,
                    csrf,
                    "Configuration Conflict Research");

            var first =
                await CreateConfigurationAsync(
                    client,
                    csrf,
                    project,
                    "First Research");

            var second =
                await CreateConfigurationAsync(
                    client,
                    csrf,
                    project,
                    "Second Research");

            var collection =
                CollectionPath(project.Project.Id);

            var firstPath =
                DetailPath(
                    project.Project.Id,
                    first.Id);

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    collection,
                    ConfigurationBody(
                        project,
                        " first research "),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.Conflict,
                    "RUN_CONFIGURATION_NAME_CONFLICT");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    firstPath,
                    ConfigurationBody(
                        project,
                        " second research ",
                        first.Version),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.Conflict,
                    "RUN_CONFIGURATION_NAME_CONFLICT");
            }

            using var updatedResponse =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    firstPath,
                    ConfigurationBody(
                        project,
                        "Renamed Research",
                        first.Version),
                    csrf);

            var updated =
                await ReadAsync<
                    ResearchRunConfigurationResponse>(
                        updatedResponse,
                        HttpStatusCode.OK);

            Assert.Equal(
                first.Version + 1,
                updated.Version);

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    firstPath,
                    ConfigurationBody(
                        project,
                        "Stale Rename",
                        first.Version),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.Conflict,
                    "RUN_CONFIGURATION_VERSION_CONFLICT");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Delete,
                    $"{firstPath}?expectedVersion={first.Version}",
                    null,
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.Conflict,
                    "RUN_CONFIGURATION_VERSION_CONFLICT");
            }

            // An identical update with the current
            // version preserves version and timestamp.

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    firstPath,
                    ConfigurationBody(
                        project,
                        updated.Name,
                        updated.Version),
                    csrf))
            {
                var unchanged =
                    await ReadAsync<
                        ResearchRunConfigurationResponse>(
                            response,
                            HttpStatusCode.OK);

                AssertSameConfiguration(
                    updated,
                    unchanged);
            }

            var list =
                await ListAsync(
                    client,
                    project.Project.Id);

            Assert.Equal(2, list.Items.Count);

            AssertSameConfiguration(
                updated,
                Assert.Single(
                    list.Items,
                    item =>
                        item.Configuration.Id == first.Id)
                    .Configuration);

            AssertSameConfiguration(
                second,
                Assert.Single(
                    list.Items,
                    item =>
                        item.Configuration.Id == second.Id)
                    .Configuration);

            await AssertProjectUnchangedAsync(
                client,
                project.Project);
        });
    }

    // ---------------------------------------------------
    // Workspace revision conflicts and entry-point repair
    // ---------------------------------------------------

    [Fact]
    public Task WorkspaceChangesProduceCorrectEntryPointErrors()
    {
        return WithFixtureAsync(async fixture =>
        {
            using var client =
                fixture.CreateOwnerClient();

            var csrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            var project =
                await CreateProjectAsync(
                    client,
                    csrf,
                    "Entry Point HTTP Research");

            var original =
                await CreateConfigurationAsync(
                    client,
                    csrf,
                    project);

            var collection =
                CollectionPath(project.Project.Id);

            var detail =
                DetailPath(
                    project.Project.Id,
                    original.Id);

            foreach (var unavailableId in new[]
            {
                "missing-python-file",
                project.NotesFileId
            })
            {
                using var response =
                    await M03ResearchHttpFixture.SendAsync(
                        client,
                        HttpMethod.Post,
                        collection,
                        ConfigurationBody(
                            project,
                            "Unavailable Entry Point",
                            entryPointId: unavailableId),
                        csrf);

                await AssertErrorAsync(
                    response,
                    HttpStatusCode.UnprocessableEntity,
                    "ENTRY_POINT_UNAVAILABLE");
            }

            // Save a workspace revision that removes
            // the original Python file but contains
            // a different valid Python entry point.

            const string replacementId =
                "replacement-research-main";

            var workspaceBody =
                JsonSerializer.Serialize(
                    new
                    {
                        expectedRevisionId =
                            project.Project.CurrentRevisionId,

                        workspace = new
                        {
                            nodes = new[]
                            {
                                new
                                {
                                    id = replacementId,

                                    parentId = (string?)null,

                                    name = "replacement.py",

                                    kind = "file",

                                    content =
                                        "print('replacement research')\n"
                                }
                            }
                        }
                    },
                    WebJson);

            using var workspaceResponse =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    WorkspacePath(project.Project.Id),
                    workspaceBody,
                    csrf);

            var saved =
                await ReadAsync<
                    ResearchWorkspaceSaveResponse>(
                        workspaceResponse,
                        HttpStatusCode.OK);

            Assert.True(saved.CreatedNewRevision);

            Assert.Equal(
                project.Project.CurrentRevisionNumber + 1,
                saved.Revision.RevisionNumber);

            var broken =
                await GetAsync(
                    client,
                    project.Project.Id,
                    original.Id);

            AssertSameConfiguration(
                original,
                broken.Configuration);

            Assert.Equal(
                "missing",
                broken.EntryPoint.Status);

            Assert.False(
                broken.EntryPoint.IsAvailable);

            Assert.Null(
                broken.EntryPoint.Path);

            Assert.Equal(
                saved.Revision.Id,
                broken.WorkspaceRevisionId);

            // Both create and update must reject
            // requests against the old revision.

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    collection,
                    ConfigurationBody(
                        project,
                        "Stale Workspace Creation"),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.Conflict,
                    "WORKSPACE_REVISION_CONFLICT");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    detail,
                    ConfigurationBody(
                        project,
                        "Stale Workspace Update",
                        original.Version),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.Conflict,
                    "WORKSPACE_REVISION_CONFLICT");
            }

            // Retain the broken reference while
            // changing configuration metadata.

            using var retainedResponse =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    detail,
                    ConfigurationBody(
                        project,
                        "Broken Research Configuration",
                        original.Version,
                        revisionId: saved.Revision.Id),
                    csrf);

            var retained =
                await ReadAsync<
                    ResearchRunConfigurationResponse>(
                        retainedResponse,
                        HttpStatusCode.OK);

            Assert.Equal(
                original.EntryPointFileId,
                retained.EntryPointFileId);

            Assert.Equal(
                original.Version + 1,
                retained.Version);

            // Changing the reference to another
            // missing file must be rejected.

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    detail,
                    ConfigurationBody(
                        project,
                        "Invalid Repair",
                        retained.Version,
                        entryPointId: "another-missing-file",
                        revisionId: saved.Revision.Id),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.UnprocessableEntity,
                    "ENTRY_POINT_UNAVAILABLE");
            }

            // Repair using the valid replacement node.

            using var repairedResponse =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    detail,
                    ConfigurationBody(
                        project,
                        "Repaired Research",
                        retained.Version,
                        entryPointId: replacementId,
                        revisionId: saved.Revision.Id),
                    csrf);

            var repaired =
                await ReadAsync<
                    ResearchRunConfigurationResponse>(
                        repairedResponse,
                        HttpStatusCode.OK);

            Assert.Equal(
                original.Id,
                repaired.Id);

            Assert.Equal(
                retained.Version + 1,
                repaired.Version);

            Assert.Equal(
                replacementId,
                repaired.EntryPointFileId);

            var repairedView =
                await GetAsync(
                    client,
                    project.Project.Id,
                    repaired.Id);

            AssertSameConfiguration(
                repaired,
                repairedView.Configuration);

            Assert.Equal(
                "available",
                repairedView.EntryPoint.Status);

            Assert.True(
                repairedView.EntryPoint.IsAvailable);

            Assert.Equal(
                "replacement.py",
                repairedView.EntryPoint.Path);

            Assert.Equal(
                saved.Revision.Id,
                repairedView.WorkspaceRevisionId);

            var list =
                await ListAsync(
                    client,
                    project.Project.Id);

            Assert.Equal(
                saved.Revision.Id,
                list.CurrentRevisionId);

            AssertSameConfiguration(
                repaired,
                Assert.Single(list.Items).Configuration);

            await AssertProjectUnchangedAsync(
                client,
                saved.Project);
        });
    }

    // ---------------------------------------------------
    // Configuration collection capacity
    // ---------------------------------------------------

    [Fact]
    public Task HttpCreationEnforcesMaximumConfigurationCapacity()
    {
        return WithFixtureAsync(async fixture =>
        {
            using var client =
                fixture.CreateOwnerClient();

            var csrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            var project =
                await CreateProjectAsync(
                    client,
                    csrf,
                    "Configuration Capacity HTTP Research");

            ResearchRunConfigurationResponse? first = null;

            // Exercise the actual HTTP creation path
            // for every permitted configuration.

            for (var index = 1; index <= 50; index++)
            {
                var created =
                    await CreateConfigurationAsync(
                        client,
                        csrf,
                        project,
                        $"Configuration {index:D2}");

                first ??= created;
            }

            var collection =
                CollectionPath(project.Project.Id);

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    collection,
                    ConfigurationBody(
                        project,
                        "Configuration 51"),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.Conflict,
                    "RUN_CONFIGURATION_LIMIT_EXCEEDED");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    collection,
                    ConfigurationBody(
                        project,
                        " configuration 01 "),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.Conflict,
                    "RUN_CONFIGURATION_NAME_CONFLICT");
            }

            var full =
                await ListAsync(
                    client,
                    project.Project.Id);

            Assert.Equal(
                50,
                full.Items.Count);

            Assert.NotNull(first);

            // Deletion must release one capacity slot.

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Delete,
                    $"{DetailPath(project.Project.Id, first!.Id)}"
                    + $"?expectedVersion={first.Version}",
                    null,
                    csrf))
            {
                Assert.Equal(
                    HttpStatusCode.NoContent,
                    response.StatusCode);
            }

            var replacement =
                await CreateConfigurationAsync(
                    client,
                    csrf,
                    project,
                    "Configuration 01");

            Assert.NotEqual(
                first!.Id,
                replacement.Id);

            var final =
                await ListAsync(
                    client,
                    project.Project.Id);

            Assert.Equal(
                50,
                final.Items.Count);

            Assert.Equal(
                50,
                final.Items
                    .Select(item =>
                        item.Configuration.Id)
                    .Distinct()
                    .Count());

            await AssertProjectUnchangedAsync(
                client,
                project.Project);
        });
    }

    // ---------------------------------------------------
    // Empty resource identifiers
    // ---------------------------------------------------

    [Fact]
    public Task EmptyResourceIdentifiersReturnNotFound()
    {
        return WithFixtureAsync(async fixture =>
        {
            using var client =
                fixture.CreateOwnerClient();

            var csrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            var project =
                await CreateProjectAsync(
                    client,
                    csrf,
                    "Empty Identifier Research");

            var emptyCollection =
                CollectionPath(Guid.Empty);

            var emptyDetail =
                DetailPath(
                    project.Project.Id,
                    Guid.Empty);

            using (var response =
                await client.GetAsync(emptyCollection))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            using (var response =
                await client.GetAsync(emptyDetail))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "RUN_CONFIGURATION_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    emptyCollection,
                    ConfigurationBody(
                        project,
                        "Rejected Creation"),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "PROJECT_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    emptyDetail,
                    ConfigurationBody(
                        project,
                        "Rejected Update",
                        0),
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "RUN_CONFIGURATION_NOT_FOUND");
            }

            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Delete,
                    $"{emptyDetail}?expectedVersion=0",
                    null,
                    csrf))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.NotFound,
                    "RUN_CONFIGURATION_NOT_FOUND");
            }

            Assert.Empty(
                (await ListAsync(
                    client,
                    project.Project.Id)).Items);

            await AssertProjectUnchangedAsync(
                client,
                project.Project);
        });
    }
}
