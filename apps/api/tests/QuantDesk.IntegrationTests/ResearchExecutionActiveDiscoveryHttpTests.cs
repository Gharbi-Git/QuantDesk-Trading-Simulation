using System.Net;
using System.Text.Json;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class ResearchExecutionActiveDiscoveryHttpTests
{
    [Fact]
    public async Task ActiveDiscoveryIsReadOnlyAndOwnerScoped()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var owner =
            fixture.CreateOwnerClient();

        using var otherOwner =
            fixture.CreateOtherOwnerClient();

        var csrf =
            await M03ResearchHttpFixture.GetCsrfTokenAsync(owner);

        var body = JsonSerializer.Serialize(new
        {
            name = "M05 Active Execution Discovery",
            template = "blank",
            blueprintVersion = "1.0"
        });

        using var created =
            await M03ResearchHttpFixture.SendAsync(
                owner,
                HttpMethod.Post,
                M03ResearchHttpFixture.ProjectsPath,
                body,
                csrf);

        Assert.Equal(
            HttpStatusCode.Created,
            created.StatusCode);

        using var project = JsonDocument.Parse(
            await created.Content.ReadAsStringAsync());

        var projectId = project.RootElement
            .GetProperty("id")
            .GetGuid();

        var path =
            $"/api/research/projects/{projectId:D}/executions/active";

        // Read-only discovery does not need a CSRF token.

        using var response =
            await owner.GetAsync(path);

        Assert.Equal(
            HttpStatusCode.OK,
            response.StatusCode);

        Assert.True(
            response.Headers.CacheControl?.NoStore == true);

        using var active = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        Assert.Equal(
            JsonValueKind.Array,
            active.RootElement.ValueKind);

        Assert.Empty(
            active.RootElement.EnumerateArray());

        using var forbidden =
            await otherOwner.GetAsync(path);

        Assert.Equal(
            HttpStatusCode.NotFound,
            forbidden.StatusCode);

        Assert.True(
            forbidden.Headers.CacheControl?.NoStore == true);

        using var missing =
            await owner.GetAsync(
                $"/api/research/projects/{Guid.NewGuid():D}/executions/active");

        Assert.Equal(
            HttpStatusCode.NotFound,
            missing.StatusCode);
    }

    [Fact]
    public async Task ActiveDiscoveryRequiresAuthentication()
    {
        await using var fixture =
            await M03ResearchHttpFixture.CreateAsync();

        using var anonymous =
            fixture.CreateClient(null, null);

        using var response = await anonymous.GetAsync(
            $"/api/research/projects/{Guid.NewGuid():D}/executions/active");

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            response.StatusCode);
    }
}