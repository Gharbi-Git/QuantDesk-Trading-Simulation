using System.Text.Json;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Explorer;

public sealed class MarketExplorerSettings
{
    public bool Enabled { get; set; }
    public bool ResolverEnabled { get; set; }
    public bool ResolverRightsConfirmed { get; set; }
    public bool LogosEnabled { get; set; }
    public bool LogoRightsConfirmed { get; set; }
    public string LogoApiKey { get; set; } = "";
    // Operator-verified fund/issuer identifiers, never guessed ticker suffixes.
    public Dictionary<string, string> LogoTickerOverrides { get; set; } = new(StringComparer.Ordinal);
    public bool ReferenceSyncEnabled { get; set; }
    public string[] SyncOperatorIds { get; set; } = [];
    public string XetraCsvUrl { get; set; } = "";
    public bool XetraAutoDiscover { get; set; }
    public int DiscoveryRefreshMinutes { get; set; } = 60;
    public int BacklogIntervalSeconds { get; set; } = 60;
    public bool EurexSyncEnabled { get; set; }
    public string EurexApiKey { get; set; } = "";
    public string[] EurexProductCodes { get; set; } = [];
    // Empty product scope is NOT an implicit full-market authorization.
    public bool AllEquityOptionProducts { get; set; }
    public int SyncIntervalMinutes { get; set; } = 60;
    public int ProductsPerCycle { get; set; } = 8;
    public int MaxPagesPerProduct { get; set; } = 500;
    public int MaxProductPages { get; set; } = 100;
    public int MaxProviderRequestsPerMinute { get; set; } = 90;
    public int MaxLookupBytes { get; set; } = 4 * 1024 * 1024;

    public bool CanSync(Guid owner) => ReferenceSyncEnabled &&
        SyncOperatorIds.Any(x => Guid.TryParse(x, out var id) && id == owner);

    public void Validate(MarketDataSettings market, MarketCatalogSettings catalog)
    {
        if (SyncIntervalMinutes is < 15 or > 1440 || ProductsPerCycle is < 1 or > 100 ||
            DiscoveryRefreshMinutes is < 15 or > 1440 || BacklogIntervalSeconds is < 30 or > 900 ||
            MaxPagesPerProduct is < 1 or > 2000 || MaxProductPages is < 1 or > 500 ||
            MaxProviderRequestsPerMinute is < 5 or > 300 || MaxLookupBytes is < 65536 or > 16 * 1024 * 1024)
            throw new InvalidOperationException("Invalid MarketExplorer limits.");
        if (Enabled && (!market.Enabled || !market.UsageRightsConfirmed || !catalog.Enabled || !catalog.ReferenceRightsConfirmed))
            throw new InvalidOperationException("MarketExplorer requires enabled market and catalog rights.");
        if (ResolverEnabled && (!Enabled || !ResolverRightsConfirmed || string.IsNullOrWhiteSpace(market.SparceroApiKey)))
            throw new InvalidOperationException("Resolver requires explicit rights and Sparcero credentials.");
        if (LogosEnabled && (!Enabled || !LogoRightsConfirmed || string.IsNullOrWhiteSpace(LogoApiKey)))
            throw new InvalidOperationException("Logos require explicit rights and logo credentials.");
        if (LogoTickerOverrides.Count > 2000 || LogoTickerOverrides.Any(x =>
            CatalogRules.Isin(x.Key) != x.Key || x.Value.Length is < 1 or > 32 ||
            !x.Value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' || c == '_') ||
            x.Value.All(c => c == '.')))
            throw new InvalidOperationException("Invalid approved logo mapping.");
        if (ReferenceSyncEnabled && (!Enabled || !catalog.ImportsEnabled || SyncOperatorIds.Length == 0 ||
            SyncOperatorIds.Any(x => !Guid.TryParse(x, out var id) || id == Guid.Empty ||
                !catalog.ImportOperatorIds.Any(y => Guid.TryParse(y, out var other) && id == other) ||
                !market.AllowedOwnerIds.Any(y => Guid.TryParse(y, out var other) && id == other)) ||
            (string.IsNullOrWhiteSpace(XetraCsvUrl) && !XetraAutoDiscover && !EurexSyncEnabled)))
            throw new InvalidOperationException("Reference sync requires nominated market-authorized catalog operators and sources.");
        if (!string.IsNullOrWhiteSpace(XetraCsvUrl)) _ = ExplorerRules.XetraUri(XetraCsvUrl);
        if (EurexSyncEnabled && (!ReferenceSyncEnabled || string.IsNullOrWhiteSpace(EurexApiKey) ||
            (!AllEquityOptionProducts && EurexProductCodes.Length == 0)))
            throw new InvalidOperationException("Configure authorized Eurex scope and API credentials.");
        if (EurexProductCodes.Length > 1000 || EurexProductCodes.Any(x => !ExplorerRules.IsProductCode(x)) ||
            (AllEquityOptionProducts && EurexProductCodes.Length != 0))
            throw new InvalidOperationException("Invalid Eurex product scope.");
    }
}

