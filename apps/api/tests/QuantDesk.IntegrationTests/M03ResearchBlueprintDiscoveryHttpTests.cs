
using System.Net;
using System.Text.Json;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchBlueprintDiscoveryHttpTests
{
    private const string BlueprintsPath =
        "/api/research/blueprints";

    private static async Task<JsonDocument> ReadResponseAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus)
    {
        Assert.Equal(
            expectedStatus,
            response.StatusCode);

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        return JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PlayerCanDiscoverAllActiveBlueprints()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        // Discovery is read-only and must not require
        // an antiforgery token.

        using var response =
            await client.GetAsync(BlueprintsPath);

        using var document =
            await ReadResponseAsync(
                response,
                HttpStatusCode.OK);

        var items = document.RootElement
            .GetProperty("items")
            .EnumerateArray()
            .ToArray();

        Assert.Equal(5, items.Length);

        Assert.Equal(
            new[]
            {
                "blank",
                "exploratory",
                "modular",
                "experiment",
                "pipeline"
            },
            items.Select(item =>
                item.GetProperty("identifier")
                    .GetString())
                .ToArray());

        foreach (var item in items)
        {
            Assert.Equal(
                "1.0",
                item.GetProperty("version")
                    .GetString());

            Assert.False(
                string.IsNullOrWhiteSpace(
                    item.GetProperty("displayName")
                        .GetString()));

            Assert.False(
                string.IsNullOrWhiteSpace(
                    item.GetProperty("description")
                        .GetString()));

            Assert.True(
                item.GetProperty("methodology")
                    .GetArrayLength() > 0);

            Assert.True(
                item.GetProperty("recommendedApplications")
                    .GetArrayLength() > 0);

            Assert.False(
                item.TryGetProperty(
                    "ownerUserId",
                    out _));

            Assert.False(
                item.TryGetProperty(
                    "selection",
                    out _));

            Assert.False(
                item.TryGetProperty(
                    "sourceArchiveId",
                    out _));
        }

        // Discovery must not create research projects.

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

        Assert.Equal(
            0,
            projects.RootElement
                .GetProperty("items")
                .GetArrayLength());
    }

    [Theory]
    [InlineData(
        "blank",
        "unrestricted",
        0,
        null)]

    [InlineData(
        "exploratory",
        "lightweight",
        6,
        "research/explore.py")]

    [InlineData(
        "modular",
        "intermediate",
        13,
        "main.py")]

    [InlineData(
        "experiment",
        "advanced",
        10,
        "experiments/experiment_001.py")]

    [InlineData(
        "pipeline",
        "advanced",
        10,
        "pipeline.py")]
    public async Task PlayerCanReadExactAndActiveBlueprintVersion(
        string identifier,
        string complexity,
        int expectedNodeCount,
        string? expectedEntryPoint)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        var path =
            $"{BlueprintsPath}/{identifier}";

        using var exactResponse =
            await client.GetAsync(
                path + "?version=1.0");

        using var exactDocument =
            await ReadResponseAsync(
                exactResponse,
                HttpStatusCode.OK);

        var root = exactDocument.RootElement;

        Assert.Equal(
            identifier,
            root.GetProperty("identifier")
                .GetString());

        Assert.Equal(
            "1.0",
            root.GetProperty("version")
                .GetString());

        Assert.Equal(
            complexity,
            root.GetProperty("complexity")
                .GetString());

        Assert.Equal(
            expectedEntryPoint,
            root.GetProperty("suggestedEntryPoint")
                .GetString());

        var nodes = root
            .GetProperty("nodes")
            .EnumerateArray()
            .ToArray();

        Assert.Equal(
            expectedNodeCount,
            nodes.Length);

        var paths = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var node in nodes)
        {
            var nodePath =
                node.GetProperty("path")
                    .GetString();

            var kind =
                node.GetProperty("kind")
                    .GetString();

            Assert.False(
                string.IsNullOrWhiteSpace(nodePath));

            Assert.True(
                paths.Add(nodePath!));

            Assert.True(
                kind is "file" or "folder");

            Assert.False(
                string.IsNullOrWhiteSpace(
                    node.GetProperty("description")
                        .GetString()));

            // Discovery returns structural metadata,
            // never generated source file contents.

            Assert.False(
                node.TryGetProperty(
                    "content",
                    out _));

            Assert.False(
                node.TryGetProperty(
                    "source",
                    out _));

            Assert.False(
                node.TryGetProperty(
                    "id",
                    out _));
        }

        if (expectedEntryPoint is not null)
        {
            var entry = Assert.Single(
                nodes,
                node =>
                    node.GetProperty("path")
                        .GetString() == expectedEntryPoint);

            Assert.Equal(
                "file",
                entry.GetProperty("kind")
                    .GetString());
        }

        using var activeResponse =
            await client.GetAsync(path);

        using var activeDocument =
            await ReadResponseAsync(
                activeResponse,
                HttpStatusCode.OK);

        Assert.Equal(
            root.GetRawText(),
            activeDocument.RootElement.GetRawText());

        // Catalog listing and individual discovery
        // must return the same blueprint definition.

        using var listResponse =
            await client.GetAsync(BlueprintsPath);

        using var listDocument =
            await ReadResponseAsync(
                listResponse,
                HttpStatusCode.OK);

        var listItem = Assert.Single(
            listDocument.RootElement
                .GetProperty("items")
                .EnumerateArray()
                .ToArray(),
            item =>
                item.GetProperty("identifier")
                    .GetString() == identifier);

        Assert.Equal(
            root.GetRawText(),
            listItem.GetRawText());
    }

    [Theory]
    [InlineData("momentum")]
    [InlineData("options")]
    [InlineData("unknown")]
    [InlineData("MODULAR")]
    [InlineData("blank?version=2.0")]
    [InlineData("modular?version=1")]
    [InlineData("modular?version=1.00")]
    public async Task UnsupportedBlueprintsAndVersionsReturnNotFound(
        string suffix)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        using var response =
            await client.GetAsync(
                $"{BlueprintsPath}/{suffix}");

        using var document =
            await ReadResponseAsync(
                response,
                HttpStatusCode.NotFound);

        Assert.Equal(
            "BLUEPRINT_NOT_FOUND",
            document.RootElement
                .GetProperty("code")
                .GetString());

        Assert.False(
            string.IsNullOrWhiteSpace(
                document.RootElement
                    .GetProperty("error")
                    .GetString()));
    }

    [Theory]
    [InlineData("?version=")]
    [InlineData("?version=%20")]
    [InlineData("?version=1.0&version=1.0")]
    public async Task InvalidVersionQueriesAreRejected(
        string query)
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var client =
            fixture.CreateOwnerClient();

        using var response =
            await client.GetAsync(
                $"{BlueprintsPath}/modular{query}");

        using var document =
            await ReadResponseAsync(
                response,
                HttpStatusCode.BadRequest);

        Assert.Equal(
            "INVALID_BLUEPRINT_VERSION",
            document.RootElement
                .GetProperty("code")
                .GetString());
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
    public async Task DiscoveryEnforcesPlayerAuthorization(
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
            fixture.CreateClient(
                role,
                claim);

        var paths = new[]
        {
            BlueprintsPath,

            $"{BlueprintsPath}/modular",

            $"{BlueprintsPath}/modular?version=1.0"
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
