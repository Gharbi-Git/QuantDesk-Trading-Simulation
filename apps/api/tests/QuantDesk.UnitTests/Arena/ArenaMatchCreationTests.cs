using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using Xunit;

namespace QuantDesk.UnitTests.Arena;

public sealed class ArenaMatchCreationTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static ArenaRules Rules(string version = "review-v1", decimal cash = 10000m) => new(version, cash,
        TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(10));
    private sealed class Clock(DateTimeOffset at) : TimeProvider { public override DateTimeOffset GetUtcNow() => at; }
    private sealed class Store : IArenaCreationStore
    {
        private readonly Dictionary<Guid, ArenaCreationRecord> _rows = new();
        public int Count => _rows.Count;
        public Task<ArenaCreationRecord?> ReadAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_rows.GetValueOrDefault(id));
        public Task<ArenaCreationRecord> CreateOrReadAsync(ArenaMatch m, CancellationToken ct = default)
        {
            if (!_rows.TryGetValue(m.Id, out var row))
            {
                row = new(m.Id, m.SessionId, m.Mode, m.Rules, m.CreatedAtUtc, m.State, 0);
                _rows.Add(m.Id, row);
            }
            return Task.FromResult(row);
        }
    }
    private static ArenaMatchCreationService Service(Store s, params ArenaRules[] rules) => new(s, new Clock(T), rules);

    [Theory]
    [InlineData(ArenaMode.PvP)]
    [InlineData(ArenaMode.PvBot)]
    [InlineData(ArenaMode.BotBot)]
    public async Task CreationUsesReviewedConfiguration(ArenaMode mode)
    {
        var store = new Store(); var rules = Rules(); var id = Guid.NewGuid();
        var result = await Service(store, rules).CreateAsync(id, mode, rules.Version);
        Assert.Equal(id, result.MatchId);
        Assert.NotEqual(Guid.Empty, result.SessionId);
        Assert.Equal(mode, result.Mode);
        Assert.Same(rules, result.Rules);
        Assert.Equal(T, result.CreatedAtUtc);
        Assert.Equal(ArenaMatchState.Waiting, result.State);
        Assert.Equal(0L, result.Version);
    }

    [Fact]
    public async Task RetryReusesOriginalSessionAcrossServiceInstances()
    {
        var store = new Store(); var id = Guid.NewGuid();
        var first = await Service(store, Rules()).CreateAsync(id, ArenaMode.PvP, "review-v1");
        var second = await new ArenaMatchCreationService(store, new Clock(T.AddHours(1)), new[] { Rules() }).CreateAsync(id, ArenaMode.PvP, "review-v1");
        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Equal(first.CreatedAtUtc, second.CreatedAtUtc);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task DifferentRequestsHaveDifferentSessions()
    {
        var store = new Store(); var service = Service(store, Rules());
        var a = await service.CreateAsync(Guid.NewGuid(), ArenaMode.PvP, "review-v1");
        var b = await service.CreateAsync(Guid.NewGuid(), ArenaMode.PvP, "review-v1");
        Assert.NotEqual(a.SessionId, b.SessionId);
        Assert.Equal(2, store.Count);
    }

    [Fact]
    public async Task ReuseWithChangedModeOrRulesIsRejected()
    {
        var store = new Store(); var service = Service(store, Rules(), Rules("review-v2")); var id = Guid.NewGuid();
        await service.CreateAsync(id, ArenaMode.PvP, "review-v1");
        await Assert.ThrowsAsync<ArenaCreationConflictException>(() => service.CreateAsync(id, ArenaMode.PvBot, "review-v1"));
        await Assert.ThrowsAsync<ArenaCreationConflictException>(() => service.CreateAsync(id, ArenaMode.PvP, "review-v2"));
        await Assert.ThrowsAsync<ArenaCreationConflictException>(() => Service(store, Rules(cash: 20000m)).CreateAsync(id, ArenaMode.PvP, "review-v1"));
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task InvalidRequestsDoNotCreateRows()
    {
        var store = new Store(); var service = Service(store, Rules());
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(Guid.Empty, ArenaMode.PvP, "review-v1"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.CreateAsync(Guid.NewGuid(), (ArenaMode)0, "review-v1"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(Guid.NewGuid(), ArenaMode.PvP, "unreviewed"));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void DuplicateOrEmptyCatalogRejected()
    {
        var store = new Store();
        Assert.Throws<ArgumentException>(() => Service(store));
        Assert.Throws<ArgumentException>(() => Service(store, Rules(), Rules(cash: 20000m)));
    }

    [Fact]
    public async Task ImpossibleScheduleRejectedBeforeWrite()
    {
        var store = new Store(); var rules = new ArenaRules("too-long", 100m, TimeSpan.MaxValue, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Service(store, rules).CreateAsync(Guid.NewGuid(), ArenaMode.PvP, rules.Version));
        Assert.Equal(0, store.Count);
    }
}
