using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;

internal static class ArenaCreationSmoke
{
    public static async Task RunAsync(string connectionString)
    {
        var repo = new ArenaMatchRepository(connectionString);
        var store = new ArenaCreationStore(repo);
        var rules = new ArenaRules("creation-smoke-v1", 10000m, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(10));
        var service = new ArenaMatchCreationService(store, TimeProvider.System, new[] { rules });
        var id = Guid.NewGuid();
        var created = await service.CreateAsync(id, ArenaMode.PvBot, rules.Version);
        var retry = await new ArenaMatchCreationService(new ArenaCreationStore(new ArenaMatchRepository(connectionString)), TimeProvider.System, new[] { rules }).CreateAsync(id, ArenaMode.PvBot, rules.Version);
        Require(created == (retry with { Rules = created.Rules }) && retry.Rules.Version == rules.Version && retry.Rules.StartingCash == rules.StartingCash && retry.Rules.WarmupDuration == rules.WarmupDuration && retry.Rules.CountdownDuration == rules.CountdownDuration && retry.Rules.TradingDuration == rules.TradingDuration, "Creation replay changed persisted data.");
        var snapshot = await repo.ReadAsync(id) ?? throw new InvalidOperationException("Missing created match.");
        Require(snapshot.Match.Participants.Count == 0 && snapshot.Match.TradingEndsAtUtc is null && snapshot.Version == 0, "Creation must not start trading or fund accounts.");
        try { await service.CreateAsync(id, ArenaMode.BotBot, rules.Version); throw new Exception("Expected creation conflict."); }
        catch (ArenaCreationConflictException) { }
        // Force two independent candidate inserts with the same request ID, so this
        // exercises the database primary-key race even if a service read is fast.
        var raceId = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var a = new ArenaMatch(raceId, Guid.NewGuid(), ArenaMode.PvP, rules, now);
        var b = new ArenaMatch(raceId, Guid.NewGuid(), ArenaMode.PvP, rules, now);
        var other = new ArenaCreationStore(new ArenaMatchRepository(connectionString));
        var outcomes = await Task.WhenAll(store.CreateOrReadAsync(a), other.CreateOrReadAsync(b));
        Require(outcomes.All(x => x.MatchId == raceId && x.SessionId == outcomes[0].SessionId && x.Version == 0), "Concurrent create did not return one winner.");
        var persisted = await service.CreateAsync(raceId, ArenaMode.PvP, rules.Version);
        Require(persisted.SessionId == outcomes[0].SessionId, "Persisted creation winner differs.");
        Console.WriteLine("PASS: reviewed configuration, stable creation retry, conflicting reuse, concurrent create-or-read and no trading activation");
        Console.WriteLine("M13 ARENA MATCH CREATION SMOKE PASSED");
    }
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
}