public sealed record ExplorerListing(string Venue, string Isin, string? ListingId, string Name,
    string? Symbol, string Kind, string? Currency, string Status, string Source,
    DateOnly? SourceAsOf, string? UnderlyingIsin = null, DateOnly? Expiry = null,
    decimal? Strike = null, string? OptionRight = null, decimal? ContractMultiplier = null,
    string? ProductCode = null, string? DisplayName = null)
{
    public bool AcquisitionSupported => Venue is "XETR" or "XEUR";
    public bool Catalogued => ListingId is not null;
    public string CoverageStatus => "NotChecked";
    public string? LogoIsin => Kind == "Option" || Kind == "Future" ? UnderlyingIsin :
        Kind is "Equity" or "ETF" or "ETN" or "ETC" ? Isin : null;

    public static ExplorerListing Official(ReferenceListing row, string? displayName = null) => new(
        row.Venue, row.Isin, row.ListingId, row.Name, row.Symbol, row.Kind, row.Currency, row.Status,
        row.Source, row.SourceAsOf, row.UnderlyingIsin, row.Expiry, row.Strike, row.OptionRight,
        row.ContractMultiplier, row.ProductCode, displayName);
}

public sealed record ExplorerPage(IReadOnlyList<ExplorerListing> Items, int Offset, int Limit,
    bool HasMore, bool Truncated, string Source, string? EnrichmentStatus);
public sealed record ExplorerProduct(long ProductId, string Code, string Name, string Currency, string? UnderlyingIsin);

public static class ExplorerRules
{
    public static bool IsProductCode(string? value) => value is { Length: >= 1 and <= 20 } &&
        value.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));

    public static Uri XetraUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Host is not ("www.cashmarket.deutsche-boerse.com" or "www.xetra.com" or "xetra.com") ||
            !uri.AbsolutePath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Xetra sync requires a direct official HTTPS CSV URL.");
        return uri;
    }
    public static string Mic(string value)
    {
        var clean = CatalogRules.Required(value, 4).ToUpperInvariant();
        if (clean.Length != 4 || clean.Any(c => !char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c)))
            throw new ArgumentException("Invalid MIC.");
        return clean;
    }
    public static string? Text(JsonElement value, string key, int max)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out var prop) ||
            prop.ValueKind != JsonValueKind.String) return null;
        return CatalogRules.Optional(prop.GetString(), max);
    }
    public static string? Currency(string? value) => value is { Length: 3 } &&
        value.All(char.IsAsciiLetterUpper) ? value : null;
    public static string Kind(string? type, string? sector)
    {
        var value = (type ?? "").ToUpperInvariant();
        return value switch
        {
            "CS" or "COMMON STOCK" or "PREFERRED STOCK" or "PREFERRED" => "Equity",
            "ETF" or "EXCHANGE TRADED FUND" => "ETF",
            "ETN" => "ETN", "ETC" => "ETC", "OPTION" => "Option", "FUTURE" => "Future",
            "BOND" or "CORPORATE BOND" or "GOVERNMENT BOND" => "Bond",
            "WARRANT" or "WAR" => "Warrant",
            _ => sector == "Equity" && value == "COMMON STOCK" ? "Equity" : "Unknown"
        };
    }
    public static string SafeSearch(string? value, string mode)
    {
        var q = CatalogRules.Required(value, 128);
        return mode switch
        {
            "isin" => CatalogRules.Isin(q),
            "ticker" when q.Length <= 32 && q.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '.' or '/') &&
                q.Split('/').All(part => part.Length > 0 && part is not ("." or "..")) => q.ToUpperInvariant(),
            "name" when q.Length >= 3 => q,
            _ => throw new ArgumentException("Invalid resolver search.")
        };
    }
    // Provider candidate: no synthetic official listing IDs and no inferred trade coverage.
    public static IReadOnlyList<ExplorerListing> ParseMapper(JsonElement value)
    {
        var isin = CatalogRules.Isin(Text(value, "isin", 12) ?? throw new ArgumentException("Missing resolver ISIN."));
        var resolved = value.TryGetProperty("resolved", out var r) ? r : default;
        var name = Text(resolved, "name", 256);
        var kind = Kind(Text(resolved, "security_type", 100), Text(resolved, "market_sector", 64));
        if (!value.TryGetProperty("tickers", out var tickers) || tickers.ValueKind != JsonValueKind.Array ||
            tickers.GetArrayLength() > 2000) throw new ArgumentException("Unexpected resolver ticker shape.");
        var rows = new List<ExplorerListing>();
        foreach (var ticker in tickers.EnumerateArray())
        {
            var venueText = Text(ticker, "operating_mic", 4) ?? Text(ticker, "mic", 4);
            var symbol = Text(ticker, "ticker", 64);
            var label = Text(ticker, "name", 256) ?? name;
            if (venueText is null || label is null || symbol is null) continue;
            var venue = Mic(venueText);
            var currency = Currency(Text(ticker, "currency", 3));
            var type = Kind(Text(ticker, "type", 100), null);
            rows.Add(new(venue, isin, null, label, symbol, type == "Unknown" ? kind : type,
                currency, "Unknown", "sparcero-resolver", null, DisplayName: name));
        }
        return rows.DistinctBy(x => (x.Venue, x.Isin, x.Symbol, x.Currency)).ToArray();
    }

    public static bool IsPng(byte[] bytes)
    {
        if (bytes.Length is < 33 or > 131072) return false;
        ReadOnlySpan<byte> signature = [137,80,78,71,13,10,26,10];
        if (!bytes.AsSpan(0,8).SequenceEqual(signature) ||
            !bytes.AsSpan(12,4).SequenceEqual("IHDR"u8) ||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8,4)) != 13)
            return false;
        var width = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4));
        var height = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));
        return width == height && width is 16 or 32 or 48 or 64;
    }
}
