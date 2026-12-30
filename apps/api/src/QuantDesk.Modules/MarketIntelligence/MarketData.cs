using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace QuantDesk.Modules.MarketIntelligence;

// Public informational observations only. Never feed these into the trading ledger.
public sealed record DailyBar(DateOnly Date, decimal? Open, decimal? High, decimal? Low, decimal Close, decimal? Volume) { public DateTimeOffset? TimeUtc { get; init; } }
public sealed record InstrumentSeries(string Exchange, string Symbol, string Name, string Region, string Kind,
    string Currency, string? Sector, string Source, string SourceUrl, string PriceBasis, DailyBar[] Bars) { public string Interval { get; init; } = "1d"; }
public sealed record MarketArticle(string Title, string Url, string Publisher, string Region, string? Language,
    DateTimeOffset Timestamp, string TimeKind, string Source);
public sealed record ListedOption(string Exchange, string Underlying, string Contract, string Region, string Currency,
    DateOnly Date, DateOnly Expiry, string Right, decimal Strike, decimal? Bid, decimal? Ask, decimal? Last,
    decimal? Volume, decimal? OpenInterest, decimal? ImpliedVolatility, decimal? Delta, decimal? Gamma,
    decimal? Theta, decimal? Vega, decimal? Rho, string Source, string SourceUrl);
public sealed record MarketSnapshot(InstrumentSeries[] Series, MarketArticle[] News, ListedOption[] Options)
{
    public FundamentalReport[] Fundamentals { get; init; } = [];
    public static MarketSnapshot Empty => new([], [], []);
}

