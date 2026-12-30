using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using Xunit;

namespace QuantDesk.UnitTests.Arena;

public sealed class ArenaPvpOrderPolicyTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static ArenaMatch Fresh(ArenaMode mode = ArenaMode.PvP) => new(Guid.NewGuid(), Guid.NewGuid(), mode,
        new ArenaRules("order-review", 10000m, TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1)), T);
    private static ArenaMatch Ready()
    {
        var m = Fresh();
        foreach (var actor in new[] { ArenaCompetitor.Human(Guid.NewGuid()), ArenaCompetitor.Human(Guid.NewGuid()) })
        {
            m.Join(actor, T); m.AttachTradingAccount(actor.Id, Guid.NewGuid(), T); m.MarkReady(actor.Id, T);
        }
        return m;
    }
    [Fact]
    public void ResolvesOnlyOwnFundedAccountInCorrectSession()
    {
        var m = Ready();
        foreach (var p in m.Participants)
            Assert.Equal(p.TradingAccountId!.Value, ArenaPvpOrderPolicy.ResolveAccount(m, p.Competitor.Id, m.SessionId));
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.ResolveAccount(m, Guid.NewGuid(), m.SessionId));
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.ResolveAccount(m, m.Participants[0].Competitor.Id, Guid.NewGuid()));
    }
    [Fact]
    public void UnfundedOrNonPvpMatchCannotResolve()
    {
        var m = Fresh(); var actor = ArenaCompetitor.Human(Guid.NewGuid()); m.Join(actor, T);
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.ResolveAccount(m, actor.Id, m.SessionId));
        var bot = Fresh(ArenaMode.PvBot);
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.ResolveAccount(bot, actor.Id, bot.SessionId));
    }
    [Fact]
    public void RunningIntervalIsInclusiveStartExclusiveEnd()
    {
        var m = Ready(); m.BeginWarmup(T); m.BeginCountdown(T); m.Start(T.AddSeconds(1));
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.RequireOpen(m, T));
        ArenaPvpOrderPolicy.RequireOpen(m, m.StartedAtUtc!.Value);
        ArenaPvpOrderPolicy.RequireOpen(m, m.TradingEndsAtUtc!.Value.AddTicks(-1));
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.RequireOpen(m, m.TradingEndsAtUtc!.Value));
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.RequireOpen(m, T.ToOffset(TimeSpan.FromHours(1))));
    }
    [Fact]
    public void WarmupCountdownAndFinalizingRejectAdmission()
    {
        var m = Ready(); m.BeginWarmup(T);
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.RequireOpen(m, T));
        m.BeginCountdown(T);
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.RequireOpen(m, T));
        m.Start(T.AddSeconds(1)); m.BeginFinalization(m.TradingEndsAtUtc!.Value);
        Assert.Throws<InvalidOperationException>(() => ArenaPvpOrderPolicy.RequireOpen(m, m.TradingEndsAtUtc!.Value));
    }
}
