using System.Net;
using Xunit;
using QuantDesk.Api.ExchangeIntegration;

namespace QuantDesk.IntegrationTests;

public sealed class OperationalApiDisabledTests
{
    [Fact]
    public async Task DisabledRecoveryDoesNotExposeAnEndpoint()
    {
        using var factory = new AuthorizationTestFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "ADMIN");
        using var existing = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, existing.StatusCode);
        using var recovery = await client.GetAsync(OperationalExchangeApi.HealthPath);
        Assert.Equal(HttpStatusCode.NotFound, recovery.StatusCode);
    }
}
