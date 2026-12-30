using System.Net;
using System.Text.Json;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class ResearchExecutionAdmissionHttpTests
{
    [Fact]
    public async Task AdmissionIsDisabledByDefaultAndWorkerGateDoesNotUsePlayerCredentials()
    {
        await using var fixture = await M03ResearchHttpFixture.CreateAsync();
        using var client = fixture.CreateOwnerClient();
        var path = $"/api/research/projects/{Guid.NewGuid():D}/executions";
        using (var response = await M03ResearchHttpFixture.SendAsync(client, HttpMethod.Post, path, "{}"))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var csrf = await M03ResearchHttpFixture.GetCsrfTokenAsync(client);
        using (var response = await M03ResearchHttpFixture.SendAsync(client, HttpMethod.Post, path, "{}", csrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("CAPACITY_UNAVAILABLE", body.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        using (var response = await M03ResearchHttpFixture.SendAsync(client, HttpMethod.Post, "/internal/worker-adapter", "{}", csrf))
            Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
    }
}
