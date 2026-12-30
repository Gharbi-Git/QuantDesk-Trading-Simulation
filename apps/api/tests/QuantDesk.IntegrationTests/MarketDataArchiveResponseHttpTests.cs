using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using QuantDesk.Api.MarketData;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.IntegrationTests;

// Exercise real Kestrel header validation without starting QuantDesk's
// normal Program, connecting to PostgreSQL, or contacting any provider.
public sealed class MarketDataArchiveResponseHttpTests
{
    [Theory]
    [InlineData("sparcero", "Market data by Sparcero", "Market data by Sparcero")]
    [InlineData("deutsche-boerse", "Deutsche Börse delayed market data", "Deutsche Boerse delayed market data")]
    public async Task ArchiveUsesAsciiHeaderAndPreservesExactManifest(string provider, string attribution, string header)
    {
        var day = TradeDay.Create("XETR", "DE0007164600", new DateOnly(2026, 12, 28));
        var manifest = new TradeArchiveManifest(1, day, provider, DayCoverage.Partial,
            new DateTimeOffset(2026, 12, 29, 1, 0, 0, TimeSpan.Zero), 1, "fixture-trades-sha256", attribution);
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("manifest.json").Open())
            JsonSerializer.Serialize(entry, manifest);
        var bytes = output.ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var archive = new TradeArchive(new ArchiveIndex("fixture.zip", digest, manifest), bytes);

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        app.MapGet("/archive", (HttpContext http) => MarketDataArchiveResponse.Create(http, archive, "partial"));
        await app.StartAsync();

        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            using var response = await client.GetAsync("/archive");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(header, Assert.Single(response.Headers.GetValues("X-QD-Market-Attribution")));
            Assert.Equal(provider, Assert.Single(response.Headers.GetValues("X-QD-Market-Provider")));
            Assert.Equal("partial", Assert.Single(response.Headers.GetValues("X-QD-Market-Status")));
            Assert.Equal("Partial", Assert.Single(response.Headers.GetValues("X-QD-Market-Coverage")));
            Assert.Equal(digest, Assert.Single(response.Headers.GetValues("X-QD-Market-Sha256")));
            var downloaded = await response.Content.ReadAsByteArrayAsync();
            Assert.Equal(bytes, downloaded);
            using var downloadedZip = new ZipArchive(new MemoryStream(downloaded), ZipArchiveMode.Read);
            using var manifestStream = downloadedZip.GetEntry("manifest.json")!.Open();
            var downloadedManifest = await JsonSerializer.DeserializeAsync<TradeArchiveManifest>(manifestStream);
            Assert.NotNull(downloadedManifest);
            Assert.Equal(attribution, downloadedManifest.Attribution);
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
