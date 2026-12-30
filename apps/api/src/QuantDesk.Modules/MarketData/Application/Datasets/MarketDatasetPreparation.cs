using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Datasets;

public sealed class MarketSdkSettings
{
    public bool Enabled { get; set; }
    public bool AutomaticAcquisitionEnabled { get; set; }
    public void Validate(MarketDatasetSettings datasets)
    {
        if (Enabled && !datasets.Enabled || AutomaticAcquisitionEnabled && !Enabled)
            throw new InvalidOperationException("MarketSdk requires enabled datasets and explicit acquisition opt-in.");
    }
}
public sealed record PrepareMarketDataset(string Venue, DateOnly From, DateOnly To, string? Isin = null,
    string? Symbol = null, bool AcquireMissing = false, bool AllowPartial = false, bool AllowMissing = false);
public sealed record MarketSearchInput(string? Query = null, string? Venue = null, string? Kind = null,
    string? Status = null, string? UnderlyingIsin = null, string? ProductCode = null, DateOnly? Expiry = null,
    int Offset = 0, int Limit = 100);
public sealed record MarketCoverageInput(string Venue, string Isin, DateOnly From, DateOnly To);
public sealed record MarketDatasetLookup(string DatasetId, string Version);
public sealed class MarketDatasetPreparation(IMarketTradeReader reader, IMarketCatalogStore catalog,
    IMarketDatasetStore store, MarketDatasetBuilder builder, MarketDataSettings market, MarketCatalogSettings catalogSettings,
    MarketDatasetSettings settings, MarketSdkSettings sdk, TimeProvider clock)
{
    public async Task<DatasetDescriptor> PrepareAsync(Guid owner, PrepareMarketDataset request, CancellationToken ct)
    {
        if (!sdk.Enabled || !settings.Allows(owner, market, catalogSettings))
            throw new DatasetFailure("MARKET_SDK_NOT_AUTHORIZED", 403);
        CatalogRules.Range(request.From,request.To);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (request.To >= today || request.To.DayNumber - request.From.DayNumber >= settings.MaxDays)
            throw new DatasetFailure("INVALID_DATASET_RANGE",400);
        if ((request.Isin is null) == (request.Symbol is null))
            throw new DatasetFailure("SPECIFY_EXACTLY_ONE_INSTRUMENT",400);
        var venue = CatalogRules.Venue(request.Venue);
        string isin;
        if (request.Isin is not null) isin = CatalogRules.Isin(request.Isin);
        else
        {
            var symbol = CatalogRules.Required(request.Symbol,64);
            var results = await catalog.SearchAsync(CatalogRules.Search(symbol,venue,null,null,null,null,null,0,100),ct);
            var matches = results.Items.Where(x=>string.Equals(x.Symbol,symbol,StringComparison.OrdinalIgnoreCase))
                .Select(x=>x.Isin).Distinct(StringComparer.Ordinal).ToArray();
            if (results.HasMore || matches.Length != 1)
                throw new DatasetFailure(matches.Length==0 && !results.HasMore ? "INSTRUMENT_NOT_FOUND" : "AMBIGUOUS_SYMBOL",409);
            isin = matches[0];
        }
        var scope = new DatasetRequest(venue,isin,request.From,request.To,request.AllowPartial,request.AllowMissing);
        if (request.AcquireMissing)
        {
            if (!sdk.AutomaticAcquisitionEnabled) throw new DatasetFailure("AUTOMATIC_ACQUISITION_DISABLED",403);
            var days = await catalog.CoverageAsync(venue,isin,request.From,request.To,market.DeutscheBoerseTermsAccepted,ct);
            var plan = CatalogCoveragePlanner.Build(venue,isin,request.From,request.To,days,clock.GetUtcNow(),market);
            var work = plan.Days.Where(d => d.WithinAcquisitionWindow &&
                d.CalendarStatus != "Closed" && (d.State is "Missing" or "Unavailable" or "IndexedPartial" or "IndexedInProgress")).ToArray();
            await Parallel.ForEachAsync(work,new ParallelOptions{MaxDegreeOfParallelism=market.MaxParallel,CancellationToken=ct},
                async (day,token)=>{ await reader.GetOrAcquireAsync(TradeDay.Create(venue,isin,day.Date),token); });
        }
        // Always re-read and verify the exact indexed archives after acquisition.
        return await store.PutAsync(owner,await builder.BuildAsync(scope,ct),ct);
    }
}
