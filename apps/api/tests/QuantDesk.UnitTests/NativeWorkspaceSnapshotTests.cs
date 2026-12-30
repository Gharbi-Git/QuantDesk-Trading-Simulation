using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class NativeWorkspaceSnapshotTests
{
    [Fact]
    public void RawBytesAreImmutableAndNotBase64()
    {
        byte[] bytes = [0, 255, 80, 65, 82, 49];
        var entry = NativeWorkspaceEntry.File("file", "prices.parquet", bytes);
        bytes[1] = 0;
        var result = entry.ReadBytes();
        result[1] = 0;
        Assert.Equal(new byte[] { 0, 255, 80, 65, 82, 49 }, entry.ReadBytes());
        Assert.Equal(6, entry.SizeBytes);
    }

    [Fact]
    public void LegacyConversionRetainsNestedPathsAndIdentities()
    {
        var legacy = WorkspaceSnapshot.Create([
            WorkspaceNode.CreateFolder("models", null, "models"),
            WorkspaceNode.CreateFile("script", "models", "main.py", "print(1)\n")]);
        var snapshot = NativeWorkspaceSnapshot.FromLegacy(legacy);
        Assert.Equal("script", snapshot.Entries["models/main.py"].Id);
        Assert.Equal("models", snapshot.Entries["models"].Id);
        Assert.Equal("print(1)\n", System.Text.Encoding.UTF8.GetString(snapshot.Entries["models/main.py"].ReadBytes()));
    }

    [Fact]
    public void CapturedChangesKeepSurvivingIdsAndAllocateNewIds()
    {
        var original = NativeWorkspaceSnapshot.Create([
            NativeWorkspaceEntry.Folder("models", "models"),
            NativeWorkspaceEntry.File("script", "models/main.py", [1])]);
        var captured = NativeWorkspaceSnapshot.Create([
            NativeWorkspaceEntry.Folder("untrusted-dir", "models"),
            NativeWorkspaceEntry.File("untrusted-file", "models/main.py", [2]),
            NativeWorkspaceEntry.File("untrusted-data", "models/prices.parquet", [0, 255])]);
        var result = original.WithCapturedTree(captured, () => "new-server-id");
        Assert.Equal("script", result.Entries["models/main.py"].Id);
        Assert.Equal("new-server-id", result.Entries["models/prices.parquet"].Id);
        Assert.Equal(new byte[] { 1 }, original.Entries["models/main.py"].ReadBytes());
        Assert.False(original.HasSameTree(result));
    }

    [Fact]
    public void UnchangedTreePreservesIdentity()
    {
        var initial = NativeWorkspaceSnapshot.Create([
            NativeWorkspaceEntry.File("script", "main.py", [1])]);
        var captured = NativeWorkspaceSnapshot.Create([
            NativeWorkspaceEntry.File("ignored", "main.py", [1])]);
        Assert.True(initial.HasSameTree(initial.WithCapturedTree(captured, () => throw new InvalidOperationException())));
    }

    [Fact]
    public void RejectsPortableCollision()
    {
        Assert.Throws<ArgumentException>(() => NativeWorkspaceSnapshot.Create([
            NativeWorkspaceEntry.File("one", "Straße.csv", []),
            NativeWorkspaceEntry.File("two", "STRASSE.csv", [])]));
    }

    [Fact]
    public void RejectsMissingParent()
    {
        Assert.Throws<ArgumentException>(() => NativeWorkspaceSnapshot.Create([
            NativeWorkspaceEntry.File("one", "data/report.csv", [])]));
    }

    [Fact]
    public void RejectsOversizedFile()
    {
        Assert.Throws<ArgumentException>(() =>
            NativeWorkspaceEntry.File("one", "data.csv", new byte[WorkspaceLimits.MaxFileBytes + 1]));
    }

    [Fact]
    public void RejectsReuseOfDeletedIdentity()
    {
        var initial = NativeWorkspaceSnapshot.Create([NativeWorkspaceEntry.File("old", "old.py", [])]);
        var captured = NativeWorkspaceSnapshot.Create([NativeWorkspaceEntry.File("ignored", "new.py", [])]);
        Assert.Throws<ArgumentException>(() => initial.WithCapturedTree(captured, () => "old"));
    }
}
