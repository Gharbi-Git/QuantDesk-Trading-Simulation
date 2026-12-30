using System.Text;
using System.Text.Json;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Datasets;

public static class MarketReplay
{
    public static ReplayPage Page(DatasetPayload payload, int offset, int limit, CancellationToken ct)
    {
        if (offset < 0 || offset > payload.Descriptor.Manifest.TradeCount || limit is < 1 or > 1000)
            throw new ArgumentException("Invalid replay page.");
        var result = new List<ReplayEvent>(limit); DateTimeOffset? first = null; var index = 0;
        foreach (var trade in Rows(payload, ct))
        {
            first ??= trade.EventTimeUtc;
            if (index >= offset && result.Count < limit)
                result.Add(new(index, trade, (trade.EventTimeUtc - first.Value).Ticks));
            index++;
        }
        var next = offset + result.Count;
        return new(payload.Descriptor.DatasetId, payload.Descriptor.DatasetVersion, offset, next,
            next < index, index, result);
    }

    // UTC-aligned trade-only bars: no interpolation, no bid/ask inference, no mixing currencies.
    public static IReadOnlyList<TradeBar> Bars(DatasetPayload payload, int seconds, int limit, CancellationToken ct)
    {
        if (seconds is not (60 or 300 or 900 or 3600 or 86400) || limit is < 1 or > 1000)
            throw new ArgumentException("Invalid bar interval or limit.");
        var bars = new Dictionary<(long, string), TradeBar>();
        foreach (var trade in Rows(payload, ct))
        {
            var epoch = trade.EventTimeUtc.ToUnixTimeSeconds(); var bucket = epoch - epoch % seconds;
            var key = (bucket, trade.Currency);
            if (bars.TryGetValue(key, out var old))
                bars[key] = old with { High = Math.Max(old.High, trade.Price), Low = Math.Min(old.Low, trade.Price),
                    Close = trade.Price, Volume = old.Volume + trade.Quantity, TradeCount = old.TradeCount + 1 };
            else
            {
                if (bars.Count >= limit) throw new DatasetFailure("BAR_LIMIT_EXCEEDED", 413);
                bars[key] = new(DateTimeOffset.FromUnixTimeSeconds(bucket), trade.Currency, trade.Price,
                    trade.Price, trade.Price, trade.Price, trade.Quantity, 1);
            }
        }
        return bars.Values.OrderBy(x => x.StartUtc).ThenBy(x => x.Currency, StringComparer.Ordinal).ToArray();
    }

    private static IEnumerable<MarketTrade> Rows(DatasetPayload payload, CancellationToken ct)
    {
        DatasetIdentity.ValidatePayload(payload);
        using var lines = new StreamReader(new MemoryStream(payload.Events, false), new UTF8Encoding(false, true));
        var count = 0; DateTimeOffset? previous = null;
        while (lines.ReadLine() is { } line)
        {
            ct.ThrowIfCancellationRequested();
            var trade = JsonSerializer.Deserialize<MarketTrade>(line, DatasetIdentity.Json) ??
                throw new DatasetFailure("DATASET_INTEGRITY_FAILED", 503);
            if (previous is { } p && trade.EventTimeUtc < p) throw new DatasetFailure("DATASET_INTEGRITY_FAILED", 503);
            previous = trade.EventTimeUtc;
            count++;
            yield return trade;
        }
        if (count != payload.Descriptor.Manifest.TradeCount) throw new DatasetFailure("DATASET_INTEGRITY_FAILED", 503);
    }
}
