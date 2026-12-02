
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchWorkspaceHistoryHttpTests
{
    private static string HistoryPath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}/revisions";
    }

    private static string RevisionPath(
        Guid projectId,
        Guid revisionId)
    {
        return $"{HistoryPath(projectId)}/{revisionId:D}";
    }

    private static string WorkspacePath(Guid projectId)
    {
        return
            $"{M03ResearchHttpFixture.ProjectPath(projectId)}/workspace";
    }

    private static async Task<T> ReadAsync<T>(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus = HttpStatusCode.OK)
        where T : class
    {
        Assert.Equal(
            expectedStatus,
            response.StatusCode);

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        var result =
            await response.Content.ReadFromJsonAsync<T>();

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

    private static async Task<ResearchProjectResponse>
        CreateProjectAsync(
            HttpClient client,
            string name)
    {
        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var json =
            JsonSerializer.Serialize(
                new
                {
                    name,
                    template = "blank",
                    blueprintVersion = "1.0"
                });

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Post,
                M03ResearchHttpFixture.ProjectsPath,
                json,
                token);

        return await ReadAsync<ResearchProjectResponse>(
            response,
            HttpStatusCode.Created);
    }

    private static async Task<ResearchWorkspaceSaveResponse>
        SaveAsync(
            HttpClient client,
            Guid projectId,
            Guid? expectedRevisionId,
            string source)
    {
        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(client);

        var body =
            JsonSerializer.Serialize(
                new
                {
                    expectedRevisionId,
                    workspace = new
                    {
                        nodes = new[]
                        {
                            new
                            {
                                id = "research-main",
                                parentId = (string?)null,
                                name = "main.py",
                                kind = "file",
                                content = source
                            }
                        }
                    }
                });

        using var response =
            await M03ResearchHttpFixture.SendAsync(
                client,
                HttpMethod.Put,
                WorkspacePath(projectId),
                body,
                token);

        var saved =
            await ReadAsync<
                ResearchWorkspaceSaveResponse>(
                    response);

        Assert.True(saved.CreatedNewRevision);

        return saved;
    }

    private static async Task<ResearchWorkspaceHistoryResponse>
        ListAsync(
            HttpClient client,
            Guid projectId,
            string query = "")
    {
        using var response =
            await client.GetAsync(
                HistoryPath(projectId) + query);

        return await ReadAsync<
            ResearchWorkspaceHistoryResponse>(
                response);
    }

    private static async Task<HistoricalResearchWorkspaceResponse>
        GetRevisionAsync(
            HttpClient client,
            Guid projectId,
            Guid revisionId)
    {
        using var response =
            await client.GetAsync(
                RevisionPath(
                    projectId,
                    revisionId));

        return await ReadAsync<
            HistoricalResearchWorkspaceResponse>(
                response);
    }

    private static async Task AssertPersistenceCountsAsync(
        Guid projectId,
        int expectedCount)
    {
        await using var database =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(database);

        Assert.Equal(
            expectedCount,
            await database.WorkspaceRevisions
                .CountAsync(revision =>
                    revision.ProjectId == projectId));

        Assert.Equal(
            expectedCount,
            await database.SourceArchives
                .CountAsync(archive =>
                    archive.ProjectId == projectId));
    }

    [Fact]
    public async Task HistorySupportsStableCursorPagination()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "Paginated Research");

        var second =
            await SaveAsync(
                client,
                project.Id,
                project.CurrentRevisionId,
                "revision = 2\n");

        var third =
            await SaveAsync(
                client,
                project.Id,
                second.Revision.Id,
                "revision = 3\n");

        var defaultPage =
            await ListAsync(
                client,
                project.Id);

        Assert.Equal(
            project.Id,
            defaultPage.ProjectId);

        Assert.Equal(
            third.Revision.Id,
            defaultPage.CurrentRevisionId);

        Assert.Equal(
            3L,
            defaultPage.CurrentRevisionNumber);

        Assert.Equal(
            50,
            defaultPage.Limit);

        Assert.Equal(
            new long[] { 3, 2, 1 },
            defaultPage.Items
                .Select(item => item.RevisionNumber)
                .ToArray());

        Assert.False(defaultPage.HasMore);

        Assert.Null(
            defaultPage.NextBeforeRevisionNumber);

        var firstPage =
            await ListAsync(
                client,
                project.Id,
                "?limit=2");

        Assert.Equal(
            2,
            firstPage.Limit);

        Assert.Equal(
            new long[] { 3, 2 },
            firstPage.Items
                .Select(item => item.RevisionNumber)
                .ToArray());

        Assert.True(firstPage.HasMore);

        Assert.Equal(
            2L,
            firstPage.NextBeforeRevisionNumber);

        // Create a new revision between page requests.
        // The existing cursor must still retrieve
        // older revisions without repeating records.

        var fourth =
            await SaveAsync(
                client,
                project.Id,
                third.Revision.Id,
                "revision = 4\n");

        var secondPage =
            await ListAsync(
                client,
                project.Id,
                $"?limit=2&beforeRevisionNumber={firstPage.NextBeforeRevisionNumber}");

        var oldest =
            Assert.Single(secondPage.Items);

        Assert.Equal(
            1L,
            oldest.RevisionNumber);

        Assert.Equal(
            project.CurrentRevisionId,
            oldest.Id);

        Assert.Equal(
            4L,
            secondPage.CurrentRevisionNumber);

        Assert.Equal(
            fourth.Revision.Id,
            secondPage.CurrentRevisionId);

        Assert.False(secondPage.HasMore);

        Assert.Null(
            secondPage.NextBeforeRevisionNumber);

        // A cursor before revision 1 produces
        // an empty page, not an error.

        var empty =
            await ListAsync(
                client,
                project.Id,
                "?beforeRevisionNumber=1");

        Assert.Empty(empty.Items);

        Assert.False(empty.HasMore);

        Assert.Null(
            empty.NextBeforeRevisionNumber);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedCount: 4);
    }

    [Fact]
    public async Task HistoricalWorkspacePreservesExactSourceAndMetadata()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "Historical Source");

        const string originalSource =
            "# Analyse de volatilité\r\n"
            + "label = \"Σ — تقلب\"\r\n"
            + "print(label)\r\n";

        var second =
            await SaveAsync(
                client,
                project.Id,
                project.CurrentRevisionId,
                originalSource);

        var third =
            await SaveAsync(
                client,
                project.Id,
                second.Revision.Id,
                "print('Updated research')\n");

        // Revision 1 was an empty blank workspace.

        var initial =
            await GetRevisionAsync(
                client,
                project.Id,
                project.CurrentRevisionId!.Value);

        Assert.Equal(
            1L,
            initial.Revision.RevisionNumber);

        Assert.Equal(
            1,
            initial.Revision.EntryCount);

        Assert.Empty(
            initial.Workspace.Nodes);

        // Revision 2 must retain its exact original
        // Unicode and Windows line endings.

        var historical =
            await GetRevisionAsync(
                client,
                project.Id,
                second.Revision.Id);

        Assert.Equal(
            second.Revision,
            historical.Revision);

        var node =
            Assert.Single(
                historical.Workspace.Nodes);

        Assert.Equal(
            "research-main",
            node.Id);

        Assert.Null(node.ParentId);

        Assert.Equal(
            "main.py",
            node.Name);

        Assert.Equal(
            "file",
            node.Kind);

        Assert.Equal(
            originalSource,
            node.Content);

        var latest =
            await GetRevisionAsync(
                client,
                project.Id,
                third.Revision.Id);

        Assert.Equal(
            third.Revision,
            latest.Revision);

        Assert.Equal(
            "print('Updated research')\n",
            Assert.Single(
                latest.Workspace.Nodes).Content);

        // Verify the history list does not include
        // actual source contents or internal archive IDs.

        using var listResponse =
            await client.GetAsync(
                HistoryPath(project.Id));

        Assert.Equal(
            HttpStatusCode.OK,
            listResponse.StatusCode);

        using var listDocument =
            JsonDocument.Parse(
                await listResponse.Content
                    .ReadAsStringAsync());

        foreach (var item in listDocument.RootElement
                     .GetProperty("items")
                     .EnumerateArray())
        {
            Assert.False(
                item.TryGetProperty("content", out _));

            Assert.False(
                item.TryGetProperty("nodes", out _));

            Assert.False(
                item.TryGetProperty("workspace", out _));

            Assert.False(
                item.TryGetProperty("sourceArchiveId", out _));

            Assert.False(
                item.TryGetProperty("ownerUserId", out _));
        }

        using var detailResponse =
            await client.GetAsync(
                RevisionPath(
                    project.Id,
                    second.Revision.Id));

        Assert.Equal(
            HttpStatusCode.OK,
            detailResponse.StatusCode);

        using var detailDocument =
            JsonDocument.Parse(
                await detailResponse.Content
                    .ReadAsStringAsync());

        Assert.False(
            detailDocument.RootElement
                .TryGetProperty("project", out _));

        Assert.False(
            detailDocument.RootElement
                .GetProperty("revision")
                .TryGetProperty("sourceArchiveId", out _));

        // Reading an older revision must not change
        // the current project revision pointer.

        using var currentResponse =
            await client.GetAsync(
                WorkspacePath(project.Id));

        var current =
            await ReadAsync<
                ResearchWorkspaceResponse>(
                    currentResponse);

        Assert.Equal(
            third.Project,
            current.Project);

        Assert.Equal(
            third.Revision,
            current.Revision);

        Assert.Equal(
            "print('Updated research')\n",
            Assert.Single(
                current.Workspace.Nodes).Content);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedCount: 3);
    }

    [Fact]
    public async Task RevisionHistoryEnforcesOwnershipAndProjectScope()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var owner =
            fixture.CreateOwnerClient();

        using var other =
            fixture.CreateOtherOwnerClient();

        var first =
            await CreateProjectAsync(
                owner,
                "First Private Research");

        var second =
            await CreateProjectAsync(
                owner,
                "Second Private Research");

        var foreign =
            await CreateProjectAsync(
                other,
                "Foreign Research");

        var revisionId =
            first.CurrentRevisionId!.Value;

        using var missingHistory =
            await owner.GetAsync(
                HistoryPath(Guid.NewGuid()));

        await AssertErrorAsync(
            missingHistory,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");

        var expectedHistoryError =
            await missingHistory.Content
                .ReadAsStringAsync();

        using var foreignHistory =
            await other.GetAsync(
                HistoryPath(first.Id));

        await AssertErrorAsync(
            foreignHistory,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");

        Assert.Equal(
            expectedHistoryError,
            await foreignHistory.Content
                .ReadAsStringAsync());

        using var missingRevision =
            await owner.GetAsync(
                RevisionPath(
                    first.Id,
                    Guid.NewGuid()));

        await AssertErrorAsync(
            missingRevision,
            HttpStatusCode.NotFound,
            "WORKSPACE_REVISION_NOT_FOUND");

        var expectedRevisionError =
            await missingRevision.Content
                .ReadAsStringAsync();

        // A valid revision identifier must not allow
        // access through an incorrect project route.

        var inaccessibleRequests =
            new (HttpClient Client,
                 Guid ProjectId,
                 Guid RevisionId)[]
            {
                (
                    other,
                    first.Id,
                    revisionId
                ),
                (
                    owner,
                    second.Id,
                    revisionId
                ),
                (
                    owner,
                    first.Id,
                    foreign.CurrentRevisionId!.Value
                ),
                (
                    owner,
                    Guid.NewGuid(),
                    revisionId
                ),
                (
                    owner,
                    foreign.Id,
                    foreign.CurrentRevisionId!.Value
                )
            };

        foreach (var request in inaccessibleRequests)
        {
            using var response =
                await request.Client.GetAsync(
                    RevisionPath(
                        request.ProjectId,
                        request.RevisionId));

            await AssertErrorAsync(
                response,
                HttpStatusCode.NotFound,
                "WORKSPACE_REVISION_NOT_FOUND");

            Assert.Equal(
                expectedRevisionError,
                await response.Content
                    .ReadAsStringAsync());
        }

        // The legitimate owner retains access.

        var accessible =
            await GetRevisionAsync(
                owner,
                first.Id,
                revisionId);

        Assert.Equal(
            revisionId,
            accessible.Revision.Id);

        // Soft deletion removes access to
        // all revisions of the project.

        var token =
            await M03ResearchHttpFixture
                .GetCsrfTokenAsync(owner);

        using var deletion =
            await M03ResearchHttpFixture.SendAsync(
                owner,
                HttpMethod.Delete,
                M03ResearchHttpFixture.ProjectPath(first.Id)
                    + $"?expectedVersion={first.Version}",
                csrfToken: token);

        Assert.Equal(
            HttpStatusCode.NoContent,
            deletion.StatusCode);

        using var deletedHistory =
            await owner.GetAsync(
                HistoryPath(first.Id));

        await AssertErrorAsync(
            deletedHistory,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");

        Assert.Equal(
            expectedHistoryError,
            await deletedHistory.Content
                .ReadAsStringAsync());

        using var deletedRevision =
            await owner.GetAsync(
                RevisionPath(
                    first.Id,
                    revisionId));

        await AssertErrorAsync(
            deletedRevision,
            HttpStatusCode.NotFound,
            "WORKSPACE_REVISION_NOT_FOUND");

        Assert.Equal(
            expectedRevisionError,
            await deletedRevision.Content
                .ReadAsStringAsync());

        // Soft deletion does not physically
        // destroy immutable research history.

        await AssertPersistenceCountsAsync(
            first.Id,
            expectedCount: 1);
    }

    [Fact]
    public async Task LegacyUnsavedProjectReturnsEmptyHistory()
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
                    "Legacy History",
                    ResearchProjectTemplate.Options,
                    DateTime.UtcNow);

            database.ResearchProjects.Add(project);

            await database.SaveChangesAsync();

            projectId = project.Id;
        }

        using var client =
            fixture.CreateOwnerClient();

        var history =
            await ListAsync(
                client,
                projectId);

        Assert.Equal(
            projectId,
            history.ProjectId);

        Assert.Null(history.CurrentRevisionId);

        Assert.Equal(
            0L,
            history.CurrentRevisionNumber);

        Assert.Empty(history.Items);

        Assert.False(history.HasMore);

        Assert.Null(
            history.NextBeforeRevisionNumber);

        using var response =
            await client.GetAsync(
                RevisionPath(
                    projectId,
                    Guid.NewGuid()));

        await AssertErrorAsync(
            response,
            HttpStatusCode.NotFound,
            "WORKSPACE_REVISION_NOT_FOUND");

        await AssertPersistenceCountsAsync(
            projectId,
            expectedCount: 0);
    }

    [Fact]
    public async Task InvalidPaginationIsRejected()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "Pagination Validation");

        var invalidQueries = new[]
        {
            "?limit=0",
            "?limit=-1",
            "?limit=101",
            "?limit=invalid",
            "?limit=",
            "?limit=1.5",
            "?limit=2147483648",
            "?limit=1&limit=2",
            "?beforeRevisionNumber=0",
            "?beforeRevisionNumber=-1",
            "?beforeRevisionNumber=invalid",
            "?beforeRevisionNumber=",
            "?beforeRevisionNumber=1.5",
            "?beforeRevisionNumber=9223372036854775808",
            "?beforeRevisionNumber=1&beforeRevisionNumber=2"
        };

        foreach (var query in invalidQueries)
        {
            using var response =
                await client.GetAsync(
                    HistoryPath(project.Id) + query);

            await AssertErrorAsync(
                response,
                HttpStatusCode.BadRequest,
                "INVALID_PAGINATION");
        }

        var minimum =
            await ListAsync(
                client,
                project.Id,
                "?limit=1");

        Assert.Equal(1, minimum.Limit);

        Assert.Single(minimum.Items);

        var maximum =
            await ListAsync(
                client,
                project.Id,
                "?limit=100");

        Assert.Equal(100, maximum.Limit);

        Assert.Single(maximum.Items);

        var upperCursor =
            await ListAsync(
                client,
                project.Id,
                "?beforeRevisionNumber=9223372036854775807");

        Assert.Single(upperCursor.Items);

        await AssertPersistenceCountsAsync(
            project.Id,
            expectedCount: 1);
    }

    [Fact]
    public async Task EmptyIdentifiersReturnNotFound()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var project =
            await CreateProjectAsync(
                client,
                "Identifier Validation");

        using var emptyProject =
            await client.GetAsync(
                HistoryPath(Guid.Empty));

        await AssertErrorAsync(
            emptyProject,
            HttpStatusCode.NotFound,
            "PROJECT_NOT_FOUND");

        using var emptyRevision =
            await client.GetAsync(
                RevisionPath(
                    project.Id,
                    Guid.Empty));

        await AssertErrorAsync(
            emptyRevision,
            HttpStatusCode.NotFound,
            "WORKSPACE_REVISION_NOT_FOUND");

        using var emptyProjectRevision =
            await client.GetAsync(
                RevisionPath(
                    Guid.Empty,
                    project.CurrentRevisionId!.Value));

        await AssertErrorAsync(
            emptyProjectRevision,
            HttpStatusCode.NotFound,
            "WORKSPACE_REVISION_NOT_FOUND");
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
    public async Task HistoryEnforcesPlayerAuthorization(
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
                "Protected History");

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

        var paths = new[]
        {
            HistoryPath(project.Id),

            RevisionPath(
                project.Id,
                project.CurrentRevisionId!.Value)
        };

        foreach (var path in paths)
        {
            using var response =
                await client.GetAsync(path);

            Assert.Equal(
                (HttpStatusCode)expectedStatus,
                response.StatusCode);
        }
    }
}
