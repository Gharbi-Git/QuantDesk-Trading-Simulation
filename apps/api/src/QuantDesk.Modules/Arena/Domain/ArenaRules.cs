namespace QuantDesk.Modules.Arena.Domain;

public enum ArenaMode { PvP = 1, PvBot = 2, BotBot = 3 }
public enum ArenaCompetitorKind { Human = 1, Bot = 2 }
public enum ArenaMatchState
{
    Waiting = 1, Ready = 2, Warmup = 3, Countdown = 4,
    Running = 5, Finalizing = 6, Completed = 7, Cancelled = 8
}

/// <summary>Immutable match configuration. The caller selects a reviewed ruleset;
/// this value object does not authenticate a ruleset or provision any money.</summary>
public sealed class ArenaRules
{
    public string Version { get; }
    public decimal StartingCash { get; }
    public string Currency => "USD";
    public TimeSpan WarmupDuration { get; }
    public TimeSpan CountdownDuration { get; }
    public TimeSpan TradingDuration { get; }

    public ArenaRules(string version, decimal startingCash, TimeSpan warmupDuration,
        TimeSpan countdownDuration, TimeSpan tradingDuration)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length > 128 || version.Trim() != version)
            throw new ArgumentException("A canonical ruleset version is required.", nameof(version));
        // Compatible with the existing M07 decimal(20,4) storage and cent-based funding.
        if (startingCash <= 0m || startingCash > 9999999999999999.99m || decimal.Round(startingCash, 2) != startingCash)
            throw new ArgumentOutOfRangeException(nameof(startingCash));
        if (warmupDuration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(warmupDuration));
        if (countdownDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(countdownDuration));
        if (tradingDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(tradingDuration));
        Version = version;
        StartingCash = startingCash;
        WarmupDuration = warmupDuration;
        CountdownDuration = countdownDuration;
        TradingDuration = tradingDuration;
    }
}
