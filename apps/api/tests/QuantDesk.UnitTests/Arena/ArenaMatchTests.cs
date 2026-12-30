using QuantDesk.Modules.Arena.Domain;
using Xunit;

namespace QuantDesk.UnitTests.Arena;

public sealed class ArenaMatchTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Warmup = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Countdown = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Duration = TimeSpan.FromMinutes(10);
    private static ArenaRules Rules() => new("test-v1", 10000m, Warmup, Countdown, Duration);
    private static ArenaMatch Match(ArenaMode mode = ArenaMode.PvP) => new(Guid.NewGuid(), Guid.NewGuid(), mode, Rules(), T);
    private static ArenaCompetitor Human() => ArenaCompetitor.Human(Guid.NewGuid());
    private static ArenaCompetitor Bot() => ArenaCompetitor.Bot(Guid.NewGuid(), Guid.NewGuid());

    [Theory]
    [InlineData(ArenaMode.PvP, 2)]
    [InlineData(ArenaMode.PvBot, 1)]
    [InlineData(ArenaMode.BotBot, 0)]
    public void CorrectCompositionReachesReady(ArenaMode mode, int humans)
    {
        var match = Match(mode);
        for (int i = 0; i < 2; i++)
        {
            var actor = i < humans ? Human() : Bot();
            match.Join(actor, T);
            match.AttachTradingAccount(actor.Id, Guid.NewGuid(), T);
            match.MarkReady(actor.Id, T);
            Assert.Equal(i == 0 ? ArenaMatchState.Waiting : ArenaMatchState.Ready, match.State);
        }
        Assert.Equal(humans, match.Participants.Count(p => p.Competitor.Kind == ArenaCompetitorKind.Human));
        Assert.Equal(new[] { 1, 2 }, match.Participants.Select(p => p.Slot).ToArray());
        Assert.NotEqual(match.Participants[0].TradingAccountId, match.Participants[1].TradingAccountId);
        Assert.All(match.Participants, p => Assert.True(p.IsReady));
        Assert.Equal(10000m, match.Rules.StartingCash);
        Assert.Equal("USD", match.Rules.Currency);
        Assert.Throws<InvalidOperationException>(() => match.Join(Human(), T));
    }

    [Fact]
    public void PvBotMayJoinBotFirstButCannotJoinTwoBots()
    {
        var match = Match(ArenaMode.PvBot);
        match.Join(Bot(), T);
        Assert.Throws<InvalidOperationException>(() => match.Join(Bot(), T));
        match.Join(Human(), T);
        Assert.Equal(2, match.Participants.Count);
    }

    [Fact]
    public void RejectsWrongKindsDuplicateAndThirdCompetitor()
    {
        var match = Match();
        var human = Human();
        Assert.Throws<InvalidOperationException>(() => match.Join(Bot(), T));
        match.Join(human, T);
        Assert.Throws<InvalidOperationException>(() => match.Join(ArenaCompetitor.Human(human.Id), T));
        match.Join(Human(), T);
        Assert.Throws<InvalidOperationException>(() => match.Join(Human(), T));
        Assert.Equal(2, match.Participants.Count);
        var bots = Match(ArenaMode.BotBot);
        Assert.Throws<InvalidOperationException>(() => bots.Join(Human(), T));
    }

    [Fact]
    public void DistinctBotInstancesMayUseSameStrategy()
    {
        var match = Match(ArenaMode.BotBot);
        var strategy = Guid.NewGuid();
        var bot = ArenaCompetitor.Bot(Guid.NewGuid(), strategy);
        match.Join(bot, T);
        Assert.Throws<InvalidOperationException>(() => match.Join(ArenaCompetitor.Bot(bot.Id, strategy), T));
        match.Join(ArenaCompetitor.Bot(Guid.NewGuid(), strategy), T);
        Assert.Equal(2, match.Participants.Count);
    }

    [Fact]
    public void AccountAndReadyGuardsPreserveState()
    {
        var match = Match();
        var a = Human(); var b = Human(); var account = Guid.NewGuid();
        match.Join(a, T); match.Join(b, T);
        Assert.Throws<InvalidOperationException>(() => match.MarkReady(a.Id, T));
        Assert.Throws<InvalidOperationException>(() => match.AttachTradingAccount(Guid.NewGuid(), account, T));
        Assert.Throws<ArgumentException>(() => match.AttachTradingAccount(a.Id, Guid.Empty, T));
        match.AttachTradingAccount(a.Id, account, T);
        Assert.Throws<InvalidOperationException>(() => match.AttachTradingAccount(a.Id, Guid.NewGuid(), T));
        Assert.Throws<InvalidOperationException>(() => match.AttachTradingAccount(b.Id, account, T.AddSeconds(1)));
        Assert.Equal(T, match.LastChangedAtUtc);
        Assert.Null(match.Participants[1].TradingAccountId);
        var oldSnapshot = match.Participants[0];
        match.MarkReady(a.Id, T);
        Assert.False(oldSnapshot.IsReady);
        Assert.Throws<InvalidOperationException>(() => match.MarkReady(a.Id, T));
        Assert.Throws<InvalidOperationException>(() => match.BeginWarmup(T));
        match.AttachTradingAccount(b.Id, Guid.NewGuid(), T);
        match.MarkReady(b.Id, T);
        Assert.Equal(ArenaMatchState.Ready, match.State);
    }

    private static ArenaMatch ReadyMatch()
    {
        var match = Match();
        for (int i = 0; i < 2; i++)
        {
            var actor = Human();
            match.Join(actor, T);
            match.AttachTradingAccount(actor.Id, Guid.NewGuid(), T);
            match.MarkReady(actor.Id, T);
        }
        return match;
    }

    [Fact]
    public void TimedLifecycleCannotSkipStagesOrAdmitAtCutoff()
    {
        var match = ReadyMatch();
        Assert.Throws<InvalidOperationException>(() => match.Start(T));
        Assert.False(match.IsTradingWindowOpen(T));
        match.BeginWarmup(T);
        Assert.Equal(ArenaMatchState.Warmup, match.State);
        Assert.Equal(T + Warmup, match.WarmupEndsAtUtc!.Value);
        Assert.Throws<InvalidOperationException>(() => match.BeginCountdown(T + Warmup - TimeSpan.FromTicks(1)));
        match.BeginCountdown(T + Warmup);
        Assert.Equal(ArenaMatchState.Countdown, match.State);
        Assert.Equal(T + Warmup + Countdown, match.CountdownEndsAtUtc!.Value);
        Assert.Throws<InvalidOperationException>(() => match.Start(T + Warmup));
        // A late scheduler start gets the full configured duration, no backdating.
        var start = T + Warmup + Countdown + TimeSpan.FromSeconds(2);
        match.Start(start);
        Assert.Equal(ArenaMatchState.Running, match.State);
        Assert.False(match.IsTradingWindowOpen(start.AddTicks(-1)));
        Assert.True(match.IsTradingWindowOpen(start));
        Assert.True(match.IsTradingWindowOpen(start + Duration - TimeSpan.FromTicks(1)));
        Assert.False(match.IsTradingWindowOpen(start + Duration));
        Assert.Throws<InvalidOperationException>(() => match.CancelBeforeStart(start));
        Assert.Throws<InvalidOperationException>(() => match.BeginFinalization(start));
        match.BeginFinalization(start + Duration);
        Assert.Equal(ArenaMatchState.Finalizing, match.State);
        Assert.Equal(start + Duration, match.FinalizingAtUtc!.Value);
        Assert.False(match.IsTradingWindowOpen(start + Duration));
        Assert.Throws<InvalidOperationException>(() => match.Start(start + Duration));
        Assert.Throws<InvalidOperationException>(() => match.CancelBeforeStart(start + Duration));
    }

    [Theory]
    [InlineData(ArenaMatchState.Waiting)]
    [InlineData(ArenaMatchState.Ready)]
    [InlineData(ArenaMatchState.Warmup)]
    [InlineData(ArenaMatchState.Countdown)]
    public void PreStartCancellationIsTerminal(ArenaMatchState state)
    {
        var match = state == ArenaMatchState.Waiting ? Match() : ReadyMatch();
        if (state is ArenaMatchState.Warmup or ArenaMatchState.Countdown) match.BeginWarmup(T);
        if (state == ArenaMatchState.Countdown) match.BeginCountdown(T + Warmup);
        var now = T + Warmup + Countdown;
        Assert.Equal(state, match.State);
        match.CancelBeforeStart(now);
        Assert.Equal(ArenaMatchState.Cancelled, match.State);
        Assert.Equal(now, match.CancelledAtUtc!.Value);
        Assert.Throws<InvalidOperationException>(() => match.Join(Human(), now));
        Assert.Throws<InvalidOperationException>(() => match.CancelBeforeStart(now));
        Assert.Throws<InvalidOperationException>(() => match.Start(now));
        Assert.False(match.IsTradingWindowOpen(now));
    }

    [Fact]
    public void RejectsNonUtcAndRegressedTimeWithoutMutation()
    {
        var match = Match();
        Assert.Throws<ArgumentException>(() => match.Join(Human(), T.ToOffset(TimeSpan.FromHours(1))));
        Assert.Throws<InvalidOperationException>(() => match.Join(Human(), T.AddTicks(-1)));
        Assert.Empty(match.Participants);
        match.Join(Human(), T.AddSeconds(1));
        Assert.Throws<InvalidOperationException>(() => match.Join(Human(), T));
        Assert.Single(match.Participants);
    }

    [Fact]
    public void ValidatesConfigurationAndIdentity()
    {
        Assert.Throws<ArgumentException>(() => new ArenaRules(" ", 1m, Warmup, Countdown, Duration));
        foreach (var amount in new[] { 0m, -1m, 1.001m, 10000000000000000m })
            Assert.Throws<ArgumentOutOfRangeException>(() => new ArenaRules("v1", amount, Warmup, Countdown, Duration));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ArenaRules("v1", 1m, -Warmup, Countdown, Duration));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ArenaRules("v1", 1m, Warmup, TimeSpan.Zero, Duration));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ArenaRules("v1", 1m, Warmup, Countdown, TimeSpan.Zero));
        Assert.Throws<ArgumentException>(() => ArenaCompetitor.Human(Guid.Empty));
        Assert.Throws<ArgumentException>(() => ArenaCompetitor.Bot(Guid.NewGuid(), Guid.Empty));
        Assert.Throws<ArgumentException>(() => new ArenaMatch(Guid.Empty, Guid.NewGuid(), ArenaMode.PvP, Rules(), T));
        Assert.Throws<ArgumentException>(() => new ArenaMatch(Guid.NewGuid(), Guid.Empty, ArenaMode.PvP, Rules(), T));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ArenaMatch(Guid.NewGuid(), Guid.NewGuid(), (ArenaMode)0, Rules(), T));
    }

    [Fact]
    public void OverflowDuringTransitionDoesNotChangeState()
    {
        var rules = new ArenaRules("v1", 100m, TimeSpan.MaxValue, Countdown, Duration);
        var match = new ArenaMatch(Guid.NewGuid(), Guid.NewGuid(), ArenaMode.PvP, rules, T);
        for (int i = 0; i < 2; i++)
        {
            var actor = Human(); match.Join(actor, T);
            match.AttachTradingAccount(actor.Id, Guid.NewGuid(), T); match.MarkReady(actor.Id, T);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => match.BeginWarmup(T));
        Assert.Equal(ArenaMatchState.Ready, match.State);
        Assert.Null(match.WarmupEndsAtUtc);
        Assert.Equal(T, match.LastChangedAtUtc);
    }

    [Fact]
    public void DistinctMatchesKeepMembershipIndependent()
    {
        var a = Match(); var b = Match();
        a.Join(Human(), T);
        Assert.NotEqual(a.Id, b.Id);
        Assert.NotEqual(a.SessionId, b.SessionId);
        Assert.Empty(b.Participants);
    }
}
