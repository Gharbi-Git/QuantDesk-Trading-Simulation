using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Api.MarketData;

public static class MarketDataArchiveResponse
{
    public static IResult Create(HttpContext http, TradeArchive archive, string status)
    {
        var manifest = archive.Index.Manifest;
        http.Response.Headers["X-QD-Market-Status"] = status;
        http.Response.Headers["X-QD-Market-Coverage"] = manifest.Coverage.ToString();
        http.Response.Headers["X-QD-Market-Provider"] = manifest.Provider;
        http.Response.Headers["X-QD-Market-Sha256"] = archive.Index.ZipSha256;
        // Kestrel requires ASCII response-header values by default. Keep
        // the exact Unicode attribution in the hash-checked manifest;
        // use a stable ASCII display equivalent for the transport header.
        http.Response.Headers["X-QD-Market-Attribution"] = manifest.Provider switch
        {
            "sparcero" => "Market data by Sparcero",
            "deutsche-boerse" => "Deutsche Boerse delayed market data",
            _ => "See archive manifest for attribution"
        };
        http.Response.Headers["X-QD-Market-Acquired-At"] = manifest.AcquiredAtUtc.ToString("O");
        return Results.File(archive.Bytes, "application/zip",
            $"{manifest.Day.Venue}-{manifest.Day.Isin}-{manifest.Day.Date:yyyy-MM-dd}.zip");
    }
}
