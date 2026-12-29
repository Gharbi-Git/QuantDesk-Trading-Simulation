using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Catalog;

public interface IMarketCatalogStore
{
    Task<CatalogImportResult> ImportAsync(CatalogImportBatch batch, CancellationToken ct);
    Task<CatalogImportInfo?> GetImportAsync(Guid id, CancellationToken ct);
    Task<CatalogPage<ReferenceListing>> SearchAsync(CatalogSearch search, CancellationToken ct);
    Task<IReadOnlyList<ReferenceListing>> FindAsync(string venue, string isin, CancellationToken ct);
    Task<IReadOnlyList<CoverageEvidence>> CoverageAsync(string venue, string isin,
        DateOnly from, DateOnly to, bool allowDirect, CancellationToken ct);
    Task<CatalogPage<ArchiveInventory>> InventoryAsync(DateOnly from, DateOnly to, string? venue,
        int offset, int limit, bool allowDirect, CancellationToken ct);
    Task RecordOutcomesAsync(string venue, string isin, IReadOnlyList<DaySummary> days,
        DateTimeOffset observedAtUtc, CancellationToken ct);
}

public sealed class CatalogObservationException(Exception inner)
    : Exception("Could not persist the acquisition observation.", inner) { }
