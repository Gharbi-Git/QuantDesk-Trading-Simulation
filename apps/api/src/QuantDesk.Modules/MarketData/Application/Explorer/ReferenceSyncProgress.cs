using System.Security.Cryptography;
using System.Text;

namespace QuantDesk.Modules.MarketData.Application.Explorer;

public sealed record ReferenceDiscovery(DateOnly SourceDate, DateTimeOffset? CheckedAtUtc);
public sealed record ReferenceProductWork(ExplorerProduct Product, int Failures);
public sealed record ReferenceProgress(int Total, int Imported, int Current, int NeverImported,
    int Pending, int Retrying, int Eligible);
public sealed record XetraSyncCheckpoint(DateOnly SourceDate, DateTimeOffset CheckedAtUtc);

public static class ReferenceSyncRules
{
    public static string Scope(MarketExplorerSettings settings) => settings.AllEquityOptionProducts
        ? "all-stock-options"
        : "selected-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
            string.Join(",", settings.EurexProductCodes.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal)))));

    // Capped exponential retry; a single unavailable product cannot block the queue.
    public static TimeSpan RetryDelay(int consecutiveFailures) =>
        TimeSpan.FromMinutes(Math.Min(60, Math.Pow(2, Math.Clamp(consecutiveFailures - 1, 0, 6))));
}
