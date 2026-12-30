using System.Security.Cryptography;
using System.Text.Json;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Datasets;

// Disabled by default. Distribution and persistence of derived data require a separate explicit acknowledgement.
public sealed class MarketDatasetSettings
{
    public bool Enabled { get; set; }
    public bool DatasetRightsConfirmed { get; set; }
    public bool IngestionEnabled { get; set; }
    public string[] IngestionOwnerIds { get; set; } = [];
    public int MaxDays { get; set; } = 31;
    public int MaxRows { get; set; } = 250_000;
    public int MaxBytesPerRepresentation { get; set; } = 32 * 1024 * 1024;
    public int MaxDatasetsPerOwner { get; set; } = 50;
    public long MaxStoredBytesPerOwner { get; set; } = 256L * 1024 * 1024;
    public int MaxSchedulesPerOwner { get; set; } = 20;
    public int PollSeconds { get; set; } = 30;
    public int ScheduleIntervalSeconds { get; set; } = 900;
    public int MaxConcurrentReads { get; set; } = 4;
    public void Validate(MarketDataSettings market, MarketCatalogSettings catalog)
    {
        if (MaxDays is < 1 or > 31 || MaxRows is < 1 or > 500_000 ||
            MaxBytesPerRepresentation is < 1024 or > 64 * 1024 * 1024 ||
            MaxDatasetsPerOwner is < 1 or > 200 || MaxStoredBytesPerOwner is < 1024 or > 2L * 1024 * 1024 * 1024 ||
            MaxSchedulesPerOwner is < 1 or > 50 || PollSeconds is < 15 or > 300 ||
            ScheduleIntervalSeconds is < 300 or > 86400 || MaxConcurrentReads is < 1 or > 8)
            throw new InvalidOperationException("Invalid MarketDatasets limits.");
        if (Enabled && (!DatasetRightsConfirmed || !market.Enabled || !market.UsageRightsConfirmed ||
            !catalog.Enabled || !catalog.ReferenceRightsConfirmed))
            throw new InvalidOperationException("MarketDatasets requires P1/P3 and explicit dataset rights confirmation.");
        if (IngestionEnabled && (!Enabled || IngestionOwnerIds.Length is < 1 or > 20 ||
            IngestionOwnerIds.Any(s => !Guid.TryParse(s, out var id) || id == Guid.Empty ||
                !market.AllowedOwnerIds.Any(a => Guid.TryParse(a, out var allowed) && allowed == id))))
            throw new InvalidOperationException("Ingestion requires explicit, market-authorized operators.");
    }
    public bool Allows(Guid owner, MarketDataSettings market, MarketCatalogSettings catalog) =>
        Enabled && DatasetRightsConfirmed && market.Enabled && market.UsageRightsConfirmed &&
        catalog.Enabled && catalog.ReferenceRightsConfirmed && owner != Guid.Empty &&
        market.AllowedOwnerIds.Any(s => Guid.TryParse(s, out var id) && id == owner);
    public bool AllowsIngestion(Guid owner, MarketDataSettings market, MarketCatalogSettings catalog) =>
        IngestionEnabled && Allows(owner, market, catalog) &&
        IngestionOwnerIds.Any(s => Guid.TryParse(s, out var id) && id == owner);
}

public sealed record DatasetRequest(string Venue, string Isin, DateOnly From, DateOnly To,
    bool AllowPartial = false, bool AllowMissing = false);
public sealed record DatasetSourceDay(DateOnly Date, string State, CalendarEvidence? Calendar,
    string? Provider, DayCoverage? Coverage, int TradeCount, string? ZipSha256, string? TradesSha256,
    DateTimeOffset? AcquiredAtUtc, string? Attribution, int? ExcludedZeroQuantityRecordCount,
    int? ExcludedSourcePretradeRecordCount);
public sealed record DatasetManifest(int SchemaVersion, string Venue, string Isin, DateOnly From, DateOnly To,
    bool AllowPartial, bool AllowMissing, string Completeness, int TradeCount, string CsvSha256, string EventsSha256,
    int CsvBytes, int EventsBytes, IReadOnlyList<DatasetSourceDay> Days);
public sealed record DatasetDescriptor(string DatasetId, string DatasetVersion, DateTimeOffset CreatedAtUtc,
    DatasetManifest Manifest);
public sealed record DatasetPayload(DatasetDescriptor Descriptor, byte[] Csv, byte[] Events);
public sealed record ReplayEvent(int Sequence, MarketTrade Trade, long ElapsedTicks);
public sealed record ReplayPage(string DatasetId, string DatasetVersion, int Offset, int NextOffset, bool HasMore,
    int TotalTrades, IReadOnlyList<ReplayEvent> Events);
public sealed record TradeBar(DateTimeOffset StartUtc, string Currency, decimal Open, decimal High, decimal Low,
    decimal Close, decimal Volume, int TradeCount);
public sealed record IngestionSchedule(Guid Id, string Venue, string Isin, bool IncludeToday, DateTimeOffset NextDueUtc,
    DateTimeOffset? LastRunUtc, string? LastStatus, string? LastReason);
public sealed record IngestionClaim(Guid Owner, IngestionSchedule Schedule, Guid Lease);
public sealed record IngestionRequest(string Venue, string Isin, bool IncludeToday = false);
public sealed class DatasetFailure(string code, int status = 409) : Exception(code)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

public static class DatasetIdentity
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public static string Id(string venue, string isin) => $"md-{venue.ToLowerInvariant()}-{isin.ToLowerInvariant()}";
    public static string Version(DatasetManifest manifest) => Sha(JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
    public static bool Valid(string id, string version) => id is { Length: 20 } && id.StartsWith("md-", StringComparison.Ordinal) &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') &&
        version is { Length: 64 } && version.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    public static void ValidatePayload(DatasetPayload payload)
    {
        var d = payload.Descriptor; var m = d.Manifest;
        if (m.SchemaVersion != 1 || !Valid(d.DatasetId, d.DatasetVersion) ||
            d.DatasetId != Id(m.Venue, m.Isin) || d.DatasetVersion != Version(m) ||
            m.CsvBytes != payload.Csv.Length || m.EventsBytes != payload.Events.Length ||
            m.CsvSha256 != Sha(payload.Csv) || m.EventsSha256 != Sha(payload.Events))
            throw new DatasetFailure("DATASET_INTEGRITY_FAILED", 503);
    }
}
public interface IMarketDatasetStore
{
    Task<DatasetDescriptor> PutAsync(Guid owner, DatasetPayload payload, CancellationToken ct);
    Task<DatasetDescriptor?> FindAsync(Guid owner, string id, string version, bool allowDirect, CancellationToken ct);
    Task<DatasetPayload?> ReadAsync(Guid owner, string id, string version, bool allowDirect, CancellationToken ct);
    Task<IReadOnlyList<DatasetDescriptor>> ListAsync(Guid owner, bool allowDirect, int offset, int limit, CancellationToken ct);
    Task<IReadOnlyList<IngestionSchedule>> SchedulesAsync(Guid owner, CancellationToken ct);
    Task<IngestionSchedule> ScheduleAsync(Guid owner, IngestionRequest request, CancellationToken ct);
    Task<bool> RemoveScheduleAsync(Guid owner, Guid id, CancellationToken ct);
    Task<IngestionClaim?> ClaimAsync(Guid[] owners, CancellationToken ct);
    Task CompleteAsync(IngestionClaim claim, string status, string? reason, CancellationToken ct);
}
