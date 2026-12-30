using QuantDesk.Modules.Arena.Application;
using Xunit;

namespace QuantDesk.UnitTests.Arena;
public sealed class ArenaContactTrackerTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddDays(1);
    private readonly Guid match = Guid.NewGuid();
    private readonly ArenaContactTracker tracker = new();
    private ArenaContactSnapshot Observe(int slot, int seconds) => tracker.Observe(match, slot, Start.AddSeconds(seconds));
    private void Prime() { Observe(1, 0); Observe(2, 0); }
    [Fact] public void UnknownUntilOpponentObserved()
    { Assert.Equal("Unknown", Observe(1, 0).Status); Assert.Equal("Recent", Observe(2, 1).Status); }
    [Fact] public void TimeoutAndGraceBoundaries()
    {
        Prime(); Assert.Equal("Recent", Observe(1, 7).Status);
        var interrupted = Observe(1, 8); Assert.Equal("Interrupted", interrupted.Status);
        Assert.Equal<DateTimeOffset?>(Start.AddSeconds(28), interrupted.GraceEndsAtUtc);
        Assert.Equal("Interrupted", Observe(1, 27).Status); Assert.Equal("Absent", Observe(1, 28).Status);
    }
    [Fact] public void ReturningPlayerClearsAbsenceAndNotifiesOpponent()
    {
        Prime(); Observe(1, 20); Observe(2, 29);
        var state = Observe(1, 30); Assert.Equal("Reconnected", state.Status);
        Assert.Equal<DateTimeOffset?>(Start.AddSeconds(29), state.ReconnectedAtUtc);
        Observe(2, 35); Assert.Equal("Recent", Observe(1, 39).Status);
    }
    [Fact] public void OtherMatchCannotRefreshContact()
    { Prime(); Observe(1, 20); tracker.Observe(Guid.NewGuid(), 2, Start.AddSeconds(28)); Assert.Equal("Absent", Observe(1, 28).Status); }
    [Fact] public void DelayedRequestCannotRewindContact()
    { Prime(); Observe(2, 10); Observe(2, 1); Assert.Equal<DateTimeOffset?>(Start.AddSeconds(10), Observe(1, 12).LastContactUtc); }
    [Fact] public void PruningRetainsMatchWithOneActivePlayer()
    { Prime(); for (var t=20;t<=600;t+=20) Observe(1,t); tracker.Prune(Start.AddSeconds(601)); Assert.Equal("Absent", Observe(1, 602).Status); tracker.Prune(Start.AddSeconds(1300)); Assert.Equal("Unknown", Observe(1, 1301).Status); }
    [Fact] public void InvalidIdentityFailsClosed()
    { Assert.Throws<ArgumentException>(() => tracker.Observe(Guid.Empty, 1, Start)); Assert.Throws<ArgumentException>(() => Observe(3, 1)); }
    [Fact] public void AbandonmentRequiresOneFreshAndOneExpiredContact()
    { Prime(); Observe(1,27); Assert.Null(tracker.AbandonedSlot(match,Start,Start.AddSeconds(27))); Observe(1,28); Assert.Equal<int?>(2,tracker.AbandonedSlot(match,Start,Start.AddSeconds(28))); }
    [Fact] public void BothAbsentOrRestartDoesNotAwardForfeit()
    { Prime(); Assert.Null(tracker.AbandonedSlot(match,Start,Start.AddSeconds(30))); Assert.Null(new ArenaContactTracker().AbandonedSlot(match,Start,Start.AddSeconds(30))); }
    [Fact] public void FirstReturnAfterSharedOutageIsNotAbandonmentEvidence()
    { Prime(); Assert.Equal("Unknown",Observe(1,30).Status); Assert.Null(tracker.AbandonedSlot(match,Start,Start.AddSeconds(30))); Observe(2,31); Assert.Null(tracker.AbandonedSlot(match,Start,Start.AddSeconds(31))); }
    [Fact] public void RecoveryBeforeDecisionClearsCandidate()
    { Prime(); Observe(1,28); Observe(2,28); Assert.Null(tracker.AbandonedSlot(match,Start,Start.AddSeconds(28))); }
    [Fact] public void PreStartContactIsNotSufficientEvidence()
    { Prime(); Observe(1,30); Assert.Null(tracker.AbandonedSlot(match,Start.AddSeconds(1),Start.AddSeconds(30))); }
}
