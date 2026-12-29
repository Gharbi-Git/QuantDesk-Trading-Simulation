using System.Globalization;
using System.Net;
using System.Text.Json;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Infrastructure.Adapters;

internal static class ProviderWire
{
    public static void Check(HttpResponseMessage r)
    {
        if (r.IsSuccessStatusCode) return;
        var s = (int)r.StatusCode;
        throw new ProviderFailure(s switch { 401 or 403 => "AUTH", 404 => "NO_DATA", 429 => "RATE_LIMIT", _ => "HTTP_" + s },
            s == 429 || s >= 500, r.Headers.RetryAfter?.Delta ??
                (r.Headers.RetryAfter?.Date is DateTimeOffset d ? TimeSpan.FromSeconds(Math.Max(0, (d - DateTimeOffset.UtcNow).TotalSeconds)) : null));
    }
    public static async Task<byte[]> ReadBoundedAsync(Stream stream, int max, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(), ct);
            if (n == 0) return ms.ToArray();
            if (ms.Length + n > max) throw new ProviderFailure("RESPONSE_LIMIT");
            ms.Write(buffer, 0, n);
        }
    }
    public static string Field(JsonElement j, string name)
    {
        if (!j.TryGetProperty(name, out var x) || x.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            throw new ProviderFailure("SCHEMA");
        return x.ValueKind == JsonValueKind.String ? x.GetString()! : x.GetRawText();
    }
    public static string? Optional(JsonElement j, string name)
        => j.TryGetProperty(name, out var x) && x.ValueKind != JsonValueKind.Null ? (x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText()) : null;
    public static decimal Number(JsonElement j, string name)
        => decimal.TryParse(Field(j, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : throw new ProviderFailure("SCHEMA_NUMBER");
    public static MarketTrade Validate(MarketTrade t, TradeDay d, bool allowZeroQuantity = false)
    {
        if (t.Isin != d.Isin || t.OperatingVenue != d.Venue ||
            DateOnly.FromDateTime(t.EventTimeUtc.UtcDateTime) != d.Date ||
            t.EventTimeUtc > t.ObservedAtUtc ||
            t.Price < 0 || t.Quantity < 0 || (!allowZeroQuantity && t.Quantity == 0) || t.TradeId.Length is < 1 or > 256 ||
            t.ExecutionVenue.Length != 4 || !t.ExecutionVenue.All(char.IsAsciiLetterOrDigit) ||
            t.Currency.Length != 3 || !t.Currency.All(c => c is >= 'A' and <= 'Z'))
            throw new ProviderFailure("INVALID_TRADE");
        return t;
    }
    public static IReadOnlyList<MarketTrade> SortDistinct(IEnumerable<MarketTrade> rows, int max)
    {
        var map = new Dictionary<(string, string), MarketTrade>();
        foreach (var t in rows)
        {
            var key = (t.ExecutionVenue, t.TradeId);
            if (map.TryGetValue(key, out var existing) && existing != t)
                throw new ProviderFailure("CONFLICTING_TRADE_ID");
            map[key] = t;
            if (map.Count > max) throw new ProviderFailure("TRADE_LIMIT");
        }
        return map.Values.OrderBy(t => t.EventTimeUtc).ThenBy(t => t.ExecutionVenue, StringComparer.Ordinal)
            .ThenBy(t => t.TradeId, StringComparer.Ordinal).ToArray();
    }
}
