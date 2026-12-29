using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Application.Abstractions;

public interface ITradeDayProvider
{
    string Name { get; }
    bool Supports(TradeDay day, DateTimeOffset now);
    Task<ProviderDay> FetchAsync(TradeDay day, CancellationToken ct);
}

public interface ITradeArchiveStore
{
    Task<TradeArchive?> ReadAsync(TradeDay day, CancellationToken ct);
    Task<TradeArchive> PublishAsync(ProviderDay day, CancellationToken ct);
}

public interface IArchiveIndex
{
    Task<ArchiveIndex?> ReadAsync(TradeDay day, CancellationToken ct);
    Task WriteAsync(TradeDay day, ArchiveIndex index, CancellationToken ct);
}

public interface IMarketTradeReader
{
    Task<DayAcquisition> GetOrAcquireAsync(TradeDay day, CancellationToken ct);
    Task<TradeArchive?> ReadAsync(TradeDay day, CancellationToken ct);
    Task<IReadOnlyList<DaySummary>> BackfillAsync(string venue, string isin, DateOnly from, DateOnly to, CancellationToken ct);
}

public sealed class ProviderFailure(string code, bool transient = false, TimeSpan? retryAfter = null)
    : Exception(code)
{
    public string Code { get; } = code;
    public bool Transient { get; } = transient;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
