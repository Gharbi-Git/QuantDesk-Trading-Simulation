
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchRunConfigurationHttpSmokeTests
{
    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    private static string ConfigurationPath(
        Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}"
            + "/run-configurations";
    }

    private static string ConfigurationPath(
        Guid projectId,
        Guid configurationId)
    {
        return
            $"{ConfigurationPath(projectId)}/{configurationId:D}";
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

    private static void AssertNoStore(
        HttpResponseMessage response)
    {
        Assert.NotNull(
            response.Headers.CacheControl);

        Assert.True(
            response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task ConfigurationLifecycleWorksThroughAuthenticatedEndpoints()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        try
        {
            using var client =
                fixture.CreateOwnerClient();

            var csrf =
                await M03ResearchHttpFixture
                    .GetCsrfTokenAsync(client);

            // ------------------------------------------------
            // Create a research project through the real API.
            // ------------------------------------------------

            var projectBody =
                JsonSerializer.Serialize(
                    new
                    {
                        name =
                            "Run Configuration HTTP Research",

                        template = "modular",

                        blueprintVersion = "1.0"
                    },
                    WebJson);

            using var projectResponse =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    "/api/research/projects",
                    projectBody,
                    csrf);

            var project =
                await ReadAsync<ResearchProjectResponse>(
                    projectResponse,
                    HttpStatusCode.Created);

            Assert.Equal(
                1L,
                project.CurrentRevisionNumber);

            Assert.NotNull(
                project.CurrentRevisionId);

            var projectPath =
                M03ResearchHttpFixture.ProjectPath(
                    project.Id);

            var collectionPath =
                ConfigurationPath(project.Id);

            // ------------------------------------------------
            // Retrieve the authoritative Python file ID.
            // ------------------------------------------------

            using var workspaceResponse =
                await client.GetAsync(
                    $"{projectPath}/workspace");

            var workspace =
                await ReadAsync<ResearchWorkspaceResponse>(
                    workspaceResponse,
                    HttpStatusCode.OK);

            Assert.NotNull(workspace.Revision);

            Assert.Equal(
                project.CurrentRevisionId,
                workspace.Revision!.Id);

            var entryPoint =
                Assert.Single(
                    workspace.Workspace.Nodes,

                    node =>
                        node.Name == "main.py" &&
                        node.ParentId is null &&
                        node.Kind == "file");

            // ------------------------------------------------
            // GET: initially empty collection.
            // ------------------------------------------------

            using var emptyResponse =
                await client.GetAsync(
                    collectionPath);

            var empty =
                await ReadAsync<
                    ResearchRunConfigurationListResponse>(
                        emptyResponse,
                        HttpStatusCode.OK);

            AssertNoStore(emptyResponse);

            Assert.Equal(
                project.Id,
                empty.ProjectId);

            Assert.Equal(
                project.CurrentRevisionId,
                empty.CurrentRevisionId);

            Assert.Empty(empty.Items);

            // ------------------------------------------------
            // POST: create a persistent configuration.
            // ------------------------------------------------

            var createBody =
                JsonSerializer.Serialize(
                    new
                    {
                        name = "Volatility Research",

                        entryPointFileId =
                            entryPoint.Id,

                        mode = "research",

                        expectedRevisionId =
                            project.CurrentRevisionId,

                        environmentProfileId =
                            "python-default",

                        resourceProfileId =
                            "cpu-small",

                        parameters = new
                        {
                            seed = 42,
                            confidence = 0.99
                        }
                    },
                    WebJson);

            using var createdResponse =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Post,
                    collectionPath,
                    createBody,
                    csrf);

            var created =
                await ReadAsync<
                    ResearchRunConfigurationResponse>(
                        createdResponse,
                        HttpStatusCode.Created);

            AssertNoStore(createdResponse);

            Assert.NotEqual(
                Guid.Empty,
                created.Id);

            Assert.Equal(
                project.Id,
                created.ProjectId);

            Assert.Equal(
                "Volatility Research",
                created.Name);

            Assert.Equal(
                entryPoint.Id,
                created.EntryPointFileId);

            Assert.Equal(
                "research",
                created.Mode);

            Assert.Equal(
                0L,
                created.Version);

            Assert.Equal(
                42,
                created.Parameters
                    .GetProperty("seed")
                    .GetInt32());

            var detailPath =
                ConfigurationPath(
                    project.Id,
                    created.Id);

            Assert.Equal(
                detailPath,
                createdResponse.Headers.Location
                    ?.OriginalString);

            // ------------------------------------------------
            // GET: retrieve configuration detail.
            // ------------------------------------------------

            using var detailResponse =
                await client.GetAsync(
                    detailPath);

            var detail =
                await ReadAsync<
                    ResearchRunConfigurationViewResponse>(
                        detailResponse,
                        HttpStatusCode.OK);

            AssertNoStore(detailResponse);

            Assert.Equal(
                created.Id,
                detail.Configuration.Id);

            Assert.Equal(
                project.CurrentRevisionId,
                detail.WorkspaceRevisionId);

            Assert.Equal(
                "available",
                detail.EntryPoint.Status);

            Assert.Equal(
                "main.py",
                detail.EntryPoint.Path);

            Assert.True(
                detail.EntryPoint.IsAvailable);

            // ------------------------------------------------
            // PUT: update configuration metadata.
            // ------------------------------------------------

            var updateBody =
                JsonSerializer.Serialize(
                    new
                    {
                        name = "Portfolio Simulation",

                        entryPointFileId =
                            entryPoint.Id,

                        mode = "simulation",

                        expectedRevisionId =
                            project.CurrentRevisionId,

                        expectedVersion =
                            created.Version

                        // Omitted profiles select defaults.
                        // Omitted parameters are preserved.
                    },
                    WebJson);

            using var updatedResponse =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Put,
                    detailPath,
                    updateBody,
                    csrf);

            var updated =
                await ReadAsync<
                    ResearchRunConfigurationResponse>(
                        updatedResponse,
                        HttpStatusCode.OK);

            AssertNoStore(updatedResponse);

            Assert.Equal(
                created.Id,
                updated.Id);

            Assert.Equal(
                "Portfolio Simulation",
                updated.Name);

            Assert.Equal(
                "simulation",
                updated.Mode);

            Assert.Equal(
                created.Version + 1,
                updated.Version);

            Assert.Null(
                updated.EnvironmentProfileId);

            Assert.Null(
                updated.ResourceProfileId);

            Assert.Equal(
                42,
                updated.Parameters
                    .GetProperty("seed")
                    .GetInt32());

            Assert.Equal(
                0.99,
                updated.Parameters
                    .GetProperty("confidence")
                    .GetDouble());

            // ------------------------------------------------
            // GET: list committed configurations.
            // ------------------------------------------------

            using var listResponse =
                await client.GetAsync(
                    collectionPath);

            var list =
                await ReadAsync<
                    ResearchRunConfigurationListResponse>(
                        listResponse,
                        HttpStatusCode.OK);

            AssertNoStore(listResponse);

            var listed =
                Assert.Single(list.Items);

            Assert.Equal(
                updated.Id,
                listed.Configuration.Id);

            Assert.Equal(
                updated.Version,
                listed.Configuration.Version);

            Assert.Equal(
                updated.Name,
                listed.Configuration.Name);

            Assert.Equal(
                "simulation",
                listed.Configuration.Mode);

            Assert.Equal(
                project.CurrentRevisionId,
                listed.WorkspaceRevisionId);

            // ------------------------------------------------
            // DELETE: physically remove configuration.
            // ------------------------------------------------

            using var deletedResponse =
                await M03ResearchHttpFixture.SendAsync(
                    client,
                    HttpMethod.Delete,
                    $"{detailPath}?expectedVersion={updated.Version}",
                    null,
                    csrf);

            Assert.Equal(
                HttpStatusCode.NoContent,
                deletedResponse.StatusCode);

            Assert.Empty(
                await deletedResponse.Content
                    .ReadAsByteArrayAsync());

            // ------------------------------------------------
            // Verify that the configuration is absent.
            // ------------------------------------------------

            using var missingResponse =
                await client.GetAsync(
                    detailPath);

            Assert.Equal(
                HttpStatusCode.NotFound,
                missingResponse.StatusCode);

            using var finalListResponse =
                await client.GetAsync(
                    collectionPath);

            var finalList =
                await ReadAsync<
                    ResearchRunConfigurationListResponse>(
                        finalListResponse,
                        HttpStatusCode.OK);

            Assert.Empty(
                finalList.Items);

            // ------------------------------------------------
            // Verify the workspace remains unchanged.
            // ------------------------------------------------

            using var finalWorkspaceResponse =
                await client.GetAsync(
                    $"{projectPath}/workspace");

            var finalWorkspace =
                await ReadAsync<ResearchWorkspaceResponse>(
                    finalWorkspaceResponse,
                    HttpStatusCode.OK);

            Assert.Equal(
                workspace.Project,
                finalWorkspace.Project);

            Assert.Equal(
                workspace.Revision,
                finalWorkspace.Revision);

            Assert.Equal(
                workspace.Workspace.Nodes.ToArray(),
                finalWorkspace.Workspace.Nodes.ToArray());

            Assert.Equal(
                project.CurrentRevisionId,
                finalList.CurrentRevisionId);

            Assert.Equal(
                project.CurrentRevisionNumber,
                finalList.CurrentRevisionNumber);
        }
        finally
        {
            // The configuration should have been deleted.
            //
            // If an earlier assertion failed, remove any
            // remaining fixture-owned configurations before
            // the shared fixture removes its projects.

            await using var database =
                M03PostgreSqlTestDatabase.CreateContext();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            var ownerId =
                fixture.OwnerId;

            var otherOwnerId =
                fixture.OtherOwnerId;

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
}
