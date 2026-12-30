using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using Xunit;

namespace QuantDesk.UnitTests.Arena;

public sealed class ArenaPvpReadinessPolicyTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static ArenaMatch Fresh() => new(Guid.NewGuid(), Guid.NewGuid(), ArenaMode.PvP,
        new ArenaRules("review-v1", 10000m, TimeSpan.Zero, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(10)), T);

    [Fact]
    public void WaitingDeadlineIsExclusive()
    {
        var m = Fresh(); var deadline = T + ArenaPvpReadinessPolicy.ConfirmationWindow;
        Assert.False(ArenaPvpReadinessPolicy.IsExpired(m, deadline.AddTicks(-1)));
        Assert.True(ArenaPvpReadinessPolicy.IsExpired(m, deadline));
        Assert.True(ArenaPvpReadinessPolicy.IsExpired(m, deadline.AddTicks(1)));
    }

    [Fact]
    public void RejectsRegressedOrNonUtcClock()
    {
        var m = Fresh();
        Assert.Throws<InvalidOperationException>(() => ArenaPvpReadinessPolicy.IsExpired(m, T.AddTicks(-1)));
        Assert.Throws<InvalidOperationException>(() => ArenaPvpReadinessPolicy.IsExpired(m, T.ToOffset(TimeSpan.FromHours(1))));
    }

    [Fact]
    public void ConsentDeadlineDoesNotShortenWarmupOrCountdown()
    {
        var m = Fresh();
        foreach (var actor in new[] { ArenaCompetitor.Human(Guid.NewGuid()), ArenaCompetitor.Human(Guid.NewGuid()) })
        {
            m.Join(actor, T); m.AttachTradingAccount(actor.Id, Guid.NewGuid(), T); m.MarkReady(actor.Id, T);
        }
        m.BeginWarmup(T);
        var late = T + ArenaPvpReadinessPolicy.ConfirmationWindow;
        Assert.False(ArenaPvpReadinessPolicy.IsExpired(m, late));
        m.BeginCountdown(late);
        Assert.False(ArenaPvpReadinessPolicy.IsExpired(m, late + m.Rules.CountdownDuration));
    }

    [Fact]
    public void CancelledMatchCannotBeReopenedByExpiryPolicy()
    {
        var m = Fresh(); m.CancelBeforeStart(T);
        Assert.False(ArenaPvpReadinessPolicy.IsExpired(m, T + ArenaPvpReadinessPolicy.ConfirmationWindow));
        Assert.Throws<InvalidOperationException>(() => m.BeginWarmup(T + ArenaPvpReadinessPolicy.ConfirmationWindow));
    }
}
