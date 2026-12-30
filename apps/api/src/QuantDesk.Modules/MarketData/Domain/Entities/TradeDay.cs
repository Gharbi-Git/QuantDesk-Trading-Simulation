using System.Globalization;
using System.Text.Json.Serialization;

namespace QuantDesk.Modules.MarketData.Domain.Entities;

public sealed record TradeDay(string Venue, string Isin, DateOnly Date)
{
    public static TradeDay Create(string venue, string isin, DateOnly date)
    {
        venue = venue.Trim().ToUpperInvariant();
        isin = isin.Trim().ToUpperInvariant();
        if (venue is not ("XETR" or "XEUR")) throw new ArgumentException("Phase 1 supports XETR and XEUR only.");
        if (isin.Length != 12 || !isin.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9') ||
            isin[0] is < 'A' or > 'Z' || isin[1] is < 'A' or > 'Z' || isin[^1] is < '0' or > '9')
            throw new ArgumentException("A valid 12-character ISIN is required.");
        var expanded = string.Concat(isin.Select(c => c <= '9' ? c.ToString() : (c - 'A' + 10).ToString(CultureInfo.InvariantCulture)));
        var sum = 0;
        for (int i = expanded.Length - 1, j = 0; i >= 0; i--, j++)
        {
            var n = (expanded[i] - '0') * (j % 2 == 0 ? 1 : 2);
            sum += n / 10 + n % 10;
        }
        if (sum % 10 != 0) throw new ArgumentException("ISIN checksum is invalid.");
        return new(venue, isin, date);
    }
    public string Key => $"{Venue}:{Isin}:{Date:yyyy-MM-dd}";
}

public sealed record MarketTrade(
    string Provider, string TradeId, string OperatingVenue, string ExecutionVenue,
    string Isin, string Currency, decimal Price, decimal Quantity,
    DateTimeOffset EventTimeUtc, DateTimeOffset ObservedAtUtc,
    string? SourceFlags, bool? OffBook);

[JsonConverter(typeof(JsonStringEnumConverter<DayCoverage>))]
public enum DayCoverage { Snapshot, InProgress, Partial }
public sealed record ProviderDay(string Provider, TradeDay Day, DayCoverage Coverage, DateTimeOffset AcquiredAtUtc,
    IReadOnlyList<MarketTrade> Trades, string Attribution, int? ExcludedZeroQuantityRecordCount = null,
    int? ExcludedSourcePretradeRecordCount = null);

public sealed record TradeArchiveManifest(int SchemaVersion, TradeDay Day, string Provider, DayCoverage Coverage,
    DateTimeOffset AcquiredAtUtc, int TradeCount, string TradesSha256, string Attribution,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExcludedZeroQuantityRecordCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExcludedSourcePretradeRecordCount = null);

public sealed record ArchiveIndex(string RelativePath, string ZipSha256, TradeArchiveManifest Manifest);
public sealed record TradeArchive(ArchiveIndex Index, byte[] Bytes);
public sealed record DayAcquisition(string Status, TradeArchive? Archive, string? Reason);
public sealed record DaySummary(DateOnly Date, string Status, string? Provider, DayCoverage? Coverage,
    int? TradeCount, DateTimeOffset? AcquiredAtUtc, string? ZipSha256, string? Reason);
