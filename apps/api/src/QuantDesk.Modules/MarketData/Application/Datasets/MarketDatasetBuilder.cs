using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Datasets;

public sealed class MarketDatasetBuilder(IMarketTradeReader reader, IMarketCatalogStore catalog,
    MarketDataSettings market, MarketDatasetSettings settings, TimeProvider clock)
{
    public const string CsvHeader = "event_time_utc,observed_at_utc,provider,trade_id,operating_venue,execution_venue,isin,currency,price,quantity";
    // Build entirely from already verified archives. Never call an upstream provider from a dataset request.
    public async Task<DatasetPayload> BuildAsync(DatasetRequest request, CancellationToken ct)
    {
        if (request is null || request.Venue is null || request.Isin is null) throw new ArgumentException("Instrument required.");
        CatalogRules.Range(request.From, request.To);
        if (request.To.DayNumber - request.From.DayNumber >= settings.MaxDays ||
            request.To >= DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            throw new ArgumentException("Use a bounded range of completed UTC days.");
        var key = TradeDay.Create(request.Venue, request.Isin, request.From);
        var evidence = (await catalog.CoverageAsync(key.Venue, key.Isin, request.From, request.To,
            market.DeutscheBoerseTermsAccepted, ct)).ToDictionary(x => x.Date);
        using var csv = new MemoryStream(); using var events = new MemoryStream();
        Append(csv, Encoding.UTF8.GetBytes(CsvHeader + "\n"), settings.MaxBytesPerRepresentation);
        var days = new List<DatasetSourceDay>(); var count = 0; var partial = false; var missing = false;
        for (var n = request.From.DayNumber; n <= request.To.DayNumber; n++)
        {
            ct.ThrowIfCancellationRequested();
            var day = key with { Date = DateOnly.FromDayNumber(n) };
            evidence.TryGetValue(day.Date, out var observed);
            var archive = await reader.ReadAsync(day, ct);
            if (archive is null)
            {
                // A referenced but unreadable archive is corruption, not a calendar gap.
                if (observed?.Archive is not null || observed?.InvalidIndex == true)
                    throw new DatasetFailure("SOURCE_ARCHIVE_UNVERIFIED", 503);
                var closed = observed?.Calendar?.Status == "Closed";
                if (!closed && !request.AllowMissing) throw new DatasetFailure("DATASET_MISSING_DAY");
                missing |= !closed;
                days.Add(new(day.Date, closed ? "CalendarClosedNoArchive" : "Missing", observed?.Calendar,
                    null, null, 0, null, null, null, null, null, null));
                continue;
            }
            var m = archive.Index.Manifest;
            if (m.Day != day || DatasetIdentity.Sha(archive.Bytes) != archive.Index.ZipSha256 ||
                observed?.Archive is { } indexed && indexed.ZipSha256 != archive.Index.ZipSha256)
                throw new DatasetFailure("SOURCE_ARCHIVE_CHANGED");
            if (m.Coverage != DayCoverage.Snapshot)
            {
                if (!request.AllowPartial) throw new DatasetFailure("DATASET_PARTIAL_DAY");
                partial = true;
            }
            if (m.TradeCount > settings.MaxRows - count) throw new DatasetFailure("DATASET_ROW_LIMIT", 413);
            using var zip = new ZipArchive(new MemoryStream(archive.Bytes, false), ZipArchiveMode.Read);
            var entry = zip.GetEntry("trades.jsonl") ?? throw new DatasetFailure("SOURCE_ARCHIVE_UNVERIFIED", 503);
            if (entry.Length > settings.MaxBytesPerRepresentation) throw new DatasetFailure("DATASET_BYTE_LIMIT", 413);
            using var stream = entry.Open(); using var lines = new StreamReader(stream, new UTF8Encoding(false, true));
            var rows = new List<MarketTrade>(); var ids = new HashSet<(string, string)>();
            while (await lines.ReadLineAsync(ct) is { } line)
            {
                if (line.Length > 16_384 || rows.Count >= m.TradeCount)
                    throw new DatasetFailure("SOURCE_ARCHIVE_UNVERIFIED", 503);
                var row = JsonSerializer.Deserialize<MarketTrade>(line, DatasetIdentity.Json);
                if (row is null || row.Provider != m.Provider || row.Isin != day.Isin || row.OperatingVenue != day.Venue ||
                    row.EventTimeUtc.Offset != TimeSpan.Zero || DateOnly.FromDateTime(row.EventTimeUtc.UtcDateTime) != day.Date ||
                    row.ObservedAtUtc != m.AcquiredAtUtc || row.EventTimeUtc > row.ObservedAtUtc ||
                    row.Price < 0 || row.Quantity <= 0 || row.TradeId is not { Length: >= 1 and <= 256 } ||
                    row.ExecutionVenue is not { Length: 4 } ||
!row.ExecutionVenue.All(char.IsAsciiLetterOrDigit) ||
(m.Provider == "deutsche-boerse" &&
    (day.Venue == "XETR"
        ? row.ExecutionVenue is not ("XETR" or "XETA" or "XETB")
        : row.ExecutionVenue != "XEUR")) ||
                    row.Currency is not { Length: 3 } || !row.Currency.All(c=>c is >= 'A' and <= 'Z') ||
                    !ids.Add((row.ExecutionVenue,row.TradeId)))
                    throw new DatasetFailure("SOURCE_ARCHIVE_UNVERIFIED", 503);
                rows.Add(row);
            }
            if (rows.Count != m.TradeCount) throw new DatasetFailure("SOURCE_ARCHIVE_UNVERIFIED", 503);
            foreach (var row in rows.OrderBy(t => t.EventTimeUtc).ThenBy(t => t.ExecutionVenue, StringComparer.Ordinal)
                .ThenBy(t => t.TradeId, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                Append(events, JsonSerializer.SerializeToUtf8Bytes(row, DatasetIdentity.Json), settings.MaxBytesPerRepresentation);
                Append(events, [10], settings.MaxBytesPerRepresentation);
                Append(csv, Encoding.UTF8.GetBytes(CsvLine(row)), settings.MaxBytesPerRepresentation);
            }
            count += rows.Count;
            days.Add(new(day.Date, "Archived", observed?.Calendar, m.Provider, m.Coverage, rows.Count,
                archive.Index.ZipSha256, m.TradesSha256, m.AcquiredAtUtc, m.Attribution,
                m.ExcludedZeroQuantityRecordCount, m.ExcludedSourcePretradeRecordCount));
        }
        if (count == 0) throw new DatasetFailure("DATASET_EMPTY");
        var csvBytes = csv.ToArray(); var eventBytes = events.ToArray();
        var manifest = new DatasetManifest(1, key.Venue, key.Isin, request.From, request.To,
            request.AllowPartial, request.AllowMissing, missing || partial ? "GapsOrPartial" : "ProviderSnapshots",
            count, DatasetIdentity.Sha(csvBytes), DatasetIdentity.Sha(eventBytes), csvBytes.Length, eventBytes.Length, days);
        return new(new(DatasetIdentity.Id(key.Venue, key.Isin), DatasetIdentity.Version(manifest),
            clock.GetUtcNow(), manifest), csvBytes, eventBytes);
    }
    private static string CsvLine(MarketTrade x) => string.Join(",", new[]
    {
        Quote(x.EventTimeUtc.ToString("O", CultureInfo.InvariantCulture)),
        Quote(x.ObservedAtUtc.ToString("O", CultureInfo.InvariantCulture)), Quote(x.Provider), Quote(x.TradeId),
        Quote(x.OperatingVenue), Quote(x.ExecutionVenue), Quote(x.Isin), Quote(x.Currency),
        x.Price.ToString(CultureInfo.InvariantCulture), x.Quantity.ToString(CultureInfo.InvariantCulture)
    }) + "\n";
    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    private static void Append(MemoryStream stream, byte[] data, int max)
    {
        if (stream.Length + data.Length > max) throw new DatasetFailure("DATASET_BYTE_LIMIT", 413);
        stream.Write(data);
    }
}
