using Microsoft.Extensions.Logging;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Catalog;

// Decorates the P1 reader only when the catalog is enabled. An observation is advisory;
// its storage failure must never turn a successfully published archive into a failed acquisition.
public sealed class CatalogObservingTradeReader(IMarketTradeReader inner, IMarketCatalogStore store,
    TimeProvider clock, ILogger<CatalogObservingTradeReader> logger) : IMarketTradeReader
{
    public Task<TradeArchive?> ReadAsync(TradeDay day, CancellationToken ct) => inner.ReadAsync(day, ct);

    public async Task<DayAcquisition> GetOrAcquireAsync(TradeDay day, CancellationToken ct)
    {
        day = TradeDay.Create(day.Venue, day.Isin, day.Date);
        var result = await inner.GetOrAcquireAsync(day, ct);
        var m = result.Archive?.Index.Manifest;
        await Record(day.Venue, day.Isin, [new(day.Date, result.Status, m?.Provider, m?.Coverage, m?.TradeCount,
            m?.AcquiredAtUtc, result.Archive?.Index.ZipSha256, result.Reason)], ct);
        return result;
    }

    public async Task<IReadOnlyList<DaySummary>> BackfillAsync(string venue, string isin, DateOnly from, DateOnly to,
        CancellationToken ct)
    {
        var day = TradeDay.Create(venue, isin, from);
        var results = await inner.BackfillAsync(day.Venue, day.Isin, from, to, ct);
        await Record(day.Venue, day.Isin, results, ct);
        return results;
    }

    private async Task Record(string venue, string isin, IReadOnlyList<DaySummary> days, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try { await store.RecordOutcomesAsync(venue, isin, days, clock.GetUtcNow(), deadline.Token); }
        catch (CatalogObservationException) { logger.LogWarning("Catalog observation storage unavailable."); }
        catch (OperationCanceledException) { logger.LogWarning("Catalog observation cancelled or timed out."); }
    }
}
