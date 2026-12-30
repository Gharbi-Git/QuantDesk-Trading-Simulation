
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using QuantDesk.Api.Research;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchCsrfSecurityTests
{
    private const string CsrfHeader =
        "X-CSRF-TOKEN";

    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus = HttpStatusCode.OK)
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

    private static async Task AssertInvalidCsrfAsync(
        HttpResponseMessage response)
    {
        var error =
            await ReadAsync<ResearchProjectErrorResponse>(
                response,
                HttpStatusCode.BadRequest);

        Assert.Equal(
            "INVALID_CSRF_TOKEN",
            error.Code);

        Assert.False(
            string.IsNullOrWhiteSpace(error.Error));

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);
    }

    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
            HttpClient client,
            string csrf)
    {
        var json =
            JsonSerializer.Serialize(
                new
                {
                    name = "CSRF Security Audit",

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

    private static async Task<ResearchWorkspaceResponse>
        LoadWorkspaceAsync(
            HttpClient client,
            Guid projectId)
    {
        using var response =
            await client.GetAsync(
                $"{M03ResearchHttpFixture.ProjectPath(projectId)}/workspace");

        return await ReadAsync<ResearchWorkspaceResponse>(
            response);
    }

    private static async Task AssertWorkspaceUnchangedAsync(
        HttpClient client,
        ResearchWorkspaceResponse original)
    {
        var current =
            await LoadWorkspaceAsync(
                client,
                original.Project.Id);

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
    }

    private sealed record MutationRoute(
        HttpMethod Method,
        string Path,
        string? Json);

    private static MutationRoute[] CreateMutationRoutes(
        ResearchProjectResponse project)
    {
        var projectPath =
            M03ResearchHttpFixture.ProjectPath(
                project.Id);

        var configurationPath =
            $"{projectPath}/run-configurations";

        var attachmentPath =
            $"{projectPath}/dataset-attachments";

        var configurationId =
            Guid.NewGuid();

        var attachmentId =
            Guid.NewGuid();

        return
        [
            new MutationRoute(
                HttpMethod.Post,
                M03ResearchHttpFixture.ProjectsPath,
                "{}"),

            new MutationRoute(
                HttpMethod.Patch,
                projectPath,
                "{}"),

            new MutationRoute(
                HttpMethod.Delete,
                $"{projectPath}?expectedVersion={project.Version}",
                null),

            new MutationRoute(
                HttpMethod.Put,
                $"{projectPath}/workspace",
                "{}"),

            new MutationRoute(
                HttpMethod.Post,
                configurationPath,
                "{}"),

            new MutationRoute(
                HttpMethod.Put,
                $"{configurationPath}/{configurationId:D}",
                "{}"),

            new MutationRoute(
                HttpMethod.Delete,
                $"{configurationPath}/{configurationId:D}?expectedVersion=0",
                null),

            new MutationRoute(
                HttpMethod.Post,
                attachmentPath,
                "{}"),

            new MutationRoute(
                HttpMethod.Delete,
                $"{attachmentPath}/{attachmentId:D}",
                null)
        ];
    }

    // ---------------------------------------------------
    // Header validation across every mutation route
    // ---------------------------------------------------

    [Theory]
    [InlineData("missing")]
    [InlineData("blank")]
    [InlineData("duplicate")]
    [InlineData("combined")]
    [InlineData("invalid")]
    public async Task AllResearchMutationsRejectInvalidCsrfHeaders(
        string scenario)
    {
        var resolver =
            new M03ResearchDatasetTestAccessResolver();

        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync(
                resolver);

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var project =
            await CreateProjectAsync(
                client,
                csrf);

        var original =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        foreach (var route in CreateMutationRoutes(project))
        {
            using var request =
                new HttpRequestMessage(
                    route.Method,
                    route.Path);

            if (route.Json is not null)
            {
                request.Content =
                    new StringContent(
                        route.Json,
                        Encoding.UTF8,
                        "application/json");
            }

            switch (scenario)
            {
                case "missing":

                    // No request token header.

                    break;

                case "blank":

                    Assert.True(
                        request.Headers.TryAddWithoutValidation(
                            CsrfHeader,
                            ""));

                    break;

                case "duplicate":

                    Assert.True(
                        request.Headers.TryAddWithoutValidation(
                            CsrfHeader,
                            new[] { csrf, csrf }));

                    break;

                case "combined":

                    Assert.True(
                        request.Headers.TryAddWithoutValidation(
                            CsrfHeader,
                            $"{csrf},{csrf}"));

                    break;

                case "invalid":

                    Assert.True(
                        request.Headers.TryAddWithoutValidation(
                            CsrfHeader,
                            "invalid-csrf-token"));

                    break;

                default:

                    throw new ArgumentOutOfRangeException(
                        nameof(scenario));
            }

            using var response =
                await client.SendAsync(request);

            await AssertInvalidCsrfAsync(response);
        }

        // Rejected requests must never reach the
        // dataset authorization provider.

        Assert.Equal(0, resolver.Calls);

        // The existing project remains active.
        // Its metadata and source are unchanged.

        await AssertWorkspaceUnchangedAsync(
            client,
            original);

        using var projectsResponse =
            await client.GetAsync(
                M03ResearchHttpFixture.ProjectsPath);

        Assert.Equal(
            HttpStatusCode.OK,
            projectsResponse.StatusCode);

        using var projects =
            JsonDocument.Parse(
                await projectsResponse.Content
                    .ReadAsStringAsync());

        Assert.Single(
            projects.RootElement
                .GetProperty("items")
                .EnumerateArray()
                .ToArray());

        var projectPath =
            M03ResearchHttpFixture.ProjectPath(
                project.Id);

        using var configurationsResponse =
            await client.GetAsync(
                $"{projectPath}/run-configurations");

        var configurations =
            await ReadAsync<
                ResearchRunConfigurationListResponse>(
                    configurationsResponse);

        Assert.Empty(
            configurations.Items);

        using var attachmentsResponse =
            await client.GetAsync(
                $"{projectPath}/dataset-attachments");

        var attachments =
            await ReadAsync<
                ResearchDatasetAttachmentListResponse>(
                    attachmentsResponse);

        Assert.Empty(
            attachments.Items);
    }

    // ---------------------------------------------------
    // Reject form-only antiforgery tokens
    // ---------------------------------------------------

    [Fact]
    public async Task DeleteRoutesRejectFormOnlyAntiforgeryTokens()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var csrf =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var project =
            await CreateProjectAsync(
                client,
                csrf);

        var original =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        var projectPath =
            M03ResearchHttpFixture.ProjectPath(
                project.Id);

        var paths =
            new[]
            {
                $"{projectPath}?expectedVersion={project.Version}",

                $"{projectPath}/run-configurations/{Guid.NewGuid():D}?expectedVersion=0",

                $"{projectPath}/dataset-attachments/{Guid.NewGuid():D}"
            };

        foreach (var path in paths)
        {
            using var request =
                new HttpRequestMessage(
                    HttpMethod.Delete,
                    path);

            // The form contains a genuine antiforgery
            // token, but the required header is absent.

            request.Content =
                new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["__RequestVerificationToken"] =
                            csrf
                    });

            Assert.False(
                request.Headers.Contains(CsrfHeader));

            using var response =
                await client.SendAsync(request);

            await AssertInvalidCsrfAsync(response);
        }

        // In particular, the actual project deletion
        // must not have succeeded.

        await AssertWorkspaceUnchangedAsync(
            client,
            original);

        // A properly authenticated request containing
        // the genuine header token still succeeds.

        using var accepted =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Delete,
                $"{projectPath}?expectedVersion={project.Version}",
                csrfToken: csrf);

        Assert.Equal(
            HttpStatusCode.NoContent,
            accepted.StatusCode);

        using var deleted =
            await client.GetAsync(
                projectPath);

        Assert.Equal(
            HttpStatusCode.NotFound,
            deleted.StatusCode);
    }
}
