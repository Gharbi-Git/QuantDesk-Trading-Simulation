using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.UseCases;

// Single API replica in this checkpoint. Fixed stripes bound synchronization memory;
// concurrent requests for the same day reuse the first successful verified publication.
public sealed class MarketTradeReader : IMarketTradeReader
{
    private readonly ITradeArchiveStore _store;
    private readonly ITradeDayProvider[] _providers;
    private readonly MarketDataSettings _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger<MarketTradeReader>? _logger;
    private readonly SemaphoreSlim[] _stripes = Enumerable.Range(0, 128).Select(_ => new SemaphoreSlim(1)).ToArray();
    private readonly SemaphoreSlim _fetchSlots;
    private readonly SemaphoreSlim _pending;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _cooldowns = new(StringComparer.Ordinal);
    public MarketTradeReader(ITradeArchiveStore store, IEnumerable<ITradeDayProvider> providers, MarketDataSettings settings, TimeProvider clock, ILogger<MarketTradeReader>? logger = null)
    {
        _store = store; _providers = providers.ToArray(); _settings = settings; _clock = clock; _logger = logger;
        _fetchSlots = new(settings.MaxParallel); _pending = new(settings.MaxPending);
    }
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
    public async Task<TradeArchive?> ReadAsync(TradeDay day, CancellationToken ct)
    {
        var archive = await _store.ReadAsync(TradeDay.Create(day.Venue, day.Isin, day.Date), ct);
        return CanRead(archive) ? archive : null;
    }
    private bool CanRead(TradeArchive? archive) => archive is not null &&
        (archive.Index.Manifest.Provider == "sparcero" ||
         (archive.Index.Manifest.Provider == "deutsche-boerse" && _settings.DeutscheBoerseTermsAccepted));

    public async Task<DayAcquisition> GetOrAcquireAsync(TradeDay day, CancellationToken ct)
    {
        day = TradeDay.Create(day.Venue, day.Isin, day.Date);
        if (day.Date > Today) throw new ArgumentException("Future days cannot be acquired.");
        if (!await _pending.WaitAsync(0, ct)) return new("unavailable", null, "CAPACITY");
        try
        {
            var stripe = _stripes[SHA256.HashData(Encoding.UTF8.GetBytes(day.Key))[0] % _stripes.Length];
            await stripe.WaitAsync(ct);
            try
            {
                var cached = await ReadAsync(day, ct);
                var now = _clock.GetUtcNow();
                if (day.Date < Today.AddMonths(-1))
                    return cached is null ? new("unavailable", null, "OUTSIDE_BACKFILL_WINDOW") : new("cached", cached, null);
                if (cached is not null && IsFresh(cached.Index.Manifest, now))
                    return new("cached", cached, null);
                await _fetchSlots.WaitAsync(ct);
                try
                {
                    ProviderDay? partial = null;
                    foreach (var provider in _providers)
                    {
                        if (!provider.Supports(day, now) || (_cooldowns.TryGetValue(provider.Name, out var until) && until > _clock.GetUtcNow())) continue;
                        try
                        {
                            var result = await FetchWithRetry(provider, day, ct);
                            if (result.Day != day || result.Provider != provider.Name)
                                throw new ProviderFailure("PROVIDER_SCOPE_MISMATCH");
                            if (result.Coverage == DayCoverage.Partial)
                            {
                                // Never merge uncertain rows from differing sources or displace a better snapshot.
                                partial ??= result;
                                continue;
                            }
                            return new("acquired", await _store.PublishAsync(result, ct), null);
                        }
                        catch (ProviderFailure ex)
                        {
                            _logger?.LogWarning("Market provider {Provider} rejected {Venue} {Isin} {Date}: {Code}.",
                                provider.Name, day.Venue, day.Isin, day.Date, ex.Code);
                            // A provider-wide cooldown prevents repeated day requests from hammering a rate-limited endpoint.
                            var cooldown = ex.Code switch
                            {
                                "RATE_LIMIT" => ex.RetryAfter ?? TimeSpan.FromMinutes(1),
                                "AUTH" => TimeSpan.FromMinutes(1),
                                _ when ex.Transient => TimeSpan.FromSeconds(5),
                                _ => TimeSpan.Zero
                            };
                            if (cooldown > TimeSpan.Zero)
                            {
                                var expiry = _clock.GetUtcNow().Add(cooldown);
                                _cooldowns.AddOrUpdate(provider.Name, expiry, (_, prior) => prior > expiry ? prior : expiry);
                            }
                        }
                    }
                    if (cached is not null && (partial is null || cached.Index.Manifest.Coverage != DayCoverage.Partial))
                        return new("stale", cached, "PROVIDER_UNAVAILABLE_OR_INCOMPLETE");
                    if (partial is not null)
                    {
                        if (cached is not null && cached.Index.Manifest.TradeCount >= partial.Trades.Count)
                            return new("stale", cached, "PROVIDER_INCOMPLETE");
                        return new("partial", await _store.PublishAsync(partial, ct), "PROVIDER_INCOMPLETE");
                    }
                    return cached is null ? new("unavailable", null, "PROVIDERS_UNAVAILABLE") : new("stale", cached, "PROVIDERS_UNAVAILABLE");
                }
                finally { _fetchSlots.Release(); }
            }
            finally { stripe.Release(); }
        }
        finally { _pending.Release(); }
    }
    private bool IsFresh(TradeArchiveManifest m, DateTimeOffset now)
    {
        var ttl = m.Coverage != DayCoverage.Snapshot || m.Day.Date >= Today.AddDays(-1)
            ? TimeSpan.FromSeconds(_settings.RefreshSeconds) : TimeSpan.FromHours(_settings.HistoricalRefreshHours);
        return now >= m.AcquiredAtUtc && now - m.AcquiredAtUtc < ttl;
    }
    private static async Task<ProviderDay> FetchWithRetry(ITradeDayProvider p, TradeDay d, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                try { return await p.FetchAsync(d, deadline.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ProviderFailure("TIMEOUT", true); }
            }
            catch (ProviderFailure e) when (attempt == 0 && e.Transient && (e.RetryAfter is null || e.RetryAfter <= TimeSpan.FromSeconds(3)))
            {
                await Task.Delay(e.RetryAfter ?? TimeSpan.FromMilliseconds(Random.Shared.Next(250, 750)), ct);
            }
        }
    }
    public async Task<IReadOnlyList<DaySummary>> BackfillAsync(string venue, string isin, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from > to || to > Today || to.DayNumber - from.DayNumber > 31)
            throw new ArgumentException("Request must cover at most 32 calendar days, ending no later than today.");
        var days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(i => TradeDay.Create(venue, isin, from.AddDays(i))).ToArray();
        var results = new DaySummary[days.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, days.Length), new ParallelOptions { MaxDegreeOfParallelism = _settings.MaxParallel, CancellationToken = ct }, async (i, token) =>
        {
            var r = await GetOrAcquireAsync(days[i], token);
            var m = r.Archive?.Index.Manifest;
            results[i] = new(days[i].Date, r.Status, m?.Provider, m?.Coverage, m?.TradeCount, m?.AcquiredAtUtc, r.Archive?.Index.ZipSha256, r.Reason);
        });
        return results;
    }
}
