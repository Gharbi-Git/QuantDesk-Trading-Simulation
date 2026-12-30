using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Application;

// Internal port; not a player-facing authorization boundary.
public interface IArenaCreationStore
{
    Task<ArenaCreationRecord?> ReadAsync(Guid matchId, CancellationToken ct = default);
    // Return the persisted row for this ID, inserting the candidate if absent.
    // Concurrent calls must never replace an existing match.
    Task<ArenaCreationRecord> CreateOrReadAsync(ArenaMatch candidate, CancellationToken ct = default);
}

public sealed record ArenaCreationRecord(Guid MatchId, Guid SessionId, ArenaMode Mode,
    ArenaRules Rules, DateTimeOffset CreatedAtUtc, ArenaMatchState State, long Version);

public sealed class ArenaCreationConflictException() : InvalidOperationException("Match request ID already belongs to a different configuration.") { }

// Only trusted internal callers select a request ID, mode and reviewed rules version.
// No account allocation, trading registration, authorization or scheduling here.
public sealed class ArenaMatchCreationService
{
    private readonly IArenaCreationStore _store;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, ArenaRules> _rules = new(StringComparer.Ordinal);

    public ArenaMatchCreationService(IArenaCreationStore store, TimeProvider clock, IEnumerable<ArenaRules> rules)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(rules);
        _store = store;
        _clock = clock;
        foreach (var rule in rules)
        {
            ArgumentNullException.ThrowIfNull(rule);
            if (!_rules.TryAdd(rule.Version, rule)) throw new ArgumentException("Duplicate Arena ruleset version.", nameof(rules));
        }
        if (_rules.Count == 0) throw new ArgumentException("At least one reviewed ruleset is required.", nameof(rules));
    }

    public async Task<ArenaCreationRecord> CreateAsync(Guid requestId, ArenaMode mode, string rulesVersion, CancellationToken ct = default)
    {
        if (requestId == Guid.Empty) throw new ArgumentException("Request ID is required.", nameof(requestId));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (rulesVersion is null || !_rules.TryGetValue(rulesVersion, out var rules))
            throw new ArgumentException("Unknown Arena ruleset version.", nameof(rulesVersion));
        var existing = await _store.ReadAsync(requestId, ct);
        if (existing is not null) return Verify(existing, requestId, mode, rules);
        var now = _clock.GetUtcNow().ToUniversalTime();
        // Reject impossible schedules before creating a row. Actual start time will be
        // determined by the later lifecycle service, not by creation time.
        _ = now.Add(rules.WarmupDuration).Add(rules.CountdownDuration).Add(rules.TradingDuration);
        var candidate = new ArenaMatch(requestId, Guid.NewGuid(), mode, rules, now);
        return Verify(await _store.CreateOrReadAsync(candidate, ct), requestId, mode, rules);
    }

    private static ArenaCreationRecord Verify(ArenaCreationRecord result, Guid id, ArenaMode mode, ArenaRules rules)
    {
        if (result.MatchId != id || result.SessionId == Guid.Empty || result.Version < 0)
            throw new InvalidOperationException("Invalid persisted creation record.");
        var old = result.Rules;
        if (result.Mode != mode || old.Version != rules.Version || old.StartingCash != rules.StartingCash ||
            old.Currency != rules.Currency || old.WarmupDuration != rules.WarmupDuration ||
            old.CountdownDuration != rules.CountdownDuration || old.TradingDuration != rules.TradingDuration)
            throw new ArenaCreationConflictException();
        return result;
    }
}
