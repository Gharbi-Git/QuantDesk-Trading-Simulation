using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class NativeWorkspaceCaptureTests
{
    private static GnuTarEntry File(string name, byte[] content) =>
        new(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(content) };
    private static GnuTarEntry Directory(string name) => new(TarEntryType.Directory, name);
    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static string Capture(params GnuTarEntry[] entries)
    {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Gnu, leaveOpen: true))
        {
            tar.WriteEntry(Directory("./"));
            foreach (var entry in entries) tar.WriteEntry(entry);
        }
        return Convert.ToHexString(bytes.ToArray()).ToLowerInvariant();
    }

    [Fact]
    public void PublishesNativeFilesAtExactPathsAndPreservesExistingIdentity()
    {
        var original = WorkspaceSnapshot.Create([
            WorkspaceNode.CreateFolder("folder", null, "data"),
            WorkspaceNode.CreateFile("script", null, "main.py", "print(1)\n"),
            WorkspaceNode.CreateFile("removed", "folder", "old.csv", "old")]);
        var binary = new byte[] { 0x50, 0x41, 0x52, 0x31, 0xff, 0, 0x50, 0x41, 0x52, 0x31 };
        var result = NativeWorkspaceCapture.Decode(Capture(
            Directory("./data/"),
            File("./main.py", Utf8("print(1)\n")),
            File("./data/prices.csv", Utf8("price\n100\n")),
            File("./data/prices.parquet", binary)), original);
        Assert.Equal("data", result.GetPath("folder"));
        Assert.Equal("main.py", result.GetPath("script"));
        Assert.False(result.ContainsNode("removed"));
        var parquet = Assert.Single(result.Nodes.Where(n => n.Name == "prices.parquet"));
        Assert.True(parquet.IsBinary);
        Assert.Equal(binary, parquet.GetFileBytes());
        Assert.Equal("data/prices.parquet", result.GetPath(parquet.Id));
        Assert.Equal("price\n100\n", Assert.Single(result.Nodes.Where(n => n.Name == "prices.csv")).Content);
    }

    [Fact]
    public void RejectsLinksAndOversizedFiles()
    {
        var empty = WorkspaceSnapshot.Create([]);
        var link = new GnuTarEntry(TarEntryType.SymbolicLink, "./link") { LinkName = "/etc/passwd" };
        Assert.Throws<InvalidDataException>(() => NativeWorkspaceCapture.Decode(Capture(link), empty));
        Assert.Throws<InvalidDataException>(() => NativeWorkspaceCapture.Decode(
            Capture(File("./huge.bin", new byte[2 * 1024 * 1024 + 1])), empty));
    }

    [Fact]
    public void RejectsCaseCollisionAndMissingParent()
    {
        var empty = WorkspaceSnapshot.Create([]);
        Assert.ThrowsAny<ArgumentException>(() => NativeWorkspaceCapture.Decode(
            Capture(File("./x.csv", []), File("./X.csv", [])), empty));
        Assert.Throws<InvalidDataException>(() => NativeWorkspaceCapture.Decode(
            Capture(File("./missing/a.csv", [])), empty));
    }

    [Fact]
    public void HandlesLongUnicodeGnuNames()
    {
        var folder = new string('é', 45);
        var file = new string('é', 45) + ".csv";
        var result = NativeWorkspaceCapture.Decode(Capture(
            Directory("./" + folder + "/"),
            File("./" + folder + "/" + file, Utf8("yes"))), WorkspaceSnapshot.Create([]));
        Assert.Contains(result.Nodes, n => n.IsFile && result.GetPath(n.Id) == folder + "/" + file);
    }
}
