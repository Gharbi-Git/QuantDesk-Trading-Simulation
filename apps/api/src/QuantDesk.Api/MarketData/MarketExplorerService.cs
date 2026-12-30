using System.Text.Json;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Explorer;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Api.MarketData;

internal sealed class MarketExplorerService(IMarketCatalogStore catalog, MarketExplorerProvider provider,
    MarketExplorerSettings settings)
{
    public async Task<ExplorerPage> CatalogAsync(string? q, string? venue, string? kind,
        string? underlying, int offset, int limit, bool enrich, CancellationToken ct)
    {
        var page = await catalog.SearchAsync(CatalogRules.Search(q, venue, kind, null,
            underlying, null, null, offset, limit), ct);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        string? enrichment = null;
        if (enrich && settings.ResolverEnabled)
        {
            try
            {
                var isins = page.Items.Where(x => x.Kind == "Equity").Select(x => x.Isin).Distinct().ToArray();
                if (isins.Length > 0)
                {
                    using var doc = await provider.MapperAsync("/isin?include=none&isins=" + string.Join(',', isins), ct);
                    if (doc is not null && doc.RootElement.TryGetProperty("data", out var data) &&
                        data.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var isin in isins)
                            if (data.TryGetProperty(isin, out var item) && ExplorerRules.Text(item, "isin", 12) == isin &&
                                item.TryGetProperty("resolved", out var resolved) &&
                                ExplorerRules.Text(resolved, "name", 256) is { } label)
                                labels[isin] = label;
                        enrichment = "Resolved";
                    }
                    else enrichment = "Unavailable";
                }
            }
            catch (ExplorerProviderFailure) { enrichment = "Unavailable"; }
            catch (ArgumentException) { enrichment = "Unavailable"; labels.Clear(); }
            catch (InvalidOperationException) { enrichment = "Unavailable"; labels.Clear(); }
        }
        return new(page.Items.Select(x => ExplorerListing.Official(x, labels.GetValueOrDefault(x.Isin))).ToArray(),
            page.Offset, page.Limit, page.HasMore, false, "catalog", enrichment);
    }

    public async Task<ExplorerPage> ResolveAsync(string mode, string? q, string? venue, CancellationToken ct)
    {
        var search = ExplorerRules.SafeSearch(q, mode);
        var mic = venue is null ? null : ExplorerRules.Mic(venue);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        bool truncated = false;
        if (mode == "isin") ids.Add(search);
        else
        {
            string path = mode == "name" ? "/search?name=" + Uri.EscapeDataString(search) + "&limit=25" :
                "/ticker/" + string.Join('/', search.Split('/').Select(Uri.EscapeDataString)) +
                "?limit=25" + (mic is null ? "" : "&mic=" + mic);
            using var doc = await provider.MapperAsync(path, ct);
            if (doc is null) return new([], 0, 100, false, false, "resolver", null);
            var root = doc.RootElement;
            if (root.TryGetProperty("truncated", out var flag) && flag.ValueKind == JsonValueKind.True) truncated = true;
            if (!root.TryGetProperty(mode == "name" ? "results" : "isins", out var results) ||
                results.ValueKind != JsonValueKind.Array || results.GetArrayLength() > 25)
                throw new ExplorerProviderFailure("EXPLORER_UPSTREAM_SCHEMA");
            foreach (var result in results.EnumerateArray())
            {
                var isin = mode == "name" ? ExplorerRules.Text(result, "isin", 12) :
                    result.ValueKind == JsonValueKind.String ? result.GetString() : null;
                if (isin is null) throw new ExplorerProviderFailure("EXPLORER_UPSTREAM_SCHEMA");
                ids.Add(CatalogRules.Isin(isin));
            }
        }
        if (ids.Count == 0) return new([], 0, 100, false, truncated, "resolver", null);
        using var batch = await provider.MapperAsync(
    "/isin?include=tickers&isins=" + string.Join(',', ids.Order()), ct);
        if (batch is null || !batch.RootElement.TryGetProperty("data", out var rows) || rows.ValueKind != JsonValueKind.Object)
            throw new ExplorerProviderFailure("EXPLORER_UPSTREAM_SCHEMA");
        var candidates = new List<ExplorerListing>();
        foreach (var isin in ids)
        {
            if (!rows.TryGetProperty(isin, out var mapped) || mapped.ValueKind != JsonValueKind.Object) continue;
            if (ExplorerRules.Text(mapped, "isin", 12) != isin) throw new ExplorerProviderFailure("EXPLORER_UPSTREAM_SCHEMA");
            candidates.AddRange(ExplorerRules.ParseMapper(mapped).Where(x => mic is null || x.Venue == mic));
        }
        // The resolver does not include all derivatives. Prefer exact authoritative
        // listing rows for supported venues, never import synthetic listing identities.
        var merged = new List<ExplorerListing>();
        foreach (var group in candidates.GroupBy(x => (x.Venue, x.Isin)).OrderBy(x => x.Key.Venue).ThenBy(x => x.Key.Isin))
        {
            if (merged.Count >= 100) { truncated = true; break; }
            var official = group.Key.Venue is "XETR" or "XEUR" ?
                await catalog.FindAsync(group.Key.Venue, group.Key.Isin, ct) : Array.Empty<ReferenceListing>();
            if (official.Count != 0)
                merged.AddRange(official.Select(x => ExplorerListing.Official(x,
                    x.Kind == "Equity" ? group.First().DisplayName : null)));
            else merged.AddRange(group);
        }
        return new(merged.Take(100).ToArray(), 0, 100, false, truncated || merged.Count > 100, "resolver", null);
    }
}
