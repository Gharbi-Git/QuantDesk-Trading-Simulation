
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchDatasetAttachmentHttpSmokeTests
{
    private const string DatasetId = "equities-aapl";

    private const string DatasetVersion = "v2026-12-01";

    private const string Alias = "aapl_prices";

    private static readonly JsonSerializerOptions WebJson =
        new(JsonSerializerDefaults.Web);

    private static string CollectionPath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}"
            + "/dataset-attachments";
    }

    private static string DetailPath(
        Guid projectId,
        Guid attachmentId)
    {
        return
            $"{CollectionPath(projectId)}/{attachmentId:D}";
    }

    private static string WorkspacePath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}"
            + "/workspace";
    }

    private static string CreateBody(
        string format,
        string datasetVersion = DatasetVersion)
    {
        return JsonSerializer.Serialize(
            new
            {
                datasetId = DatasetId,

                datasetVersion,

                alias = Alias,

                format
            },
            WebJson);
    }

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

    private static void AssertNoStore(
        HttpResponseMessage response)
    {
        Assert.True(
            response.Headers.CacheControl?.NoStore == true);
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

        AssertNoStore(response);
    }

    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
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
                WorkspacePath(projectId));

        return await ReadAsync<
            ResearchWorkspaceResponse>(
                response);
    }

    private static async Task<
        ResearchDatasetAttachmentListResponse>
        LoadAttachmentsAsync(
            HttpClient client,
            Guid projectId)
    {
        using var response =
            await client.GetAsync(
                CollectionPath(projectId));

        AssertNoStore(response);

        return await ReadAsync<
            ResearchDatasetAttachmentListResponse>(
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
                .OrderBy(node => node.Id)
                .ToArray(),

            current.Workspace.Nodes
                .OrderBy(node => node.Id)
                .ToArray());
    }

    // ---------------------------------------------------
    // Authorized HTTP lifecycle
    // ---------------------------------------------------

    [Theory]
    [InlineData(DatasetFormat.Csv, "csv")]
    [InlineData(DatasetFormat.Parquet, "parquet")]
    public async Task AuthorizedAttachmentLifecycleWorksThroughAllRoutes(
        DatasetFormat format,
        string wireFormat)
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
                csrf,
                "Dataset Attachment HTTP Research");

        var originalWorkspace =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        var collection =
            CollectionPath(project.Id);

        // Initially no attachment exists.

        var empty =
            await LoadAttachmentsAsync(
                client,
                project.Id);

        Assert.Equal(
            project.Id,
            empty.ProjectId);

        Assert.Empty(empty.Items);

        Assert.Equal(0, resolver.Calls);

        // Authorize only the exact test reference.

        resolver.Allow(
            fixture.OwnerId,
            project.Id,
            DatasetId,
            DatasetVersion,
            format);

        // POST: persist the authorized attachment.

        using var createdResponse =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                collection,
                CreateBody(wireFormat),
                csrf);

        var created =
            await ReadAsync<
                ResearchDatasetAttachmentResponse>(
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
            DatasetId,
            created.DatasetId);

        Assert.Equal(
            DatasetVersion,
            created.DatasetVersion);

        Assert.Equal(
            Alias,
            created.Alias);

        Assert.Equal(
            wireFormat,
            created.Format);

        Assert.Equal(
            $"{Alias}.{wireFormat}",
            created.LogicalFileName);

        Assert.Equal(
            DateTimeKind.Utc,
            created.CreatedAtUtc.Kind);

        Assert.Equal(1, resolver.Calls);

        var detail =
            DetailPath(
                project.Id,
                created.Id);

        Assert.Equal(
            detail,
            createdResponse.Headers.Location
                ?.OriginalString);

        // GET: retrieve the committed attachment.

        using (var response =
            await client.GetAsync(detail))
        {
            AssertNoStore(response);

            var loaded =
                await ReadAsync<
                    ResearchDatasetAttachmentResponse>(
                        response);

            Assert.Equal(
                created,
                loaded);
        }

        // GET: retrieve the committed collection.

        var list =
            await LoadAttachmentsAsync(
                client,
                project.Id);

        Assert.Equal(
            created,
            Assert.Single(list.Items));

        // A different dataset version is not authorized.

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                collection,
                CreateBody(
                    wireFormat,
                    "v2026-12-02"),
                csrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_UNAVAILABLE");
        }

        Assert.Equal(2, resolver.Calls);

        // Revoke the previously authorized dataset.
        // Persisted metadata remains readable.

        Assert.True(
            resolver.Revoke(
                fixture.OwnerId,
                project.Id,
                DatasetId,
                DatasetVersion,
                format));

        using (var response =
            await client.GetAsync(detail))
        {
            var retained =
                await ReadAsync<
                    ResearchDatasetAttachmentResponse>(
                        response);

            Assert.Equal(
                created,
                retained);
        }

        Assert.Equal(
            created,
            Assert.Single(
                (await LoadAttachmentsAsync(
                    client,
                    project.Id)).Items));

        // DELETE: removal must work despite revocation.

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Delete,
                detail,
                csrfToken: csrf))
        {
            Assert.Equal(
                HttpStatusCode.NoContent,
                response.StatusCode);

            AssertNoStore(response);

            Assert.Empty(
                await response.Content
                    .ReadAsByteArrayAsync());
        }

        // Reads and deletion did not call the resolver.

        Assert.Equal(2, resolver.Calls);

        using (var response =
            await client.GetAsync(detail))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_ATTACHMENT_NOT_FOUND");
        }

        var final =
            await LoadAttachmentsAsync(
                client,
                project.Id);

        Assert.Empty(final.Items);

        // Verify that attachment operations did not
        // modify the workspace or project metadata.

        await AssertWorkspaceUnchangedAsync(
            client,
            originalWorkspace);

        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        Assert.Equal(
            0,

            await database.DatasetAttachments
                .CountAsync(attachment =>
                    attachment.ProjectId == project.Id));

        Assert.Equal(
            project.CurrentRevisionNumber,

            await database.WorkspaceRevisions
                .LongCountAsync(revision =>
                    revision.ProjectId == project.Id));

        Assert.Equal(
            project.CurrentRevisionNumber,

            await database.SourceArchives
                .LongCountAsync(archive =>
                    archive.ProjectId == project.Id));
    }

    // ---------------------------------------------------
    // Default production fail-closed behavior
    // ---------------------------------------------------

    [Fact]
    public async Task DefaultResolverDeniesCreationButAllowsExistingReferenceRemoval()
    {
        // Do not supply a test authorization override.
        //
        // The production resolver registration
        // must remain in effect.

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
                csrf,
                "Fail Closed Dataset Research");

        var originalWorkspace =
            await LoadWorkspaceAsync(
                client,
                project.Id);

        var collection =
            CollectionPath(project.Id);

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                collection,
                CreateBody("csv"),
                csrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_UNAVAILABLE");
        }

        Assert.Empty(
            (await LoadAttachmentsAsync(
                client,
                project.Id)).Items);

        // Seed a previously persisted reference.
        //
        // This is test-only database setup, simulating
        // an attachment created before its dataset
        // provider became unavailable.

        ResearchDatasetAttachmentResponse existing;

        await using (var database =
            M03PostgreSqlTestDatabase.CreateContext())
        {
            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(database);

            var domainProject =
                await database.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.Id == project.Id &&
                        candidate.OwnerUserId ==
                            fixture.OwnerId &&
                        candidate.DeletedAtUtc == null);

            var timestamp =
                DateTime.UtcNow;

            timestamp =
                new DateTime(
                    timestamp.Ticks -
                        timestamp.Ticks % 10,
                    DateTimeKind.Utc);

            if (timestamp < domainProject.UpdatedAtUtc)
            {
                timestamp =
                    domainProject.UpdatedAtUtc;
            }

            var attachment =
                DatasetAttachment.Create(
                    domainProject,
                    DatasetId,
                    DatasetVersion,
                    Alias,
                    DatasetFormat.Csv,
                    timestamp);

            database.DatasetAttachments.Add(
                attachment);

            await database.SaveChangesAsync();

            var persisted =
                await database.DatasetAttachments
                    .AsNoTracking()
                    .SingleAsync(candidate =>
                        candidate.Id == attachment.Id);

            existing =
                ResearchDatasetAttachmentResponse
                    .FromSnapshot(
                        ResearchDatasetAttachmentSnapshot
                            .FromAttachment(persisted));
        }

        var detail =
            DetailPath(
                project.Id,
                existing.Id);

        // The unavailable production resolver must
        // not interfere with metadata retrieval.

        var list =
            await LoadAttachmentsAsync(
                client,
                project.Id);

        Assert.Equal(
            existing,
            Assert.Single(list.Items));

        using (var response =
            await client.GetAsync(detail))
        {
            var loaded =
                await ReadAsync<
                    ResearchDatasetAttachmentResponse>(
                        response);

            Assert.Equal(
                existing,
                loaded);
        }

        // Reference removal remains available.

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Delete,
                detail,
                csrfToken: csrf))
        {
            Assert.Equal(
                HttpStatusCode.NoContent,
                response.StatusCode);

            AssertNoStore(response);
        }

        Assert.Empty(
            (await LoadAttachmentsAsync(
                client,
                project.Id)).Items);

        // Removing the attachment does not make
        // the underlying dataset authorized.

        using (var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                collection,
                CreateBody("csv"),
                csrf))
        {
            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "DATASET_UNAVAILABLE");
        }

        Assert.Empty(
            (await LoadAttachmentsAsync(
                client,
                project.Id)).Items);

        await AssertWorkspaceUnchangedAsync(
            client,
            originalWorkspace);
    }
}