public static class MarketData
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly string[] Kinds = ["Equity", "Index", "ETF", "FX", "Commodity", "Bond", "Crypto", "Future"];
    public static bool IsWebUrl(string? value) => value is { Length: <= 2048 } &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http") &&
        string.IsNullOrEmpty(uri.UserInfo) && !string.IsNullOrEmpty(uri.Host);
    static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;
    static bool Region(string? value) => value is "Tunisia" or "Worldwide";
    static bool Currency(string? value) => value is { Length: 3 } && value.All(c => c is >= 'A' and <= 'Z');
    static bool Nonnegative(decimal? value) => value is null or >= 0;
    static void Require(bool valid) { if (!valid) throw new FormatException("Invalid market data observation."); }
    public static MarketSnapshot Validate(MarketSnapshot snapshot, DateOnly today)
    {
        Require(snapshot.Series is { Length: <= 500 } && snapshot.News is { Length: <= 500 } && snapshot.Options is { Length: <= 10000 });
        foreach (var s in snapshot.Series!)
        {
            Require(s != null && Text(s.Exchange, 32) && Text(s.Symbol, 64) && Text(s.Name, 160) &&
                Region(s.Region) && Kinds.Contains(s.Kind) && Currency(s.Currency) && Text(s.Source, 120) && IsWebUrl(s.SourceUrl) &&
                s.PriceBasis is "Unadjusted" or "Adjusted" or "Provider reported" && s.Bars is { Length: > 0 and <= 500 } &&
                (s.Sector == null || Text(s.Sector, 80)));
            Require(s!.Interval is "1d" or "1h");
            Require(s.Bars.All(b=>b is not null));
            Require(s.Bars.Select(b => (b.Date,b.TimeUtc)).Distinct().Count() == s.Bars.Length);
            Require(s.Bars.All(b => s.Interval == "1d" ? b.TimeUtc is null : s.Kind == "Crypto" && b.TimeUtc is { } t && t.Offset == TimeSpan.Zero && t.Minute == 0 && t.Second == 0 && t == t.AddTicks(-(t.Ticks % TimeSpan.TicksPerHour)) && DateOnly.FromDateTime(t.UtcDateTime) == b.Date && t.AddHours(1) <= DateTimeOffset.UtcNow));
            foreach (var b in s.Bars)
                Require(b != null && b.Date <= today && b.Date >= new DateOnly(1900, 1, 1) && b.Close > 0 && Nonnegative(b.Volume) &&
                    ((b.Open is { } o && b.High is { } h && b.Low is { } l && o > 0 && l > 0 && h >= Math.Max(o,b.Close) && l <= Math.Min(o,b.Close)) ||
                    (s.Exchange == "BVMT" && s.Kind == "Index" && s.Interval == "1d" && b.Open is null && b.High is null && b.Low is null)));
        }
        Require(snapshot.Series!.Select(s => (s.Exchange, s.Symbol, s.Kind, s.Currency)).Distinct().Count() == snapshot.Series!.Length);
        foreach (var n in snapshot.News!)
            Require(n != null && Text(n.Title, 500) && IsWebUrl(n.Url) && Text(n.Publisher, 160) && Region(n.Region) &&
                Text(n.Source, 120) && n.Timestamp > DateTimeOffset.UnixEpoch && DateOnly.FromDateTime(n.Timestamp.UtcDateTime) <= today &&
                n.TimeKind is "Published" or "Indexed" && (n.Language == null || Text(n.Language, 40)));
        foreach (var o in snapshot.Options!)
            Require(o != null && Text(o.Exchange, 32) && Text(o.Underlying, 64) && Text(o.Contract, 128) && Region(o.Region) && Currency(o.Currency) &&
                o.Date <= today && o.Date >= new DateOnly(1900, 1, 1) && o.Expiry >= o.Date && o.Right is "Call" or "Put" && o.Strike > 0 &&
                Nonnegative(o.Bid) && Nonnegative(o.Ask) && Nonnegative(o.Last) && Nonnegative(o.Volume) && Nonnegative(o.OpenInterest) &&
                Nonnegative(o.ImpliedVolatility) && Text(o.Source, 120) && IsWebUrl(o.SourceUrl));
        Require(snapshot.Options!.Select(o => (o.Exchange, o.Contract, o.Date)).Distinct().Count() == snapshot.Options!.Length);
        return new(snapshot.Series!.Select(s => s with { Bars = s.Bars.OrderBy(b => b.Date).ThenBy(b=>b.TimeUtc).ToArray() }).ToArray(),
            snapshot.News!.OrderByDescending(n => n.Timestamp).ToArray(), snapshot.Options!) { Fundamentals = MarketResearchData.ValidateReports(snapshot.Fundamentals, today) };
    }

    public static string String(JsonElement e, string key) => e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
    public static decimal? Number(JsonElement e, string key)
    {
        if (!e.TryGetProperty(key, out var p)) return null;
        return decimal.TryParse(p.ValueKind == JsonValueKind.String ? p.GetString() : p.GetRawText(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var value) ? value : null;
    }
    static decimal RequiredNumber(JsonElement e, string key) => Number(e, key) ?? throw new FormatException("Missing market number.");
    static DateOnly Date(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static MarketSnapshot ParseDaily(JsonElement root, string exchange, string symbol, string name, string currency, string kind, string expectedSeries)
    {
        var series = root.GetProperty(expectedSeries);
        var bars = series.EnumerateObject().Select(x => new DailyBar(Date(x.Name), RequiredNumber(x.Value, "1. open"),
            RequiredNumber(x.Value, "2. high"), RequiredNumber(x.Value, "3. low"), RequiredNumber(x.Value, "4. close"), Number(x.Value, "5. volume")))
            .OrderByDescending(b => b.Date).Take(100).ToArray();
        return new([new(exchange, symbol, name, "Worldwide", kind, currency, null, "Alpha Vantage", "https://www.alphavantage.co/", "Unadjusted", bars)], [], []);
    }
    public static MarketSnapshot ParseGdelt(JsonElement root, string region)
    {
        var news = new List<MarketArticle>();
        foreach (var e in root.GetProperty("articles").EnumerateArray())
        {
            var title = String(e, "title"); var url = String(e, "url"); var publisher = String(e, "domain");
            if (!Text(title, 500) || !IsWebUrl(url) || !Text(publisher, 160) || !DateTimeOffset.TryParseExact(String(e, "seendate"),
                "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)) continue;
            var language = String(e, "language");
            news.Add(new(title, url, publisher, region, Text(language, 40) ? language : null, date, "Indexed", "GDELT"));
        }
        return new([], news.DistinctBy(n => n.Url).Take(100).ToArray(), []);
    }
    public static MarketSnapshot ParseMarketaux(JsonElement root, string region)
    {
        var news = new List<MarketArticle>();
        foreach (var e in root.GetProperty("data").EnumerateArray())
        {
            var title = String(e, "title"); var url = String(e, "url"); var publisher = String(e, "source");
            if (!Text(title, 500) || !IsWebUrl(url) || !Text(publisher, 160) || !DateTimeOffset.TryParse(String(e, "published_at"),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)) continue;
            var language = String(e, "language");
            news.Add(new(title, url, publisher, region, Text(language, 40) ? language : null, date, "Published", "Marketaux"));
        }
        return new([], news.DistinctBy(n => n.Url).Take(100).ToArray(), []);
    }
    // RSS / Atom: only public headlines and links, never embedded HTML or undated items.
    public static MarketSnapshot ParseInstitutionalNews(Stream stream, string publisher)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000 });
        var doc = XDocument.Load(reader);
        if (doc.Root?.Name.LocalName is not ("rss" or "feed" or "RDF")) throw new FormatException("Invalid news feed.");
        var items = new List<MarketArticle>();
        foreach (var entry in doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry").Take(200))
        {
            string Value(params string[] names) => entry.Elements().FirstOrDefault(e => names.Contains(e.Name.LocalName))?.Value.Trim() ?? "";
            var title = Value("title");
            var link = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "link" && ((string?)e.Attribute("rel") is null or "alternate"));
            var url = (string?)link?.Attribute("href") ?? link?.Value.Trim() ?? "";
            var dateText = Value("pubDate", "published", "date");
            if (!Text(title, 500) || !IsWebUrl(url) || !DateTimeOffset.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)) continue;
            items.Add(new(title, url, publisher, "Worldwide", "English", date, "Published", publisher + " RSS"));
        }
        return new([], items.DistinctBy(n => n.Url).Take(100).ToArray(), []);
    }

    public static MarketSnapshot ParseOptions(JsonElement root, string underlying)
    {
        var result = new List<ListedOption>();
        foreach (var e in root.GetProperty("data").EnumerateArray())
        {
            var right = String(e, "type").ToLowerInvariant() switch { "call" => "Call", "put" => "Put", _ => throw new FormatException("Invalid right.") };
            if (!string.Equals(String(e, "symbol"), underlying, StringComparison.OrdinalIgnoreCase)) throw new FormatException("Unexpected underlying.");
            result.Add(new("US-OPTIONS", underlying, String(e, "contractID"), "Worldwide", "USD", Date(String(e, "date")),
                Date(String(e, "expiration")), right, RequiredNumber(e, "strike"), Number(e, "bid"), Number(e, "ask"), Number(e, "last"),
                Number(e, "volume"), Number(e, "open_interest"), Number(e, "implied_volatility"), Number(e, "delta"), Number(e, "gamma"),
                Number(e, "theta"), Number(e, "vega"), Number(e, "rho"), "Alpha Vantage", "https://www.alphavantage.co/"));
        }
        return new([], [], result.ToArray());
    }
}
