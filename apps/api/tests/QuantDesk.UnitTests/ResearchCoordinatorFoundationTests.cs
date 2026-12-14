using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchCoordinatorFoundationTests
{
    [Fact]
    public void WorkerRegistrationRequiresBoundedIdentityDigestAndSlots()
    {
        Assert.Throws<ArgumentException>(() => ResearchExecutionWorker.Register("invalid id", "host", new string('a', 64), 2));
        Assert.Throws<ArgumentException>(() => ResearchExecutionWorker.Register("worker", "host", "plaintext", 2));
        Assert.Throws<ArgumentException>(() => ResearchExecutionWorker.Register("worker", "host", new string('A', 64), 2));
        Assert.Throws<ArgumentException>(() => ResearchExecutionWorker.Register("worker", "host", new string('a', 64), 0));
        var worker = ResearchExecutionWorker.Register("worker", "host", new string('a', 64), 2);
        Assert.True(worker.Enabled); Assert.Equal(2, worker.MaxSlots);
    }
    [Fact]
    public void AttemptOwnershipUniquenessAndJournalKeysAreMapped()
    {
        using var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql("Host=localhost;Database=quantdesk_mapping_test;Username=unused;Password=unused").Options);
        var model = db.GetService<IDesignTimeModel>().Model;
        var attempt = model.FindEntityType(typeof(ResearchExecutionAttempt))!;
        Assert.Contains(attempt.GetForeignKeys(), fk => fk.Properties.Select(p => p.Name).SequenceEqual(new[] { "ExecutionId", "OwnerUserId" }));
        Assert.Contains(attempt.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ExecutionId" }));
        Assert.Contains(attempt.GetIndexes(), i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(new[] { "OwnerUserId" }));
        Assert.Equal(new[] { "ExecutionId", "Sequence" }, model.FindEntityType(typeof(ResearchExecutionEvent))!.FindPrimaryKey()!.Properties.Select(p => p.Name));
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
