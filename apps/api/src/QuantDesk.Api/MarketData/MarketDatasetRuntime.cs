using System.Diagnostics.Metrics;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Datasets;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Api.MarketData;

public sealed class MarketDatasetRuntime : IDisposable
{
    private readonly Meter _meter = new("QuantDesk.MarketDatasets","1.0");
    private readonly Counter<long> _requests;
    public MarketDatasetRuntime(MarketDatasetSettings settings)
    {
        Work = new(settings.MaxConcurrentReads);
        _requests = _meter.CreateCounter<long>("quantdesk.market.dataset.requests");
    }
    private long _completed, _rejected, _ingestionRuns, _ingestionFailures;
    public SemaphoreSlim Work { get; }
    public void Record(bool success)
    {
        if (success) Interlocked.Increment(ref _completed); else Interlocked.Increment(ref _rejected);
        _requests.Add(1,
            new KeyValuePair<string, object?>("outcome",success ? "ok" : "rejected"));
    }
    public void Ingested(bool success)
    {
        Interlocked.Increment(ref _ingestionRuns);
        if (!success) Interlocked.Increment(ref _ingestionFailures);
    }
    public object Snapshot() => new { completed=Interlocked.Read(ref _completed), rejected=Interlocked.Read(ref _rejected),
        ingestionRuns=Interlocked.Read(ref _ingestionRuns), ingestionFailures=Interlocked.Read(ref _ingestionFailures),
        scope="ProcessLocal", nativeDatasetMounts=false };
    public void Dispose() { Work.Dispose(); _meter.Dispose(); }
}

public sealed class MarketIngestionService(MarketDatasetSettings settings, MarketDataSettings market,
    MarketCatalogSettings catalog, IMarketDatasetStore store, IMarketTradeReader reader, IMarketCatalogStore reference,
    MarketDatasetRuntime runtime, TimeProvider clock, ILogger<MarketIngestionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.IngestionEnabled) return;
        var owners = settings.IngestionOwnerIds.Select(Guid.Parse).Distinct().ToArray();
        // No job on startup when disabled; one claim per poll bounds upstream pressure.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var claim = await store.ClaimAsync(owners,stoppingToken);
                if (claim is not null)
                {
                    using var ttl = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    ttl.CancelAfter(TimeSpan.FromMinutes(4)); // shorter than the DB lease
                    var status = "failed"; string? reason = null;
                    try
                    {
                        (status,reason) = await Acquire(claim,ttl.Token);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (OperationCanceledException) { reason = "INGESTION_DEADLINE"; }
                    catch (Exception ex)
                    {
                        reason = "INGESTION_FAILURE";
                        logger.LogWarning("Market ingestion failed: {Type}",ex.GetType().Name);
                    }
                    runtime.Ingested(status is "ok" or "skipped");
                    await store.CompleteAsync(claim,status,reason,stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning("Market ingestion poll failed: {Type}",ex.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(settings.PollSeconds),stoppingToken);
        }
    }

    private async Task<(string, string?)> Acquire(IngestionClaim claim, CancellationToken ct)
    {
        if (!settings.AllowsIngestion(claim.Owner,market,catalog)) return ("skipped","NOT_AUTHORIZED");
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var dates = claim.Schedule.IncludeToday ? new[] { today.AddDays(-1), today } : new[] { today.AddDays(-1) };
        var outcomes = new List<string>();
        foreach (var date in dates)
        {
            var key = TradeDay.Create(claim.Schedule.Venue,claim.Schedule.Isin,date);
            var evidence = (await reference.CoverageAsync(key.Venue,key.Isin,date,date,market.DeutscheBoerseTermsAccepted,ct)).SingleOrDefault();
            // Closure is advisory; skip automatic acquisition, never delete or hide verified archives.
            if (evidence?.Calendar?.Status == "Closed") continue;
            var outcome = await reader.GetOrAcquireAsync(key,ct);
            outcomes.Add(outcome.Archive?.Index.Manifest.Coverage == DayCoverage.Snapshot &&
                (outcome.Status is "acquired" or "cached") ? "ok" :
                outcome.Archive is null ? "unavailable" : "partial");
        }
        if (outcomes.Count == 0) return ("skipped","CALENDAR_CLOSED");
        if (outcomes.All(x=>x=="ok")) return ("ok",null);
        if (outcomes.All(x=>x=="unavailable")) return ("unavailable","PROVIDERS_UNAVAILABLE");
        return ("partial","INCOMPLETE_OR_STALE");
    }
}
