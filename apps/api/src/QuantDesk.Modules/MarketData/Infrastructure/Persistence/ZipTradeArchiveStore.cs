using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Infrastructure.Persistence;

public sealed class ZipTradeArchiveStore : ITradeArchiveStore
{
    private readonly string _root;
    private readonly IArchiveIndex _index;
    private readonly MarketDataSettings _settings;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    public ZipTradeArchiveStore(MarketDataSettings settings, IArchiveIndex index)
    {
        _settings = settings; _root = Path.GetFullPath(settings.ArchiveRoot); _index = index;
    }
    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string Relative(TradeDay day, string sha) =>
        $"{day.Venue}/{day.Isin}/{day.Date:yyyy-MM}/{day.Date:yyyy-MM-dd}-{sha}.zip";
    private string PathFor(TradeDay d, string sha)
    {
        if (sha.Length != 64 || !sha.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw new InvalidDataException("Invalid ZIP digest.");
        return Path.Combine(_root, Relative(d, sha).Replace('/', Path.DirectorySeparatorChar));
    }
    public async Task<TradeArchive?> ReadAsync(TradeDay day, CancellationToken ct)
    {
        var record = await _index.ReadAsync(day, ct);
        if (record is null) return null;
        // DB metadata is not a path authority. Derive the only legal path from validated scope and digest.
        if (record.Manifest.Day != day || record.RelativePath != Relative(day, record.ZipSha256)) return null;
        var path = PathFor(day, record.ZipSha256);
        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
            if (fs.Length > (long)_settings.MaxResponseBytes * 3 + 1024 * 1024) return null;
            using var buffer = new MemoryStream();
            await fs.CopyToAsync(buffer, ct);
            var bytes = buffer.ToArray();
            if (Sha(bytes) != record.ZipSha256 || !Verify(bytes, record.Manifest, _settings.MaxResponseBytes * 3)) return null;
            return new(record, bytes);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (InvalidDataException) { return null; }
        catch (JsonException) { return null; }
    }
    public async Task<TradeArchive> PublishAsync(ProviderDay day, CancellationToken ct)
    {
        if (day.Trades.Count is < 1 || day.Trades.Count > _settings.MaxTrades) throw new InvalidDataException("Trade count outside archive limits.");
        if (TradeDay.Create(day.Day.Venue, day.Day.Isin, day.Day.Date) != day.Day ||
            day.Provider is not ("sparcero" or "deutsche-boerse") ||
            !Enum.IsDefined(day.Coverage) || day.Attribution.Length is < 1 or > 128 ||
            !ValidExcludedCount(day.Provider, day.ExcludedZeroQuantityRecordCount) ||
            !ValidExcludedCount(day.Provider, day.ExcludedSourcePretradeRecordCount) ||
            day.Trades.Any(t => t.Provider != day.Provider || t.OperatingVenue != day.Day.Venue || t.Isin != day.Day.Isin ||
                DateOnly.FromDateTime(t.EventTimeUtc.UtcDateTime) != day.Day.Date || t.ObservedAtUtc != day.AcquiredAtUtc ||
                t.EventTimeUtc > t.ObservedAtUtc || t.Price < 0 || t.Quantity <= 0))
            throw new InvalidDataException("Archive source, scope or observation mismatch.");
        using var lines = new MemoryStream();
        foreach (var row in day.Trades)
        {
            ct.ThrowIfCancellationRequested();
            var json = JsonSerializer.SerializeToUtf8Bytes(row, Json);
            if (lines.Length + json.Length + 1 > (long)_settings.MaxResponseBytes * 3) throw new InvalidDataException("Archive exceeds limit.");
            lines.Write(json); lines.WriteByte(10);
        }
        var data = lines.ToArray();
        var manifest = new TradeArchiveManifest(1, day.Day, day.Provider, day.Coverage, day.AcquiredAtUtc,
            day.Trades.Count, Sha(data), day.Attribution, day.ExcludedZeroQuantityRecordCount,
            day.ExcludedSourcePretradeRecordCount);
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            Write(zip, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
            Write(zip, "trades.jsonl", data);
        }
        var bytes = output.ToArray();
        var sha = Sha(bytes);
        if (!Verify(bytes, manifest, _settings.MaxResponseBytes * 3)) throw new InvalidDataException("Generated archive verification failed.");
        var index = new ArchiveIndex(Relative(day.Day, sha), sha, manifest);
        var path = PathFor(day.Day, sha);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await file.WriteAsync(bytes, ct); await file.FlushAsync(ct); file.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            // Same-directory rename atomically publishes a complete ZIP. Replacing only identical digest
            // paths also recovers a corrupt previous physical file. The DB pointer follows publication.
            File.Move(temp, path, true);
            await _index.WriteAsync(day.Day, index, ct);
            return new(index, bytes);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    private static bool ValidExcludedCount(string provider, int? excluded)
        => excluded is null || (provider == "deutsche-boerse" && excluded.Value >= 0);

    private static void Write(ZipArchive zip, string name, byte[] bytes)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open(); stream.Write(bytes);
    }
    public static bool Verify(byte[] bytes, TradeArchiveManifest expected, int maxData)
    {
        using var ms = new MemoryStream(bytes, false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        if (zip.Entries.Count != 2) return false;
        var m = zip.GetEntry("manifest.json"); var data = zip.GetEntry("trades.jsonl");
        if (m is null || data is null || m.Length > 65536 || data.Length > maxData || expected.SchemaVersion != 1 ||
            !ValidExcludedCount(expected.Provider, expected.ExcludedZeroQuantityRecordCount) ||
            !ValidExcludedCount(expected.Provider, expected.ExcludedSourcePretradeRecordCount)) return false;
        using var manifestStream = m.Open();
        if (JsonSerializer.Deserialize<TradeArchiveManifest>(manifestStream, Json) != expected) return false;
        using var ds = data.Open(); using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = ds.Read(chunk, 0, chunk.Length)) != 0)
        {
            if (buffer.Length + n > maxData) return false;
            buffer.Write(chunk, 0, n);
        }
        var contents = buffer.ToArray();
        return Sha(contents) == expected.TradesSha256 && contents.Count(b => b == 10) == expected.TradeCount;
    }
}
