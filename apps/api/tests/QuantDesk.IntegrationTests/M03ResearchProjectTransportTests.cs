
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using QuantDesk.Api.Research;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchProjectTransportTests
{
    private const string ProjectsPath =
        M03ResearchHttpFixture.ProjectsPath;

    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    private sealed class UnknownLengthJsonContent(string json)
        : HttpContent
    {
        private readonly byte[] _bytes =
            Encoding.UTF8.GetBytes(json);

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

   private static async Task<T> ReadAsync<T>(
    HttpResponseMessage response,
    HttpStatusCode expectedStatus)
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

    private static string CreateBody(string name)
{
    return JsonSerializer.Serialize(
        new
        {
            name,
            template = "modular",
            blueprintVersion = "1.0"
        },
        WebJson);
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
            },
            WebJson);
    }

    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
            HttpClient client,
            string csrf)
    {
        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                ProjectsPath,
                CreateBody("Original Transport Project"),
                csrf);

        return await ReadAsync<ResearchProjectResponse>(
            response,
            HttpStatusCode.Created);
    }

    private static async Task<ResearchProjectPageResponse>
        ListProjectsAsync(HttpClient client)
    {
        using var response =
            await client.GetAsync(ProjectsPath);

        return await ReadAsync<ResearchProjectPageResponse>(
            response,
            HttpStatusCode.OK);
    }

    private static async Task AssertProjectUnchangedAsync(
        HttpClient client,
        ResearchProjectResponse original)
    {
        using var response =
            await client.GetAsync(
                M03ResearchHttpFixture.ProjectPath(
                    original.Id));

        var current =
            await ReadAsync<ResearchProjectResponse>(
                response,
                HttpStatusCode.OK);

        Assert.Equal(original, current);

        Assert.Equal(
            original,
            Assert.Single(
                (await ListProjectsAsync(client)).Items));
    }

    private static async Task<HttpResponseMessage>
        SendContentAsync(
            HttpClient client,
            HttpMethod method,
            string path,
            HttpContent content,
            string? csrf)
    {
        using var request =
            new HttpRequestMessage(method, path);

        request.Content = content;

        if (csrf is not null)
        {
            request.Headers.Add(
                "X-CSRF-TOKEN",
                csrf);
        }

        return await client.SendAsync(request);
    }

    // ---------------------------------------------------
    // Project creation and rename transport boundaries
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MetadataMutationsEnforceFourKiBLimit(
        bool rename)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var original =
            await CreateProjectAsync(client, csrf);

        var method =
            rename
                ? HttpMethod.Patch
                : HttpMethod.Post;

        var path =
            rename
                ? M03ResearchHttpFixture.ProjectPath(
                    original.Id)
                : ProjectsPath;

        var json =
            rename
                ? RenameBody(
                    "Renamed Transport Project",
                    original.Version)
                : CreateBody(
                    "Second Transport Project");

        // Incorrect media type.

        using (var response =
            await SendContentAsync(
                client,
                method,
                path,
                new StringContent(
                    json,
                    Encoding.UTF8,
                    "text/plain"),
                csrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.UnsupportedMediaType,
                "UNSUPPORTED_CONTENT_TYPE");
        }

        // Pad valid JSON to the exact UTF-8 byte limit.

        var exact =
            json +
            new string(
                ' ',
                ResearchRequestLimits.ProjectMetadataBytes -
                    Encoding.UTF8.GetByteCount(json));

        var oversized = exact + " ";

        Assert.Equal(
            4096,
            Encoding.UTF8.GetByteCount(exact));

        Assert.Equal(
            4097,
            Encoding.UTF8.GetByteCount(oversized));

        // Known-length oversized request.

        using (var response =
            await SendContentAsync(
                client,
                method,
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
                "PROJECT_REQUEST_TOO_LARGE");
        }

        // Unknown-length oversized request.

        using (var content =
            new UnknownLengthJsonContent(oversized))
        {
            content.Headers.ContentType =
                new System.Net.Http.Headers.MediaTypeHeaderValue(
                    "application/json");

            Assert.Null(content.Headers.ContentLength);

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
                "PROJECT_REQUEST_TOO_LARGE");
        }

        await AssertProjectUnchangedAsync(
            client,
            original);

        // Exactly 4096 bytes must succeed.

        using var accepted =
            await SendContentAsync(
                client,
                method,
                path,
                new StringContent(
                    exact,
                    Encoding.UTF8,
                    "application/json"),
                csrf);

        var updated =
            await ReadAsync<ResearchProjectResponse>(
                accepted,
                rename
                    ? HttpStatusCode.OK
                    : HttpStatusCode.Created);

        Assert.True(
            accepted.Headers.CacheControl?.NoStore == true);

        if (rename)
        {
            Assert.Equal(
                original.Id,
                updated.Id);

            Assert.Equal(
                "Renamed Transport Project",
                updated.Name);

            Assert.Equal(
                original.Version + 1,
                updated.Version);

            Assert.Equal(
                original.CurrentRevisionId,
                updated.CurrentRevisionId);

            Assert.Single(
                (await ListProjectsAsync(client)).Items);
        }
        else
        {
            Assert.NotEqual(
                original.Id,
                updated.Id);

            Assert.Equal(
                "Second Transport Project",
                updated.Name);

            Assert.Equal(
                2,
                (await ListProjectsAsync(client)).Items.Count);
        }
    }

    // ---------------------------------------------------
    // Strict metadata JSON and validation ordering
    // ---------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MetadataMutationsRejectMalformedAndAmbiguousJson(
        bool rename)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var original =
            await CreateProjectAsync(client, csrf);

        var method =
            rename
                ? HttpMethod.Patch
                : HttpMethod.Post;

        var path =
            rename
                ? M03ResearchHttpFixture.ProjectPath(
                    original.Id)
                : ProjectsPath;

        var valid =
            rename
                ? RenameBody(
                    "Updated Project",
                    original.Version)
                : CreateBody(
                    "New Project");

        // CSRF validation precedes JSON parsing.
        //
        // Even malformed JSON must not bypass
        // the required security header.

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                method,
                path,
                "{",
                csrfToken: null))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.BadRequest,
                "INVALID_CSRF_TOKEN");
        }

        var invalidPayloads =
            new List<string>
            {
                "",
                "{",
                "null",
                "[]",
                "{}",

                valid.Replace(
                    "\"name\"",
                    "\"Name\"",
                    StringComparison.Ordinal),

                valid[..^1] +
                    ",\"name\":\"Duplicate Name\"}",

                valid[..^1] +
                    ",\"ownerUserId\":\"foreign\"}",

                valid[..^1] +
                    ",\"unexpected\":true}"
            };

        if (rename)
        {
            invalidPayloads.Add(
                JsonSerializer.Serialize(
                    new
                    {
                        name = "Updated Project",

                        expectedVersion =
                            original.Version.ToString()
                    },
                    WebJson));

            invalidPayloads.Add(
                RenameBody(
                    "Updated Project",
                    -1));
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
                "INVALID_INPUT");
        }

        await AssertProjectUnchangedAsync(
            client,
            original);
    }

    // ---------------------------------------------------
    // Workspace reader integration
    // ---------------------------------------------------

    [Fact]
    public async Task WorkspaceReaderPreservesValidationAndNoOpSave()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var original =
            await CreateProjectAsync(client, csrf);

        var path =
            M03ResearchHttpFixture.ProjectPath(
                original.Id)
            + "/workspace";

        using var loadedResponse =
            await client.GetAsync(path);

        var loaded =
            await ReadAsync<ResearchWorkspaceResponse>(
                loadedResponse,
                HttpStatusCode.OK);

        Assert.NotNull(loaded.Revision);

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Put,
                path,
                "{",
                csrfToken: null))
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
                path,
                "{",
                csrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.BadRequest,
                "INVALID_WORKSPACE");
        }

        var saveJson =
            JsonSerializer.Serialize(
                new
                {
                    expectedRevisionId =
                        loaded.Revision!.Id,

                    workspace =
                        loaded.Workspace
                },
                WebJson);

        using var savedResponse =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Put,
                path,
                saveJson,
                csrf);

        var saved =
            await ReadAsync<ResearchWorkspaceSaveResponse>(
                savedResponse,
                HttpStatusCode.OK);

        Assert.False(saved.CreatedNewRevision);

        Assert.Equal(
            loaded.Revision,
            saved.Revision);

        Assert.Equal(
            loaded.Project,
            saved.Project);

        await AssertProjectUnchangedAsync(
            client,
            original);
    }
}
