using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Infrastructure.Adapters;

public sealed class SparceroTradeProvider(HttpClient http, MarketDataSettings settings, TimeProvider clock) : ITradeDayProvider
{
    public string Name => "sparcero";
    public bool Supports(TradeDay day, DateTimeOffset now) => !string.IsNullOrWhiteSpace(settings.SparceroApiKey) &&
        day.Date >= (day.Venue == "XETR" ? new DateOnly(2025, 9, 10) : new DateOnly(2026, 11, 9));
    public async Task<ProviderDay> FetchAsync(TradeDay day, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://mifid.sparcero.com/api/1.0/cgi/transactions/?isin={day.Isin}&operatingVenue={day.Venue}&date={day.Date:yyyy-MM-dd}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.SparceroApiKey);
            using var res = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            ProviderWire.Check(res);
            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            var bytes = await ProviderWire.ReadBoundedAsync(stream, settings.MaxResponseBytes, ct);
            var observed = clock.GetUtcNow();
            var incomplete = res.Headers.TryGetValues("X-Incomplete", out var v) && v.Any(s => s.Equals("true", StringComparison.OrdinalIgnoreCase));
            var result = Parse(bytes, day, observed, settings.MaxTrades);
            return new(Name, day, incomplete ? DayCoverage.Partial : observed < new DateTimeOffset(day.Date.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddMinutes(15) ? DayCoverage.InProgress : DayCoverage.Snapshot,
                observed, result, "Market data by Sparcero");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ProviderFailure("TIMEOUT", true); }
        catch (HttpRequestException) { throw new ProviderFailure("TRANSPORT", true); }
        catch (IOException) { throw new ProviderFailure("TRANSPORT", true); }
        catch (JsonException) { throw new ProviderFailure("SCHEMA"); }
        catch (DecoderFallbackException) { throw new ProviderFailure("SCHEMA_ENCODING"); }
        catch (ArgumentOutOfRangeException) { throw new ProviderFailure("SCHEMA_TIMESTAMP"); }
        catch (OverflowException) { throw new ProviderFailure("SCHEMA_TIMESTAMP"); }
    }
    public static IReadOnlyList<MarketTrade> Parse(byte[] bytes, TradeDay day, DateTimeOffset observed, int maxTrades)
    {
        var rows = new List<MarketTrade>();
        using var reader = new StringReader(new UTF8Encoding(false, true).GetString(bytes));
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var j = doc.RootElement;
            if (j.ValueKind != JsonValueKind.Object) throw new ProviderFailure("SCHEMA");
            var unix = ProviderWire.Number(j, "tradingDateTime");
            // Preserve fractional seconds at .NET's 100ns resolution.
            var timestamp = DateTimeOffset.UnixEpoch.AddTicks(checked((long)(unix * TimeSpan.TicksPerSecond)));
            bool? offBook = j.TryGetProperty("offBook", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False ? flag.GetBoolean() : null;
            rows.Add(ProviderWire.Validate(new("sparcero", ProviderWire.Field(j, "tradeId"), ProviderWire.Field(j, "operatingVenue"),
                ProviderWire.Field(j, "venue"), ProviderWire.Field(j, "isin"), ProviderWire.Field(j, "currency"),
                ProviderWire.Number(j, "price"), ProviderWire.Number(j, "volume"), timestamp, observed, ProviderWire.Optional(j, "flags"), offBook), day));
            if (rows.Count > maxTrades) throw new ProviderFailure("TRADE_LIMIT");
        }
        // A blank successful response cannot prove absence of trades (holiday vs incomplete source).
        if (rows.Count == 0) throw new ProviderFailure("NO_DATA");
        return ProviderWire.SortDistinct(rows, maxTrades);
    }
}
