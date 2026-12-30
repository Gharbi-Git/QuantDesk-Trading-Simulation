using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.VisualBasic.FileIO;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Catalog;

// Import only operator-supplied bytes. No arbitrary URL fetching or guessed Eurex GraphQL schema.
public static class CatalogImportParser
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 16, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static void CheckSize(byte[] bytes, MarketCatalogSettings settings)
    {
        if (bytes.Length == 0 || bytes.Length > settings.MaxImportBytes)
            throw new ArgumentException("Catalog import is empty or exceeds the byte limit.");
    }
    private static void CheckAsOf(DateOnly date, DateOnly today)
    {
        if (date < new DateOnly(2000, 1, 1) || date > today)
            throw new ArgumentException("Invalid source observation date.");
    }
    private static T ReadJson<T>(byte[] bytes) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new ArgumentException("Empty JSON import."); }
        catch (JsonException ex) { throw new ArgumentException("Invalid normalized JSON import.", ex); }
    }

    public static CatalogImportBatch Xetra(byte[] bytes, DateOnly today, MarketCatalogSettings settings)
    {
        CheckSize(bytes, settings);
        try
        {
            using var parser = new TextFieldParser(new StringReader(Utf8.GetString(bytes).TrimStart('\uFEFF')));
            parser.SetDelimiters(";");
            parser.HasFieldsEnclosedInQuotes = true;
            parser.TrimWhiteSpace = true;
            string[] Read() => parser.ReadFields() ?? throw new ArgumentException("Incomplete Xetra CSV.");
            string HeaderLine(string prefix)
            {
                var fields = Read();
                if (fields.Length == 0 || !fields[0].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Invalid Xetra CSV preamble.");
                // The live T7 export uses "Market:;XETR" and
                // "Date Last Update:;29.12.2026". Also accept the inline layout.
                // Require exactly one unambiguous value; tolerate only empty padding.
                var inline = fields[0][prefix.Length..].Trim();
                if (inline.Length > 0 && fields.Skip(1).All(string.IsNullOrWhiteSpace))
                    return inline;
                if (inline.Length == 0 && fields.Length >= 2 &&
                    !string.IsNullOrWhiteSpace(fields[1]) && fields.Skip(2).All(string.IsNullOrWhiteSpace))
                    return fields[1].Trim();
                throw new ArgumentException("Invalid Xetra CSV preamble.");
            }
            if (!HeaderLine("Market:").Equals("XETR", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Not a Xetra reference file.");
            if (!DateOnly.TryParseExact(HeaderLine("Date Last Update:"), ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var asOf))
                throw new ArgumentException("Invalid Xetra source date.");
            CheckAsOf(asOf, today);
            var header = Read();
            var required = new[] { "Product Status", "Instrument Status", "Instrument", "ISIN", "Instrument ID",
                "Mnemonic", "MIC Code", "Instrument Type", "Currency", "Product ID" };
            var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in required)
            {
                var matches = Enumerable.Range(0, header.Length)
                    .Where(i => header[i].Trim().Equals(field, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1) throw new ArgumentException("Missing or ambiguous required Xetra column.");
                positions[field] = matches[0];
            }
            var rows = new List<ReferenceInput>();
            while (!parser.EndOfData)
            {
                if (rows.Count >= settings.MaxImportRows) throw new ArgumentException("Catalog row limit exceeded.");
                var values = Read();
                string Field(string name) => positions[name] < values.Length ? values[positions[name]]
                    : throw new ArgumentException("Truncated Xetra reference row.");
                var mic = Field("MIC Code").ToUpperInvariant();
                if (mic is not ("XETR" or "XETA" or "XETB")) throw new ArgumentException("Unexpected Xetra MIC.");
                var kind = Field("Instrument Type").ToUpperInvariant() switch
                {
                    "CS" => "Equity", "ETF" => "ETF", "ETN" => "ETN", "ETC" => "ETC", "BOND" => "Bond",
                    "FUN" => "Fund", "WAR" => "Warrant", "SR" => "SubscriptionRight", "OTHER" => "Other", _ => "Unknown"
                };
                var productStatus = Field("Product Status").ToUpperInvariant();
                var instrumentStatus = Field("Instrument Status").ToUpperInvariant();
                var status = productStatus == "ACTIVE" && instrumentStatus == "ACTIVE" ? "Active"
                    : productStatus == "PUBLISHED" || instrumentStatus == "PENDINGDELETION" ? "Inactive" : "Unknown";
                rows.Add(CatalogRules.Normalize(new("XETR", Field("ISIN"), Field("Instrument ID"), Field("Instrument"),
                    Field("Mnemonic"), kind, Field("Currency"), status, Field("Product ID"))));
            }
            return new("xetra-csv-upload", asOf, "Xetra T7 All tradable instruments (operator-uploaded)",
                Hash(bytes), Deduplicate(rows), []);
        }
        catch (MalformedLineException ex) { throw new ArgumentException("Malformed Xetra CSV.", ex); }
        catch (DecoderFallbackException ex) { throw new ArgumentException("Xetra CSV must use UTF-8.", ex); }
    }

    public static CatalogImportBatch Eurex(byte[] bytes, DateOnly today, MarketCatalogSettings settings)
    {
        CheckSize(bytes, settings);
        var input = ReadJson<ReferenceImportInput>(bytes);
        CheckAsOf(input.SourceAsOf, today);
        if (input.Instruments is null || input.Instruments.Length == 0 || input.Instruments.Length > settings.MaxImportRows)
            throw new ArgumentException("Invalid normalized contract count.");
        var rows = input.Instruments.Select(CatalogRules.Normalize).ToArray();
        if (rows.Any(r => r.Venue != "XEUR" || r.Kind is not ("Option" or "Future")))
            throw new ArgumentException("Eurex import requires exact XEUR options/futures, not products.");
        return new("eurex-contract-upload", input.SourceAsOf, CatalogRules.Required(input.SourceReference, 512),
            Hash(bytes), Deduplicate(rows), []);
    }

    public static CatalogImportBatch Calendar(byte[] bytes, DateOnly today, MarketCatalogSettings settings)
    {
        CheckSize(bytes, settings);
        var input = ReadJson<CalendarImportInput>(bytes);
        CheckAsOf(input.SourceAsOf, today);
        if (input.Days is null || input.Days.Length == 0 || input.Days.Length > Math.Min(3660, settings.MaxImportRows))
            throw new ArgumentException("Invalid calendar row count.");
        var rows = new Dictionary<(string, DateOnly), CalendarInput>();
        foreach (var day in input.Days)
        {
            if (day is null || day.Date < new DateOnly(2000, 1, 1) || day.Date > today.AddYears(5))
                throw new ArgumentException("Invalid calendar date.");
            var normalized = day with { Venue = CatalogRules.Venue(day.Venue), Status = CatalogRules.CalendarStatus(day.Status),
                Reason = CatalogRules.Optional(day.Reason, 256) };
            var key = (normalized.Venue, normalized.Date);
            if (rows.TryGetValue(key, out var existing) && existing != normalized)
                throw new ArgumentException("Conflicting calendar dates.");
            rows[key] = normalized;
        }
        return new("calendar-upload", input.SourceAsOf, CatalogRules.Required(input.SourceReference, 512),
            Hash(bytes), [], rows.Values.OrderBy(d => d.Venue).ThenBy(d => d.Date).ToArray());
    }

    private static IReadOnlyList<ReferenceInput> Deduplicate(IEnumerable<ReferenceInput> rows)
    {
        var map = new Dictionary<(string, string, string), ReferenceInput>();
        foreach (var row in rows)
        {
            var key = (row.Venue, row.Isin, row.ListingId);
            if (map.TryGetValue(key, out var existing) && existing != row)
                throw new ArgumentException("Conflicting reference listing identity.");
            map[key] = row;
        }
        if (map.Count == 0) throw new ArgumentException("Empty reference file.");
        return map.Values.OrderBy(r => r.Venue, StringComparer.Ordinal).ThenBy(r => r.Isin, StringComparer.Ordinal)
            .ThenBy(r => r.ListingId, StringComparer.Ordinal).ToArray();
    }
}
