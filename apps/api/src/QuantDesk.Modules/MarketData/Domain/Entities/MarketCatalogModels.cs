namespace QuantDesk.Modules.MarketData.Domain.Entities;

// Listing identity is deliberately separate from the P1 tape identity (venue, ISIN).
public sealed record ReferenceListing(
    string Venue, string Isin, string ListingId, string Name, string? Symbol,
    string Kind, string Currency, string Status, string? ProductCode,
    string? UnderlyingIsin, DateOnly? Expiry, decimal? Strike, string? OptionRight,
    decimal? ContractMultiplier, DateOnly SourceAsOf, string Source, Guid ImportId);

public sealed record ReferenceInput(
    string Venue, string Isin, string ListingId, string Name, string? Symbol,
    string Kind, string Currency, string Status, string? ProductCode = null,
    string? UnderlyingIsin = null, DateOnly? Expiry = null, decimal? Strike = null,
    string? OptionRight = null, decimal? ContractMultiplier = null);

public sealed record CalendarInput(string Venue, DateOnly Date, string Status, string? Reason = null);
public sealed record ReferenceImportInput(DateOnly SourceAsOf, string SourceReference, ReferenceInput[] Instruments);
public sealed record CalendarImportInput(DateOnly SourceAsOf, string SourceReference, CalendarInput[] Days);
public sealed record CatalogImportBatch(string Source, DateOnly SourceAsOf, string SourceReference,
    string Sha256, IReadOnlyList<ReferenceInput> Instruments, IReadOnlyList<CalendarInput> Days);
public sealed record CatalogImportResult(Guid ImportId, string Source, DateOnly SourceAsOf, string Sha256,
    int InputRows, int AppliedRows, bool Replayed);
public sealed record CatalogImportInfo(Guid ImportId, string Source, DateOnly SourceAsOf, string SourceReference,
    string Sha256, DateTimeOffset ImportedAtUtc, int InputRows, int AppliedRows);
public sealed record CatalogSearch(string? Query, string? Venue, string? Kind, string? Status,
    string? UnderlyingIsin, string? ProductCode, DateOnly? Expiry, int Offset, int Limit);
public sealed record CatalogPage<T>(IReadOnlyList<T> Items, int Offset, int Limit, bool HasMore);
public sealed record CalendarEvidence(string Status, string? Reason, DateOnly SourceAsOf, string SourceReference);
public sealed record AcquisitionEvidence(string Status, string? Reason, string? Provider, string? ZipSha256,
    DateTimeOffset ObservedAtUtc);
public sealed record CoverageEvidence(DateOnly Date, ArchiveIndex? Archive, bool InvalidIndex,
    CalendarEvidence? Calendar, AcquisitionEvidence? LastAcquisition);
public sealed record CatalogDay(DateOnly Date, string State, string CalendarStatus, CalendarEvidence? Calendar,
    bool WithinAcquisitionWindow, string RecommendedAction, string? Provider, DayCoverage? Coverage,
    int? TradeCount, string? Sha256, DateTimeOffset? AcquiredAtUtc, int? ExcludedZeroQuantityRecordCount,
    AcquisitionEvidence? LastAcquisition, int? ExcludedSourcePretradeRecordCount = null);
public sealed record CoverageReport(string Venue, string Isin, DateOnly From, DateOnly To,
    DateTimeOffset AsOfUtc, string IntegrityMode, IReadOnlyList<CatalogDay> Days);
public sealed record ArchiveInventory(string Venue, string Isin, DateOnly FirstIndexedDay, DateOnly LastIndexedDay,
    long IndexedDays, long SnapshotDays, long PartialDays, long InProgressDays, long IndexedTradeCount);
