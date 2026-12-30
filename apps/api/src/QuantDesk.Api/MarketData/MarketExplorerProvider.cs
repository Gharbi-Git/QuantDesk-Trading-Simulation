using System.Net.Http.Json;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Explorer;
using QuantDesk.Modules.MarketData.Application.UseCases;

namespace QuantDesk.Api.MarketData;

internal sealed class ExplorerProviderFailure(string code, int status = 503) : Exception(code)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

// Dedicated transport: never log keyed URLs, upstream bodies, or provider credentials.
internal sealed class MarketExplorerProvider(MarketExplorerSettings settings, MarketDataSettings market,
    TimeProvider clock) : IDisposable
{
    private readonly HttpClient client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        ConnectTimeout = TimeSpan.FromSeconds(8), MaxConnectionsPerServer = 4
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SemaphoreSlim slots = new(4, 4);
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });
    private readonly object quotaLock = new();
    private readonly Queue<DateTimeOffset> requests = new();
    private readonly Dictionary<string, DateTimeOffset> cooldowns = new(StringComparer.Ordinal);
    private const string Mapper = "https://mapper.sparcero.com/api/1.0";
    private const string Logo = "https://logos.sparcero.com/api/1.0";
    private const string Eurex = "https://api.developer.deutsche-boerse.com/eurex-prod-graphql/";

    private void Charge(string host)
    {
        lock (quotaLock)
        {
            var now = clock.GetUtcNow();
            if (cooldowns.TryGetValue(host, out var until) && now < until)
                throw new ExplorerProviderFailure("EXPLORER_PROVIDER_COOLDOWN", 429);
            while (requests.TryPeek(out var old) && now - old >= TimeSpan.FromMinutes(1)) requests.Dequeue();
            if (requests.Count >= settings.MaxProviderRequestsPerMinute)
                throw new ExplorerProviderFailure("EXPLORER_RATE_LIMIT", 429);
            requests.Enqueue(now);
        }
    }
    private async Task<byte[]?> ReadAsync(HttpRequestMessage request, int max, CancellationToken ct)
    {
        if (!await slots.WaitAsync(0, ct)) throw new ExplorerProviderFailure("EXPLORER_BUSY", 429);
        try
        {
            Charge(request.RequestUri!.Host);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(35));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if ((int)response.StatusCode == 429)
            {
                var delay = response.Headers.RetryAfter?.Delta ??
                    (response.Headers.RetryAfter?.Date is { } date ? date - clock.GetUtcNow() : TimeSpan.FromMinutes(1));
                lock (quotaLock) cooldowns[request.RequestUri.Host] = clock.GetUtcNow() +
                    TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 60, 86400));
                throw new ExplorerProviderFailure("EXPLORER_PROVIDER_COOLDOWN", 429);
            }
            if (!response.IsSuccessStatusCode) throw new ExplorerProviderFailure("EXPLORER_UPSTREAM_UNAVAILABLE");
            if (response.Content.Headers.ContentLength > max) throw new ExplorerProviderFailure("EXPLORER_RESPONSE_LIMIT");
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var output = new MemoryStream();
            var buffer = new byte[32 * 1024];
            while (true)
            {
                var count = await stream.ReadAsync(buffer.AsMemory(), deadline.Token);
                if (count == 0) break;
                if (output.Length + count > max) throw new ExplorerProviderFailure("EXPLORER_RESPONSE_LIMIT");
                output.Write(buffer, 0, count);
            }
            return output.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new ExplorerProviderFailure("EXPLORER_UPSTREAM_TIMEOUT"); }
        catch (HttpRequestException) { throw new ExplorerProviderFailure("EXPLORER_UPSTREAM_UNAVAILABLE"); }
        catch (IOException) { throw new ExplorerProviderFailure("EXPLORER_UPSTREAM_UNAVAILABLE"); }
        finally { slots.Release(); }
    }

    private static JsonDocument Document(byte[] bytes)
    {
        try { return JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 }); }
        catch (JsonException) { throw new ExplorerProviderFailure("EXPLORER_UPSTREAM_SCHEMA"); }
    }

    public async Task<JsonDocument?> MapperAsync(string path, CancellationToken ct)
    {
        if (!settings.ResolverEnabled) throw new ExplorerProviderFailure("EXPLORER_RESOLVER_DISABLED", 404);
        var key = "mapper:" + path;
        if (cache.TryGetValue(key, out byte[]? cached) && cached is not null)
            return cached.Length == 0 ? null : Document(cached);
        using var request = new HttpRequestMessage(HttpMethod.Get, Mapper + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", market.SparceroApiKey);
        var bytes = await ReadAsync(request, settings.MaxLookupBytes, ct);
        if (bytes is null) { cache.Set(key, Array.Empty<byte>(), new MemoryCacheEntryOptions().SetSize(128).SetAbsoluteExpiration(TimeSpan.FromMinutes(5))); return null; }
        var doc = Document(bytes);
        cache.Set(key, bytes, new MemoryCacheEntryOptions().SetSize(bytes.Length + 256)
            .SetAbsoluteExpiration(TimeSpan.FromMinutes(path.StartsWith("/search", StringComparison.Ordinal) ? 5 : 60)));
        return doc;
    }

    public async Task<byte[]?> LogoAsync(string isin, CancellationToken ct)
    {
        if (!settings.LogosEnabled) return null;
        isin = CatalogRules.Isin(isin);
        var key = "logo:" + isin;
        if (cache.TryGetValue(key, out byte[]? cached) && cached is not null)
            return cached.Length == 0 ? null : cached;
        // ISIN by default; only explicitly approved issuer ticker overrides.
        var identifier = settings.LogoTickerOverrides.TryGetValue(isin, out var verifiedTicker)
            ? "ticker/" + Uri.EscapeDataString(verifiedTicker) : "isin/" + isin;
        using var request = new HttpRequestMessage(HttpMethod.Get,
            Logo + "/img/" + identifier + ".png?size=64&api_key=" + Uri.EscapeDataString(settings.LogoApiKey));
        var bytes = await ReadAsync(request, 131072, ct);
        if (bytes is not null && !ExplorerRules.IsPng(bytes)) throw new ExplorerProviderFailure("EXPLORER_LOGO_SCHEMA");
        cache.Set(key, bytes ?? Array.Empty<byte>(), new MemoryCacheEntryOptions()
            .SetSize((bytes?.Length ?? 0) + 128).SetAbsoluteExpiration(bytes is null ? TimeSpan.FromMinutes(10) : TimeSpan.FromHours(24)));
        return bytes;
    }
    public async Task<byte[]> XetraAsync(int max, CancellationToken ct)
    {
        var uri = settings.XetraAutoDiscover
            ? await DiscoverXetraAsync(ct)
            : ExplorerRules.XetraUri(settings.XetraCsvUrl);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        return await ReadAsync(request, max, ct) ?? throw new ExplorerProviderFailure("EXPLORER_XETRA_UNAVAILABLE");
    }
    private async Task<Uri> DiscoverXetraAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, XetraReferenceDiscovery.LandingPage);
        var bytes = await ReadAsync(request, 4 * 1024 * 1024, ct) ??
            throw new ExplorerProviderFailure("EXPLORER_XETRA_LINK_UNAVAILABLE");
        try { return XetraReferenceDiscovery.Find(Encoding.UTF8.GetString(bytes)); }
        catch (ArgumentException) { throw new ExplorerProviderFailure("EXPLORER_XETRA_LINK_UNAVAILABLE"); }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        { throw new ExplorerProviderFailure("EXPLORER_XETRA_LINK_UNAVAILABLE"); }
    }

    public async Task<JsonDocument> EurexAsync(string query, object variables, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Eurex)
        {
            Content = JsonContent.Create(new { query, variables })
        };
        request.Headers.Add("X-DBP-APIKEY", settings.EurexApiKey);
        var bytes = await ReadAsync(request, settings.MaxLookupBytes, ct) ??
            throw new ExplorerProviderFailure("EXPLORER_EUREX_UNAVAILABLE");
        return Document(bytes);
    }
    public void Dispose() { client.Dispose(); slots.Dispose(); cache.Dispose(); }
}
