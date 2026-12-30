using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Infrastructure.Adapters;

// Public MiFID file service. The actual listing is authoritative about availability.
// Direct fallback never claims a full day when only minute files are available.
public sealed class DeutscheBoerseTradeProvider(HttpClient http, MarketDataSettings settings, TimeProvider clock,
    ILogger<DeutscheBoerseTradeProvider>? logger = null) : ITradeDayProvider
{
    private const int MaxLineBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    public string Name => "deutsche-boerse";
    public bool Supports(TradeDay day, DateTimeOffset now) => settings.DeutscheBoerseTermsAccepted &&
        day.Date >= DateOnly.FromDateTime(now.UtcDateTime).AddDays(-7) && day.Date <= DateOnly.FromDateTime(now.UtcDateTime);
    public async Task<ProviderDay> FetchAsync(TradeDay day, CancellationToken ct)
    {
        var prefix = day.Venue == "XETR" ? "DETR-posttrade" : "DEUR-posttrade";
        try
        {
            var listing = await LoadAsync(new Uri("https://mfs.deutsche-boerse.com/api/" + prefix), Math.Min(settings.MaxResponseBytes, 2 * 1024 * 1024), ct);
            var selected = SelectFiles(listing, prefix, day.Date, settings.DirectMaxMinuteFiles);
            if (selected.Files.Count == 0) throw new ProviderFailure("NO_FILE");
            var acquired = clock.GetUtcNow();

            if (selected.Daily)
            {
                try
                {
                    // The daily blob covers the whole venue. Bound compressed
                    // bytes and stream expanded JSONL, retaining only the
                    // requested instrument rather than the whole venue tape.
                    var daily = await ReadFileAsync(selected.Files[0], day, acquired,
                        settings.MaxResponseBytes, settings.DirectMaxDailyDecompressedBytes, settings.MaxTrades, ct);
                    if (daily.Rows.Count == 0) throw new ProviderFailure("NO_DATA");
                    var coverage = day.Date < DateOnly.FromDateTime(acquired.UtcDateTime)
                        ? DayCoverage.Snapshot : DayCoverage.Partial;
                    return Result(day, acquired, coverage, daily.Rows, daily.ExcludedSourcePretradeRecordCount);
                }
                catch (ProviderFailure ex) when (ex.Code is "RESPONSE_LIMIT" or "DECOMPRESSED_LIMIT" or
                    "LINE_LIMIT" or "TRADE_LIMIT" or "NO_DATA" or "CONFLICTING_TRADE_ID" or
                    "SCHEMA" or "SCHEMA_TIMESTAMP" or "SCHEMA_NUMBER" or "SCHEMA_ENCODING" or
                    "INVALID_GZIP" or "INVALID_TRADE" or "SOURCE_TRADE_ID_MISSING" or "VENUE_MISMATCH")
                {
                    // Discard every row from the incomplete daily attempt.
                    // Minute samples have their own independent byte budget
                    // and can only be published as Partial.
                    selected = SelectFiles(listing, prefix, day.Date, settings.DirectMaxMinuteFiles, preferDaily: false);
                    if (selected.Files.Count == 0) throw;
                    logger?.LogWarning("Direct daily file rejected ({Code}) for {Venue} {Isin} {Date}; trying bounded minute samples.",
                        ex.Code, day.Venue, day.Isin, day.Date);
                }
            }

            var rows = new List<MarketTrade>();
            var remaining = settings.MaxResponseBytes;
            var excludedSourcePretrade = 0;
            foreach (var name in selected.Files)
            {
                var minute = await ReadFileAsync(name, day, acquired, remaining, remaining, settings.MaxTrades - rows.Count, ct);
                remaining -= minute.Cost;
                rows.AddRange(minute.Rows);
                excludedSourcePretrade += minute.ExcludedSourcePretradeRecordCount;
            }
            if (rows.Count == 0) throw new ProviderFailure("NO_DATA");
            return Result(day, acquired, DayCoverage.Partial, rows, excludedSourcePretrade);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ProviderFailure("TIMEOUT", true); }
        catch (HttpRequestException) { throw new ProviderFailure("TRANSPORT", true); }
        catch (InvalidDataException) { throw new ProviderFailure("INVALID_GZIP"); }
        catch (IOException) { throw new ProviderFailure("TRANSPORT", true); }
        catch (JsonException) { throw new ProviderFailure("SCHEMA"); }
        catch (DecoderFallbackException) { throw new ProviderFailure("SCHEMA_ENCODING"); }
    }
    private ProviderDay Result(TradeDay day, DateTimeOffset acquired, DayCoverage coverage, IReadOnlyList<MarketTrade> rows,
        int excludedSourcePretrade)
    {
        // Direct post-trade publication can include zero-quantity records.
        // Our executable trade dataset requires strictly positive quantity.
        // Check IDs across ALL matching records first: a zero/positive ID
        // conflict cannot safely be interpreted as independent trades.
        var trades = ExecutableTrades(rows, settings.MaxTrades);
        if (trades.Length == 0) throw new ProviderFailure("NO_DATA");
        return new(Name, day, coverage, acquired, trades, "Deutsche Börse delayed market data",
            rows.Count(t => t.Quantity == 0), excludedSourcePretrade);
    }

    private static MarketTrade[] ExecutableTrades(IEnumerable<MarketTrade> rows, int maxTrades)
        => ProviderWire.SortDistinct(rows, maxTrades).Where(t => t.Quantity > 0).ToArray();

    private async Task<(IReadOnlyList<MarketTrade> Rows, int Cost, int ExcludedSourcePretradeRecordCount)> ReadFileAsync(string name, TradeDay day,
        DateTimeOffset acquired, int compressedLimit, int expandedLimit, int maxTrades, CancellationToken ct)
    {
        var compressed = await LoadAsync(new Uri("https://mfs.deutsche-boerse.com/api/download/" + Uri.EscapeDataString(name)),
            compressedLimit, ct);
        using var input = new MemoryStream(compressed, writable: false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        try
        {
            var parsed = await ParseStreamAsync(gzip, day, acquired, maxTrades, expandedLimit, ct);
            return (parsed.Rows, Math.Max(compressed.Length, parsed.ExpandedBytes), parsed.ExcludedSourcePretradeRecordCount);
        }
        catch (InvalidDataException) { throw new ProviderFailure("INVALID_GZIP"); }
        catch (JsonException) { throw new ProviderFailure("SCHEMA"); }
        catch (DecoderFallbackException) { throw new ProviderFailure("SCHEMA_ENCODING"); }
    }

    private static async Task<(IReadOnlyList<MarketTrade> Rows, int ExpandedBytes, int ExcludedSourcePretradeRecordCount)> ParseStreamAsync(
        Stream stream, TradeDay day, DateTimeOffset observed, int maxTrades, int expandedLimit, CancellationToken ct)
    {
        var rows = new List<MarketTrade>();
        var buffer = new byte[64 * 1024];
        using var line = new MemoryStream();
        var expanded = 0;
        var excludedSourcePretrade = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), ct);
            if (read == 0) break;
            if (read > expandedLimit - expanded) throw new ProviderFailure("DECOMPRESSED_LIMIT");
            expanded += read;
            var offset = 0;
            while (offset < read)
            {
                ct.ThrowIfCancellationRequested();
                var newline = Array.IndexOf(buffer, (byte)'\n', offset, read - offset);
                var end = newline < 0 ? read : newline;
                var length = end - offset;
                if (line.Length + length > MaxLineBytes) throw new ProviderFailure("LINE_LIMIT");
                line.Write(buffer, offset, length);
                if (newline >= 0)
                {
                    if (ParseLine(line.GetBuffer().AsMemory(0, (int)line.Length), day, observed, maxTrades, rows))
                        excludedSourcePretrade++;
                    line.SetLength(0);
                    line.Position = 0;
                }
                offset = newline < 0 ? read : newline + 1;
            }
        }
        if (line.Length > 0 && ParseLine(line.GetBuffer().AsMemory(0, (int)line.Length), day, observed, maxTrades, rows))
            excludedSourcePretrade++;
        return (rows, expanded, excludedSourcePretrade);
    }

    private async Task<byte[]> LoadAsync(Uri uri, int max, CancellationToken ct)
    {
        if (max <= 0) throw new ProviderFailure("RESPONSE_LIMIT");
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        ProviderWire.Check(response);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await ProviderWire.ReadBoundedAsync(stream, max, ct);
    }
    public static (IReadOnlyList<string> Files, bool Daily) SelectFiles(byte[] listing, string prefix, DateOnly date, int maxMinutes, bool preferDaily = true)
    {
        using var doc = JsonDocument.Parse(listing);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new ProviderFailure("SCHEMA");
        var names = new List<(string Name, bool ExplicitDaily)>();
        foreach (var key in new[] { "CurrentFiles", "DailyFiles" })
        {
            if (!root.TryGetProperty(key, out var files) || files.ValueKind != JsonValueKind.Array) continue;
            foreach (var f in files.EnumerateArray())
                if (f.ValueKind == JsonValueKind.String && f.GetString() is { } name &&
                    name.StartsWith(prefix + "-", StringComparison.Ordinal) &&
                    name.EndsWith(".json.gz", StringComparison.Ordinal) &&
                    name.Contains(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
                    name.Length < 180 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                    names.Add((name, key == "DailyFiles"));
        }
        var daily = names.Where(x => x.ExplicitDaily || x.Name.Contains("daily", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Name, StringComparer.Ordinal).LastOrDefault();
        if (preferDaily && daily.Name is not null) return (new[] { daily.Name }, true);
        if (maxMinutes < 1) throw new ArgumentOutOfRangeException(nameof(maxMinutes));
        var minutes = names.Where(x => !x.ExplicitDaily && !x.Name.Contains("daily", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Name).Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (minutes.Length <= maxMinutes) return (minutes, false);

        // Minute files can be empty outside trading hours, even when the
        // listing extends to the end of the day. Retain the newest file for
        // freshness, and choose bounded samples across the rest of the
        // available interval instead of taking only adjacent late files.
        // Minute sampling remains Partial; it is not a session replay.
        var selected = new string[maxMinutes];
        for (var i = 1; i <= maxMinutes; i++)
            selected[i - 1] = minutes[(int)(((long)i * minutes.Length - 1) / maxMinutes)];
        return (selected, false);
    }
    private static bool TryParseTradeTimestamp(string value, out DateTimeOffset timestamp)
    {
        // The live wire format can contain nine fractional-second digits.
        // Canonical DateTimeOffset has seven (100 ns); truncate explicitly
        // rather than relying on parsing/rounding behavior across runtimes.
        var dot = value.IndexOf('.');
        if (dot >= 0)
        {
            var end = dot + 1;
            while (end < value.Length && char.IsAsciiDigit(value[end])) end++;
            var keepEnd = dot + 8;
            if (end > keepEnd) value = value.Remove(keepEnd, end - keepEnd);
        }
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp);
    }

    public static IReadOnlyList<MarketTrade> Parse(byte[] raw, TradeDay day, DateTimeOffset observed, int maxTrades)
    {
        var rows = new List<MarketTrade>();
        for (var start = 0; start < raw.Length;)
        {
            var newline = Array.IndexOf(raw, (byte)'\n', start);
            var end = newline < 0 ? raw.Length : newline;
            ParseLine(raw.AsMemory(start, end - start), day, observed, maxTrades, rows);
            start = newline < 0 ? raw.Length : newline + 1;
        }
        return ExecutableTrades(rows, maxTrades);
    }

    // Returns true only for an explicitly labelled non-posttrade source record.
    private static bool ParseLine(ReadOnlyMemory<byte> line, TradeDay day, DateTimeOffset observed,
        int maxTrades, List<MarketTrade> rows)
    {
        if (line.Length > MaxLineBytes) throw new ProviderFailure("LINE_LIMIT");
        var whitespace = true;
        foreach (var b in line.Span)
        {
            if (b != (byte)' ' && b != (byte)'\t' && b != (byte)'\r') { whitespace = false; break; }
        }
        if (whitespace) return false;
        // Reject invalid UTF-8 even in records outside the requested instrument.
        StrictUtf8.GetCharCount(line.Span);
        using var doc = JsonDocument.Parse(line);
        var j = doc.RootElement;
        if (j.ValueKind != JsonValueKind.Object) throw new ProviderFailure("SCHEMA");
        // A posttrade source file may include explicitly typed pretrade messages.
        // They are outside this trade dataset, even when they have an ISIN.
        // Do not silently ignore unidentified or malformed posttrade messages.
        if (j.TryGetProperty("messageId", out var message) && message.ValueKind == JsonValueKind.String &&
            message.ValueEquals("pretrade")) return true;
        if (ProviderWire.Field(j, "instrumentIdentificationCode") != day.Isin) return false;
        if (!TryParseTradeTimestamp(ProviderWire.Field(j, "tradingDateAndTime"), out var timestamp))
            throw new ProviderFailure("SCHEMA_TIMESTAMP");
        if (DateOnly.FromDateTime(timestamp.UtcDateTime) != day.Date) return false;
        var id = ProviderWire.Optional(j, "transactionIdentificationCode") ?? ProviderWire.Optional(j, "tradeId")
            ?? throw new ProviderFailure("SOURCE_TRADE_ID_MISSING");
        var venue = ProviderWire.Field(j, "venueOfExecution");
        if (day.Venue == "XETR" ? venue is not ("XETR" or "XETA" or "XETB") : venue != "XEUR")
            throw new ProviderFailure("VENUE_MISMATCH");
        if (rows.Count >= maxTrades) throw new ProviderFailure("TRADE_LIMIT");
        rows.Add(ProviderWire.Validate(new("deutsche-boerse", id, day.Venue, venue, day.Isin, ProviderWire.Field(j, "priceCurrency"),
            ProviderWire.Number(j, "price"), ProviderWire.Number(j, "quantity"), timestamp, observed,
            ProviderWire.Optional(j, "flags") ?? ProviderWire.Optional(j, "mmtFlags"), null), day,
            allowZeroQuantity: true));
        return false;
    }
}
