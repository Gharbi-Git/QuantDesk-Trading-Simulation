using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchExecutionAdmissionTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
    private static ResearchExecution Create() => ResearchExecution.Admit(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
        Guid.NewGuid(), "main", "main.py", new string('a', 64), new string('b', 64), "{}", Now);

    [Fact]
    public void AdmissionPinsIdentityAndDeadline()
    {
        var e = Create();
        Assert.Equal("QUEUED", e.State);
        Assert.Equal(1, e.StateRevision);
        Assert.Equal(1, e.LatestEventSequence);
        Assert.Equal(Now.AddSeconds(120), e.QueueDeadlineUtc);
        Assert.NotEqual(Guid.Empty, e.RevisionId);
        Assert.Null(e.ResultId);
        Assert.False(e.SettleUnclaimed(Now.AddSeconds(119), false, (_, _, _) => throw new InvalidOperationException()));
    }
    [Theory]
    [InlineData(1, true, "CANCELLED", "USER_CANCELLED")]
    [InlineData(120, true, "TIMED_OUT", "DEADLINE_EXCEEDED")]
    [InlineData(120, false, "TIMED_OUT", "DEADLINE_EXCEEDED")]
    public void TerminalPublicationIsSingleAndImmutable(int seconds, bool cancel, string state, string reason)
    {
        var e = Create();
        Assert.True(e.SettleUnclaimed(Now.AddSeconds(seconds), cancel, (_, _, _) => "{}"));
        Assert.Equal(state, e.State);
        Assert.Equal(reason, e.StopReason);
        Assert.Equal(2, e.StateRevision);
        Assert.Equal(3, e.LatestEventSequence);
        Assert.NotNull(e.ResultId);
        var original = e.ResultId;
        Assert.False(e.SettleUnclaimed(Now.AddSeconds(seconds + 1), true, (_, _, _) => throw new InvalidOperationException()));
        Assert.Equal(original, e.ResultId);
    }
    [Fact]
    public void FailedResultConstructionDoesNotPublishTerminal()
    {
        var e = Create();
        Assert.Throws<InvalidOperationException>(() => e.SettleUnclaimed(Now.AddSeconds(1), true, (_, _, _) => throw new InvalidOperationException()));
        Assert.Equal("QUEUED", e.State);
        Assert.Null(e.ResultId);
    }
    [Fact]
    public void ModelPinsExactRevisionAndOwnerAndHasNoPendingModelChanges()
    {
        using var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql("Host=localhost;Database=quantdesk_mapping_test;Username=unused;Password=unused").Options);
        var type = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ResearchExecution))!;
        Assert.Equal("research_executions", type.GetTableName());
        Assert.True(type.FindProperty(nameof(ResearchExecution.StateRevision))!.IsConcurrencyToken);
        Assert.Contains(type.GetForeignKeys(), fk => fk.Properties.Select(p => p.Name).SequenceEqual(new[] { "ProjectId", "RevisionId", "RevisionNumber", "ArchiveId" }));
        Assert.Contains(type.GetForeignKeys(), fk => fk.Properties.Select(p => p.Name).SequenceEqual(new[] { "ProjectId", "OwnerUserId" }));
        Assert.Contains(type.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "OwnerUserId", "IdempotencyKeyHash" }));
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
