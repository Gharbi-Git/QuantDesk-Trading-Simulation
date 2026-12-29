using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Catalog;

public static class CatalogCoveragePlanner
{
    // Inventory reads index metadata, not ZIP bytes. P1 GET /archive is the verified download.
    public static CoverageReport Build(string venue, string isin, DateOnly from, DateOnly to,
        IReadOnlyList<CoverageEvidence> evidence, DateTimeOffset now, MarketDataSettings settings)
    {
        CatalogRules.Range(from, to);
        var day = TradeDay.Create(venue, isin, from);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var lookup = evidence.ToDictionary(x => x.Date);
        var days = new List<CatalogDay>();
        for (var i = 0; i <= to.DayNumber - from.DayNumber; i++)
        {
            var date = from.AddDays(i);
            lookup.TryGetValue(date, out var record);
            var index = record?.Archive;
            var manifest = index?.Manifest;
            var calendar = record?.Calendar;
            var calendarStatus = calendar?.Status ?? "Unknown";
            var available = date >= today.AddMonths(-1) && date <= today;
            var state = record?.InvalidIndex == true ? "IndexInvalid" : manifest?.Coverage switch
            {
                DayCoverage.Snapshot => "IndexedSnapshot",
                DayCoverage.Partial => "IndexedPartial",
                DayCoverage.InProgress => "IndexedInProgress",
                _ => record?.LastAcquisition?.Status == "unavailable" ? "Unavailable" : "Missing"
            };
            var fresh = manifest is not null && now >= manifest.AcquiredAtUtc &&
                now - manifest.AcquiredAtUtc < (manifest.Coverage != DayCoverage.Snapshot || date >= today.AddDays(-1)
                    ? TimeSpan.FromSeconds(settings.RefreshSeconds) : TimeSpan.FromHours(settings.HistoricalRefreshHours));
            // A calendar closure is advisory. Never erase an archive or claim absence of trades.
            var action = date > today ? "Future" : !available
                ? manifest is not null ? "ReadIndexed" : "OutsideWindow"
                : record?.InvalidIndex == true ? "ReviewIndex"
                : manifest is not null ? (fresh ? "ReadIndexed" : "Refresh")
                : calendarStatus == "Closed" ? "ReviewClosedSession"
                : state == "Unavailable" ? "Retry" : "Acquire";
            days.Add(new(date, state, calendarStatus, calendar, available, action, manifest?.Provider,
                manifest?.Coverage, manifest?.TradeCount, index?.ZipSha256, manifest?.AcquiredAtUtc,
                manifest?.ExcludedZeroQuantityRecordCount, record?.LastAcquisition,
                manifest?.ExcludedSourcePretradeRecordCount));
        }
        return new(day.Venue, day.Isin, from, to, now, "IndexOnly", days);
    }
}
