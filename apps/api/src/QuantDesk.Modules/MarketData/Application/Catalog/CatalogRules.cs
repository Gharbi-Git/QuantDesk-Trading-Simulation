using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Catalog;

public static class CatalogRules
{
    private static readonly string[] Kinds = ["Equity", "ETF", "ETN", "ETC", "Bond", "Fund", "Warrant",
        "SubscriptionRight", "Option", "Future", "Other", "Unknown"];
    private static readonly string[] ListingStatuses = ["Active", "Inactive", "Unknown"];

    public static string Venue(string value)
    {
        var v = Required(value, 4).ToUpperInvariant();
        if (v is not ("XETR" or "XEUR")) throw new ArgumentException("Unsupported venue.");
        return v;
    }

    public static string Isin(string value) => TradeDay.Create("XETR", Required(value, 12), new(2000, 1, 1)).Isin;
    public static string Required(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Required catalog field missing.");
        var clean = value.Trim();
        if (clean.Length > max || clean.Any(char.IsControl)) throw new ArgumentException("Invalid catalog text.");
        return clean;
    }
    public static string? Optional(string? value, int max)
        => string.IsNullOrWhiteSpace(value) ? null : Required(value, max);
    private static string Choice(string? value, string[] choices)
        => choices.FirstOrDefault(c => c.Equals(Required(value, 32), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("Unknown catalog classification.");
    public static string Kind(string value) => Choice(value, Kinds);
    public static string Status(string value) => Choice(value, ListingStatuses);
    public static string CalendarStatus(string value) => Choice(value, ["Open", "Closed", "Unknown"]);

    public static ReferenceInput Normalize(ReferenceInput row)
    {
        if (row is null) throw new ArgumentException("Null reference row.");
        var venue = Venue(row.Venue);
        var isin = Isin(row.Isin);
        var currency = Required(row.Currency, 3).ToUpperInvariant();
        if (currency.Length != 3 || currency.Any(c => c is < 'A' or > 'Z'))
            throw new ArgumentException("Invalid currency.");
        var kind = Kind(row.Kind);
        var right = row.OptionRight is null ? null : Choice(row.OptionRight, ["Call", "Put"]);
        var product = Optional(row.ProductCode, 64)?.ToUpperInvariant();
        var underlying = row.UnderlyingIsin is null ? null : Isin(row.UnderlyingIsin);
        if (kind == "Option" && (venue != "XEUR" || row.Expiry is null || row.Strike is null or < 0 ||
            right is null || product is null))
            throw new ArgumentException("An option requires exact XEUR contract identity, product, expiry, strike and right.");
        if (kind != "Option" && (right is not null || row.Strike is not null))
            throw new ArgumentException("Option details on a non-option.");
        if (kind == "Future" && (venue != "XEUR" || row.Expiry is null || product is null))
            throw new ArgumentException("A future requires exact XEUR product and maturity.");
        if (row.ContractMultiplier is <= 0 || row.Strike is > 1_000_000_000_000m ||
            row.ContractMultiplier is > 1_000_000_000_000m)
            throw new ArgumentException("Invalid contract specification.");
        return row with { Venue = venue, Isin = isin, ListingId = Required(row.ListingId, 128),
            Name = Required(row.Name, 256), Symbol = Optional(row.Symbol, 64), Kind = kind,
            Currency = currency, Status = Status(row.Status), ProductCode = product,
            UnderlyingIsin = underlying, OptionRight = right };
    }

    public static CatalogSearch Search(string? q, string? venue, string? kind, string? status,
        string? underlyingIsin, string? productCode, DateOnly? expiry, int offset, int limit)
    {
        Page(offset, limit);
        return new(Optional(q, 128), venue is null ? null : Venue(venue), kind is null ? null : Kind(kind),
            status is null ? null : Status(status), underlyingIsin is null ? null : Isin(underlyingIsin),
            Optional(productCode, 64)?.ToUpperInvariant(), expiry, offset, limit);
    }
    public static void Page(int offset, int limit)
    {
        if (offset is < 0 or > 100_000 || limit is < 1 or > 100)
            throw new ArgumentException("Invalid page bounds.");
    }
    public static void Range(DateOnly from, DateOnly to)
    {
        if (to < from || to.DayNumber - from.DayNumber > 365)
            throw new ArgumentException("Catalog range must contain 1 to 366 calendar dates.");
    }
}
