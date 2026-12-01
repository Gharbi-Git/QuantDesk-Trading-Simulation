
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchDatasetAttachmentHttpValidationTests
{
    private const string DatasetId = "equities-aapl";

    private const string DatasetVersion = "v2026-12-01";

    private const int MaximumRequestBytes = 4 * 1024;

    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    private static string CollectionPath(Guid projectId) =>
        $"{M03ResearchHttpFixture.ProjectPath(projectId)}/dataset-attachments";

    private static string DetailPath(
        Guid projectId,
        Guid attachmentId) =>
        $"{CollectionPath(projectId)}/{attachmentId:D}";

    private static string WorkspacePath(Guid projectId) =>
        $"{M03ResearchHttpFixture.ProjectPath(projectId)}/workspace";

    private static string ConfigurationPath(Guid projectId) =>
        $"{M03ResearchHttpFixture.ProjectPath(projectId)}/run-configurations";

    private static string HistoryPath(Guid projectId) =>
        $"{M03ResearchHttpFixture.ProjectPath(projectId)}/revisions";

    private static string Body(
        string alias = "aapl_prices",
        string format = "csv",
        string datasetId = DatasetId,
        string datasetVersion = DatasetVersion)
    {
        return JsonSerializer.Serialize(
            new
            {
                datasetId,
                datasetVersion,
                alias,
                format
            },
            WebJson);
    }

    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus = HttpStatusCode.OK)
        where T : class
    {
        Assert.Equal(expectedStatus, response.StatusCode);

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

        Assert.Equal(expectedCode, error.Code);

        Assert.False(
            string.IsNullOrWhiteSpace(error.Error));

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);
    }

    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
            HttpClient client,
            string csrf,
            string name)
    {
        var json =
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
                M03ResearchHttpFixture.ProjectsPath,
                json,
                csrf);

        return await ReadAsync<ResearchProjectResponse>(
            response,
            HttpStatusCode.Created);
    }

    private static async Task<ResearchDatasetAttachmentResponse>
        AttachAsync(
            HttpClient client,
            string csrf,
            Guid projectId,
            string alias = "aapl_prices",
            string format = "csv")
    {
        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                CollectionPath(projectId),
                Body(alias, format),
                csrf);

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        return await ReadAsync<ResearchDatasetAttachmentResponse>(
            response,
            HttpStatusCode.Created);
    }

    private static async Task<ResearchDatasetAttachmentListResponse>
        ListAsync(
            HttpClient client,
            Guid projectId)
    {
        using var response =
            await client.GetAsync(
                CollectionPath(projectId));

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        return await ReadAsync<ResearchDatasetAttachmentListResponse>(
            response);
    }

    private static async Task<ResearchWorkspaceResponse>
        LoadWorkspaceAsync(
            HttpClient client,
            Guid projectId)
    {
        using var response =
            await client.GetAsync(
                WorkspacePath(projectId));

        return await ReadAsync<ResearchWorkspaceResponse>(
            response);
    }

    private static async Task AssertProjectUnchangedAsync(
        HttpClient client,
        ResearchProjectResponse original)
    {
        var current =
            await LoadWorkspaceAsync(
                client,
                original.Id);

        Assert.Equal(original, current.Project);

        Assert.Equal(
            original.CurrentRevisionId,
            current.Revision?.Id);

        Assert.Equal(
            original.CurrentRevisionNumber,
            current.Revision?.RevisionNumber);
    }

    private static async Task<ResearchWorkspaceSaveResponse>
        SaveWorkspaceAsync(
            HttpClient client,
            string csrf,
            Guid projectId,
            Guid expectedRevisionId,
            ResearchWorkspaceContentResponse workspace)
    {
        var json =
            JsonSerializer.Serialize(
                new
                {
                    expectedRevisionId,
                    workspace
                },
                WebJson);

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Put,
                WorkspacePath(projectId),
                json,
                csrf);

        return await ReadAsync<ResearchWorkspaceSaveResponse>(
            response);
    }

    private static async Task<ResearchRunConfigurationViewResponse>
        LoadConfigurationAsync(
            HttpClient client,
            Guid projectId,
            Guid configurationId)
    {
        using var response =
            await client.GetAsync(
                $"{ConfigurationPath(projectId)}/{configurationId:D}");

        return await ReadAsync<ResearchRunConfigurationViewResponse>(
            response);
    }

    private static void AssertSameConfiguration(
        ResearchRunConfigurationResponse expected,
        ResearchRunConfigurationResponse actual)
    {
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

    // ---------------------------------------------------
    // Authentication and effective role validation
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
    public async Task AllRoutesRequireEligiblePlayerIdentity(
        string? role,
        string? claim,
        int expectedStatus)
    {
        var resolver =
            new M03ResearchDatasetTestAccessResolver();

        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync(resolver);

        using var client =
            fixture.CreateClient(
                role,
                claim == "owner"
                    ? fixture.OwnerId.ToString("D")
                    : claim);

        var projectId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();

        var collection = CollectionPath(projectId);

        var detail =
            DetailPath(projectId, attachmentId);

        var requests =
            new[]
            {
                (HttpMethod.Get, collection),
                (HttpMethod.Get, detail),
                (HttpMethod.Post, collection),
                (HttpMethod.Delete, detail)
            };

        foreach (var (method, path) in requests)
        {
            using var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    method,
                    path,
                    method == HttpMethod.Post
                        ? Body()
                        : null);

            Assert.Equal(
                (HttpStatusCode)expectedStatus,
                response.StatusCode);
        }

        Assert.Equal(0, resolver.Calls);
    }

    // ---------------------------------------------------
    // Ownership, project isolation and soft deletion
    // ---------------------------------------------------

    [Fact]
    public async Task RoutesEnforceOwnershipAndProjectScope()
    {
        var resolver =
            new M03ResearchDatasetTestAccessResolver();

        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync(resolver);

        using var owner =
            fixture.CreateOwnerClient();

        using var other =
            fixture.CreateOtherOwnerClient();

        var ownerCsrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(owner);

        var otherCsrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(other);

        var first =
            await CreateProjectAsync(
                owner,
                ownerCsrf,
                "Private Dataset Research");

        var second =
            await CreateProjectAsync(
                owner,
                ownerCsrf,
                "Independent Dataset Research");

        resolver.Allow(
            fixture.OwnerId,
            first.Id,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Csv);

        var attachment =
            await AttachAsync(
                owner,
                ownerCsrf,
                first.Id);

        var collection =
            CollectionPath(first.Id);

        var detail =
            DetailPath(first.Id, attachment.Id);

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
                "DATASET_ATTACHMENT_NOT_FOUND");
        }

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                other,
                HttpMethod.Post,
                collection,
                Body("foreign_prices"),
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
                detail,
                csrfToken: otherCsrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "PROJECT_NOT_FOUND");
        }

        var wrongProjectDetail =
            DetailPath(second.Id, attachment.Id);

        using (var response =
            await owner.GetAsync(wrongProjectDetail))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_ATTACHMENT_NOT_FOUND");
        }

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                owner,
                HttpMethod.Delete,
                wrongProjectDetail,
                csrfToken: ownerCsrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_ATTACHMENT_NOT_FOUND");
        }

        // Empty route identifiers must not grant access.

        using (var response =
            await owner.GetAsync(
                CollectionPath(Guid.Empty)))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "PROJECT_NOT_FOUND");
        }

        using (var response =
            await owner.GetAsync(
                DetailPath(first.Id, Guid.Empty)))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_ATTACHMENT_NOT_FOUND");
        }

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                owner,
                HttpMethod.Post,
                CollectionPath(Guid.Empty),
                Body(),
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
                DetailPath(first.Id, Guid.Empty),
                csrfToken: ownerCsrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_ATTACHMENT_NOT_FOUND");
        }

        Assert.Equal(
            attachment,
            Assert.Single(
                (await ListAsync(owner, first.Id)).Items));

        Assert.Empty(
            (await ListAsync(owner, second.Id)).Items);

        Assert.Equal(1, resolver.Calls);

        await AssertProjectUnchangedAsync(owner, first);
        await AssertProjectUnchangedAsync(owner, second);

        // Soft-delete the parent project.

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                owner,
                HttpMethod.Delete,
                M03ResearchHttpFixture.ProjectPath(first.Id)
                    + $"?expectedVersion={first.Version}",
                csrfToken: ownerCsrf))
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
                "DATASET_ATTACHMENT_NOT_FOUND");
        }

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                owner,
                HttpMethod.Post,
                collection,
                Body("deleted_project_prices"),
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
                detail,
                csrfToken: ownerCsrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "PROJECT_NOT_FOUND");
        }

        Assert.Equal(1, resolver.Calls);

        // Parent soft deletion preserves persisted references.

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var persisted =
            await database.DatasetAttachments
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == attachment.Id);

        Assert.Equal(first.Id, persisted.ProjectId);
        Assert.Equal(DatasetId, persisted.DatasetId);
        Assert.Equal(DatasetVersion, persisted.DatasetVersion);
        Assert.Equal(attachment.Alias, persisted.Alias);
    }

    // ---------------------------------------------------
    // CSRF protection
    // ---------------------------------------------------

    [Fact]
    public async Task MutationsRequireValidCsrfTokens()
    {
        var resolver =
            new M03ResearchDatasetTestAccessResolver();

        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync(resolver);

        using var client =
            fixture.CreateOwnerClient();

        using var other =
            fixture.CreateOtherOwnerClient();

        var csrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(client);

        var foreignCsrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(other);

        var project =
            await CreateProjectAsync(
                client,
                csrf,
                "Dataset CSRF Research");

        resolver.Allow(
            fixture.OwnerId,
            project.Id,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Csv);

        var original =
            await AttachAsync(
                client,
                csrf,
                project.Id);

        string?[] rejectedTokens =
        [
            null,
            "invalid-csrf-token",
            foreignCsrf
        ];

        foreach (var token in rejectedTokens)
        {
            using (var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    CollectionPath(project.Id),
                    Body("rejected_prices"),
                    token))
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
                    DetailPath(project.Id, original.Id),
                    csrfToken: token))
            {
                await AssertErrorAsync(
                    response,
                    HttpStatusCode.BadRequest,
                    "INVALID_CSRF_TOKEN");
            }
        }

        Assert.Equal(1, resolver.Calls);

        Assert.Equal(
            original,
            Assert.Single(
                (await ListAsync(client, project.Id)).Items));

        await AssertProjectUnchangedAsync(client, project);
    }

    // ---------------------------------------------------
    // Strict JSON and domain validation
    // ---------------------------------------------------

    [Fact]
    public async Task InvalidRequestsNeverReachDatasetAuthorization()
    {
        var resolver =
            new M03ResearchDatasetTestAccessResolver();

        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync(resolver);

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(client);

        var project =
            await CreateProjectAsync(
                client,
                csrf,
                "Dataset JSON Validation");

        resolver.Allow(
            fixture.OwnerId,
            project.Id,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Csv);

        var valid = Body();

        var invalidPayloads =
            new[]
            {
                "",
                "{",
                "null",
                "[]",
                "{}",

                valid.Replace(
                    "\"datasetId\"",
                    "\"DatasetId\"",
                    StringComparison.Ordinal),

                valid.Replace(
                    "\"format\":\"csv\"",
                    "\"format\":1",
                    StringComparison.Ordinal),

                valid.Replace(
                    "\"format\":\"csv\"",
                    "\"format\":null",
                    StringComparison.Ordinal),

                valid[..^1] + ",\"alias\":\"duplicate\"}",

                valid[..^1] + ",\"ownerUserId\":\"foreign\"}",

                valid[..^1] + ",\"isAuthorized\":true}",

                valid[..^1] + ",\"storagePath\":\"/private/data\"}",

                valid[..^1] + ",\"downloadUrl\":\"https://example.com\"}",

                Body(format: "CSV"),

                Body(format: "json"),

                Body(alias: ""),

                Body(alias: "../prices"),

                Body(alias: "AAPL_PRICES"),

                Body(alias: new string('x', 65)),

                Body(datasetVersion: "latest"),

                Body(datasetVersion: ""),

                Body(datasetId: ""),

                Body(datasetId: "https://example.com/prices.csv")
            };

        foreach (var payload in invalidPayloads)
        {
            using var response =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    CollectionPath(project.Id),
                    payload,
                    csrf);

            await AssertErrorAsync(
                response,
                HttpStatusCode.BadRequest,
                "INVALID_DATASET_ATTACHMENT");
        }

        Assert.Equal(0, resolver.Calls);

        Assert.Empty(
            (await ListAsync(client, project.Id)).Items);

        await AssertProjectUnchangedAsync(client, project);
    }

    // ---------------------------------------------------
    // Unknown-length HTTP content
    // ---------------------------------------------------

    private sealed class UnknownLengthJsonContent
        : HttpContent
    {
        private readonly byte[] _bytes;

        public UnknownLengthJsonContent(string json)
        {
            _bytes = Encoding.UTF8.GetBytes(json);

            Headers.ContentType =
                new System.Net.Http.Headers.MediaTypeHeaderValue(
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
            string path,
            HttpContent content,
            string csrf)
    {
        using var request =
            new HttpRequestMessage(
                HttpMethod.Post,
                path);

        request.Content = content;

        request.Headers.Add(
            "X-CSRF-TOKEN",
            csrf);

        return await client.SendAsync(request);
    }

    // ---------------------------------------------------
    // HTTP media type and request-size boundaries
    // ---------------------------------------------------

    [Fact]
    public async Task CreationEnforcesContentTypeAndBodyLimit()
    {
        var resolver =
            new M03ResearchDatasetTestAccessResolver();

        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync(resolver);

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(client);

        var project =
            await CreateProjectAsync(
                client,
                csrf,
                "Dataset Transport Research");

        resolver.Allow(
            fixture.OwnerId,
            project.Id,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Csv);

        var path = CollectionPath(project.Id);

        var valid = Body();

        using (var response =
            await SendContentAsync(
                client,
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

        var exact =
            valid +
            new string(
                ' ',
                MaximumRequestBytes -
                    Encoding.UTF8.GetByteCount(valid));

        var oversized = exact + " ";

        Assert.Equal(
            MaximumRequestBytes,
            Encoding.UTF8.GetByteCount(exact));

        Assert.Equal(
            MaximumRequestBytes + 1,
            Encoding.UTF8.GetByteCount(oversized));

        // Known Content-Length.

        using (var response =
            await SendContentAsync(
                client,
                path,
                new StringContent(
                    oversized,
                    Encoding.UTF8,
                    "application/json"),
                csrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.RequestEntityTooLarge,
                "DATASET_ATTACHMENT_REQUEST_TOO_LARGE");
        }

        // Unknown Content-Length.

        using (var content =
            new UnknownLengthJsonContent(oversized))
        {
            Assert.Null(content.Headers.ContentLength);

            using var response =
                await SendContentAsync(
                    client,
                    path,
                    content,
                    csrf);

            await AssertErrorAsync(
                response,
                HttpStatusCode.RequestEntityTooLarge,
                "DATASET_ATTACHMENT_REQUEST_TOO_LARGE");
        }

        Assert.Equal(0, resolver.Calls);

        Assert.Empty(
            (await ListAsync(client, project.Id)).Items);

        // Valid JSON exactly at 4 KiB must be accepted.

        using var accepted =
            await SendContentAsync(
                client,
                path,
                new StringContent(
                    exact,
                    Encoding.UTF8,
                    "application/json"),
                csrf);

        var attachment =
            await ReadAsync<ResearchDatasetAttachmentResponse>(
                accepted,
                HttpStatusCode.Created);

        Assert.Equal(
            "aapl_prices.csv",
            attachment.LogicalFileName);

        Assert.Equal(1, resolver.Calls);

        Assert.Equal(
            attachment,
            Assert.Single(
                (await ListAsync(client, project.Id)).Items));

        await AssertProjectUnchangedAsync(client, project);
    }

    // ---------------------------------------------------
    // Dataset authorization and information isolation
    // ---------------------------------------------------

    [Fact]
    public async Task UnauthorizedDatasetScopesReturnUniformErrors()
    {
        var resolver =
            new M03ResearchDatasetTestAccessResolver();

        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync(resolver);

        using var client =
            fixture.CreateOwnerClient();

        using var other =
            fixture.CreateOtherOwnerClient();

        var csrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(client);

        var otherCsrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(other);

        var project =
            await CreateProjectAsync(
                client,
                csrf,
                "Authorized Dataset Research");

        var second =
            await CreateProjectAsync(
                client,
                csrf,
                "Unauthorized Dataset Project");

        var foreign =
            await CreateProjectAsync(
                other,
                otherCsrf,
                "Other Player Research");

        resolver.Allow(
            fixture.OwnerId,
            project.Id,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Csv);

        var requests =
            new[]
            {
                (
                    Client: client,
                    Csrf: csrf,
                    ProjectId: project.Id,
                    Json: Body(datasetId: "equities-msft")
                ),
                (
                    Client: client,
                    Csrf: csrf,
                    ProjectId: project.Id,
                    Json: Body(datasetVersion: "v2026-12-02")
                ),
                (
                    Client: client,
                    Csrf: csrf,
                    ProjectId: project.Id,
                    Json: Body(format: "parquet")
                ),
                (
                    Client: client,
                    Csrf: csrf,
                    ProjectId: second.Id,
                    Json: Body()
                ),
                (
                    Client: other,
                    Csrf: otherCsrf,
                    ProjectId: foreign.Id,
                    Json: Body()
                )
            };

        string? expectedErrorBody = null;

        foreach (var request in requests)
        {
            using var response =
                await M03ResearchHttpFixture.SendAsync(
                    request.Client,
                    HttpMethod.Post,
                    CollectionPath(request.ProjectId),
                    request.Json,
                    request.Csrf);

            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_UNAVAILABLE");

            var errorBody =
                await response.Content.ReadAsStringAsync();

            expectedErrorBody ??= errorBody;

            Assert.Equal(
                expectedErrorBody,
                errorBody);
        }

        Assert.Equal(5, resolver.Calls);

        Assert.Empty(
            (await ListAsync(client, project.Id)).Items);

        Assert.Empty(
            (await ListAsync(client, second.Id)).Items);

        Assert.Empty(
            (await ListAsync(other, foreign.Id)).Items);

        // The exact permitted reference succeeds.

        var authorized =
            await AttachAsync(
                client,
                csrf,
                project.Id);

        Assert.Equal(
            authorized,
            Assert.Single(
                (await ListAsync(client, project.Id)).Items));

        Assert.Equal(6, resolver.Calls);

        await AssertProjectUnchangedAsync(client, project);
        await AssertProjectUnchangedAsync(client, second);
        await AssertProjectUnchangedAsync(other, foreign);
    }

    // ---------------------------------------------------
    // Alias uniqueness and collection capacity
    // ---------------------------------------------------

    [Fact]
    public async Task HttpCreationEnforcesAliasesAndCollectionCapacity()
    {
        var resolver =
            new M03ResearchDatasetTestAccessResolver();

        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync(resolver);

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(client);

        var project =
            await CreateProjectAsync(
                client,
                csrf,
                "Dataset Capacity Research");

        resolver.Allow(
            fixture.OwnerId,
            project.Id,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Csv);

        resolver.Allow(
            fixture.OwnerId,
            project.Id,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Parquet);

        var attachments =
            new List<ResearchDatasetAttachmentResponse>();

        for (var index = 1; index <= 32; index++)
        {
            attachments.Add(
                await AttachAsync(
                    client,
                    csrf,
                    project.Id,
                    $"prices_{index:D2}"));
        }

        // Alias conflict applies across formats.

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                CollectionPath(project.Id),
                Body("prices_01", "parquet"),
                csrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.Conflict,
                "DATASET_ATTACHMENT_ALIAS_CONFLICT");
        }

        // A distinct alias cannot bypass capacity.

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                CollectionPath(project.Id),
                Body("prices_33"),
                csrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.Conflict,
                "DATASET_ATTACHMENT_LIMIT_EXCEEDED");
        }

        Assert.Equal(
            attachments.ToArray(),
            (await ListAsync(client, project.Id))
                .Items.ToArray());

        var first = attachments[0];

        var oldPath =
            DetailPath(project.Id, first.Id);

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Delete,
                oldPath,
                csrfToken: csrf))
        {
            Assert.Equal(
                HttpStatusCode.NoContent,
                response.StatusCode);
        }

        Assert.Equal(
            31,
            (await ListAsync(client, project.Id)).Items.Count);

        var replacement =
            await AttachAsync(
                client,
                csrf,
                project.Id,
                first.Alias,
                "parquet");

        Assert.NotEqual(first.Id, replacement.Id);

        Assert.Equal(first.Alias, replacement.Alias);

        Assert.Equal(
            "prices_01.parquet",
            replacement.LogicalFileName);

        // Delayed DELETE cannot remove the replacement.

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Delete,
                oldPath,
                csrfToken: csrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_ATTACHMENT_NOT_FOUND");
        }

        var final =
            await ListAsync(client, project.Id);

        Assert.Equal(32, final.Items.Count);

        Assert.Equal(
            32,
            final.Items.Select(item => item.Id)
                .Distinct()
                .Count());

        Assert.Equal(
            32,
            final.Items.Select(item => item.Alias)
                .Distinct(StringComparer.Ordinal)
                .Count());

        Assert.Equal(
            replacement,
            final.Items[0]);

        Assert.Equal(
            attachments.Skip(1).ToArray(),
            final.Items.Skip(1).ToArray());

        await AssertProjectUnchangedAsync(client, project);
    }

    // ---------------------------------------------------
    // Final Research Studio acceptance
    // ---------------------------------------------------

    [Fact]
    public async Task WorkspaceRestorationPreservesIndependentAttachmentLifecycle()
    {
        var resolver =
            new M03ResearchDatasetTestAccessResolver();

        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync(resolver);

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(client);

        var project =
            await CreateProjectAsync(
                client,
                csrf,
                "Complete Research Studio Acceptance");

        var initial =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        Assert.NotNull(initial.Revision);

        var revision1 =
            initial.Revision!;

        Assert.Equal(1L, revision1.RevisionNumber);

        var main =
            Assert.Single(
                initial.Workspace.Nodes,
                node =>
                    node.Kind == "file" &&
                    node.Name == "main.py" &&
                    node.ParentId is null);

        // Create a persistent run configuration.

        var configurationBody =
            JsonSerializer.Serialize(
                new
                {
                    name = "Equity Research",

                    entryPointFileId = main.Id,

                    mode = "research",

                    expectedRevisionId = revision1.Id,

                    environmentProfileId = "python-default",

                    resourceProfileId = "cpu-small",

                    parameters = new
                    {
                        seed = 42,
                        confidence = 0.99
                    }
                },
                WebJson);

        using var configurationResponse =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                ConfigurationPath(project.Id),
                configurationBody,
                csrf);

        var configuration =
            await ReadAsync<ResearchRunConfigurationResponse>(
                configurationResponse,
                HttpStatusCode.Created);

        Assert.Equal(0L, configuration.Version);

        resolver.Allow(
            fixture.OwnerId,
            project.Id,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Csv);

        resolver.Allow(
            fixture.OwnerId,
            project.Id,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Parquet);

        var csv =
            await AttachAsync(
                client,
                csrf,
                project.Id,
                "aapl_prices");

        var parquet =
            await AttachAsync(
                client,
                csrf,
                project.Id,
                "aapl_parquet",
                "parquet");

        Assert.Equal(2, resolver.Calls);

        await AssertProjectUnchangedAsync(client, project);

        // Revision 2 removes the original Python entry point.

        var modified =
            new ResearchWorkspaceContentResponse(
                initial.Workspace.Nodes
                    .Where(node => node.Id != main.Id)
                    .ToArray());

        var second =
            await SaveWorkspaceAsync(
                client,
                csrf,
                project.Id,
                revision1.Id,
                modified);

        Assert.True(second.CreatedNewRevision);

        Assert.Equal(2L, second.Revision.RevisionNumber);

        var broken =
            await LoadConfigurationAsync(
                client,
                project.Id,
                configuration.Id);

        AssertSameConfiguration(
            configuration,
            broken.Configuration);

        Assert.False(broken.EntryPoint.IsAvailable);

        Assert.Equal("missing", broken.EntryPoint.Status);

        Assert.Equal(
            second.Revision.Id,
            broken.WorkspaceRevisionId);

        Assert.Equal(
            new[] { parquet, csv },
            (await ListAsync(client, project.Id))
                .Items.ToArray());

        // Revoke and remove the Parquet attachment.
        //
        // Its removal must not depend on dataset access.

        Assert.True(
            resolver.Revoke(
                fixture.OwnerId,
                project.Id,
                DatasetId,
                DatasetVersion,
                DatasetFormat.Parquet));

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Delete,
                DetailPath(project.Id, parquet.Id),
                csrfToken: csrf))
        {
            Assert.Equal(
                HttpStatusCode.NoContent,
                response.StatusCode);
        }

        Assert.Equal(2, resolver.Calls);

        // Restore the original source revision.

        using var historicalResponse =
            await client.GetAsync(
                $"{HistoryPath(project.Id)}/{revision1.Id:D}");

        var historical =
            await ReadAsync<HistoricalResearchWorkspaceResponse>(
                historicalResponse);

        Assert.Equal(
            revision1,
            historical.Revision);

        Assert.Equal(
            initial.Workspace.Nodes
                .OrderBy(node => node.Id)
                .ToArray(),

            historical.Workspace.Nodes
                .OrderBy(node => node.Id)
                .ToArray());

        var restored =
            await SaveWorkspaceAsync(
                client,
                csrf,
                project.Id,
                second.Revision.Id,
                historical.Workspace);

        Assert.True(restored.CreatedNewRevision);

        Assert.Equal(3L, restored.Revision.RevisionNumber);

        Assert.NotEqual(
            revision1.Id,
            restored.Revision.Id);

        // Configuration entry-point availability recovers.

        var recovered =
            await LoadConfigurationAsync(
                client,
                project.Id,
                configuration.Id);

        AssertSameConfiguration(
            configuration,
            recovered.Configuration);

        Assert.True(recovered.EntryPoint.IsAvailable);

        Assert.Equal("available", recovered.EntryPoint.Status);

        Assert.Equal("main.py", recovered.EntryPoint.Path);

        Assert.Equal(
            restored.Revision.Id,
            recovered.WorkspaceRevisionId);

        // Historical source restoration does not
        // resurrect removed dataset attachments.

        var finalAttachments =
            await ListAsync(client, project.Id);

        Assert.Equal(
            csv,
            Assert.Single(finalAttachments.Items));

        using (var response =
            await client.GetAsync(
                DetailPath(project.Id, parquet.Id)))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_ATTACHMENT_NOT_FOUND");
        }

        Assert.Equal(2, resolver.Calls);

        var finalWorkspace =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        Assert.Equal(
            restored.Project,
            finalWorkspace.Project);

        Assert.Equal(
            restored.Revision,
            finalWorkspace.Revision);

        Assert.Equal(
            initial.Workspace.Nodes
                .OrderBy(node => node.Id)
                .ToArray(),

            finalWorkspace.Workspace.Nodes
                .OrderBy(node => node.Id)
                .ToArray());

        // Verify committed state independently.

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        var persistedProject =
            await database.ResearchProjects
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.Id == project.Id);

        Assert.Equal(
            project.Version + 2,
            persistedProject.Version);

        Assert.Equal(
            restored.Revision.Id,
            persistedProject.CurrentRevisionId);

        Assert.Equal(
            3L,
            persistedProject.CurrentRevisionNumber);

        Assert.Equal(
            "1.0",
            persistedProject.BlueprintVersion);

        Assert.Equal(
            3,
            await database.WorkspaceRevisions
                .CountAsync(revision =>
                    revision.ProjectId == project.Id));

        var archives =
            await database.SourceArchives
                .AsNoTracking()
                .Where(archive =>
                    archive.ProjectId == project.Id)
                .ToArrayAsync();

        Assert.Equal(3, archives.Length);

        Assert.All(
            archives,
            archive =>
                Assert.True(archive.VerifyIntegrity()));

        var persistedConfiguration =
            await database.RunConfigurations
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.ProjectId == project.Id);

        Assert.Equal(
            configuration.Id,
            persistedConfiguration.Id);

        Assert.Equal(
            0L,
            persistedConfiguration.Version);

        var persistedAttachment =
            await database.DatasetAttachments
                .AsNoTracking()
                .SingleAsync(candidate =>
                    candidate.ProjectId == project.Id);

        Assert.Equal(csv.Id, persistedAttachment.Id);

        Assert.Equal(DatasetId, persistedAttachment.DatasetId);

        Assert.Equal(
            DatasetVersion,
            persistedAttachment.DatasetVersion);

        // Leave the remaining configuration and
        // dataset reference for shared fixture cleanup.
    }
}
