using System.IO.Compression;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchNativeArchiveTests
{
    private static readonly byte[] Binary = [0x00, 0xff, 0x50, 0x41, 0x52, 0x31];

    [Fact]
    public void NativeArchiveRoundTripRetainsExactBytesAndIdentity()
    {
        var initial = WorkspaceSnapshot.Create([
            WorkspaceNode.CreateFolder("data", null, "data"),
            WorkspaceNode.CreateBinaryFile("parquet", "data", "prices.parquet", Binary),
            WorkspaceNode.CreateFile("main", null, "main.py", "print(1)\r\n")]);
        var archive = new ZipSourceArchiveWriter().Create(Guid.NewGuid(), initial, DateTime.UtcNow);
        Assert.Equal(SourceArchive.NativeFormatVersion, archive.FormatVersion);
        Assert.True(archive.VerifyIntegrity());
        using (var zip = new ZipArchive(new MemoryStream(archive.GetVerifiedContent())))
        using (var stream = zip.GetEntry("source/data/prices.parquet")!.Open())
        {
            var content = new byte[Binary.Length];
            stream.ReadExactly(content);
            Assert.Equal(Binary, content);
        }
        var loaded = new ZipSourceArchiveReader().Read(archive);
        Assert.True(loaded.GetNode("parquet").IsBinary);
        Assert.Equal(Binary, loaded.GetNode("parquet").GetFileBytes());
        Assert.Equal("data/prices.parquet", loaded.GetPath("parquet"));
        Assert.Equal("print(1)\r\n", loaded.GetNode("main").Content);
    }

    [Fact]
    public void TextOnlyStaysVersionOne()
    {
        var workspace = WorkspaceSnapshot.Create([WorkspaceNode.CreateFile("main",null,"main.py","print(1)")]);
        Assert.Equal("1.0", new ZipSourceArchiveWriter().Create(Guid.NewGuid(),workspace,DateTime.UtcNow).FormatVersion);
    }

    [Fact]
    public void BinaryNamedPythonIsNotRunnableOrEditable()
    {
        var node = WorkspaceNode.CreateBinaryFile("binary",null,"main.py",Binary);
        Assert.False(node.IsPythonFile);
        Assert.Throws<InvalidOperationException>(() => node.WithContent("new"));
        Assert.True(node.Rename("new.parquet").IsBinary);
        Assert.Equal(Binary, node.MoveTo("folder").GetFileBytes());
    }

    [Fact]
    public void RefusesNoncanonicalBinary()
    {
        Assert.Throws<ArgumentException>(() => WorkspaceNode.CreateEncodedBinaryFile("file",null,"data.bin","AB=="));
    }

    [Fact]
    public void ProjectZipRoundTripRetainsEmptyFoldersAndNativePaths()
    {
        var workspace = WorkspaceSnapshot.Create([
            WorkspaceNode.CreateFolder("data",null,"data"),
            WorkspaceNode.CreateFolder("empty","data","empty"),
            WorkspaceNode.CreateBinaryFile("native","data","prices.parquet",Binary),
            WorkspaceNode.CreateFile("csv","data","prices.csv","a,b\r\n1,2\r\n")]);
        var bytes = ResearchProjectZipCodec.Export(workspace);
        var restored = ResearchProjectZipCodec.Import(bytes);
        var nodes = restored.Nodes.ToDictionary(n => restored.GetPath(n.Id));
        Assert.Equal(Binary,nodes["data/prices.parquet"].GetFileBytes());
        Assert.True(nodes["data/prices.parquet"].IsBinary);
        Assert.True(nodes["data/empty"].IsFolder);
        Assert.Equal("a,b\r\n1,2\r\n",nodes["data/prices.csv"].Content);
    }

    [Fact]
    public void SharedWorkerFixtureIsReadableByApi()
    {
        DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "tests", "contracts", "fixtures", "source-archives", "v2")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        var path = Path.Combine(directory!.FullName, "tests", "contracts", "fixtures", "source-archives", "v2", "native.zip");
        var bytes = File.ReadAllBytes(path);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var archive = SourceArchive.CreateFromValidatedArchive(Guid.NewGuid(), bytes,
            zip.Entries.Sum(entry => entry.Length), zip.Entries.Count, DateTime.UtcNow, SourceArchive.NativeFormatVersion);
        var workspace = new ZipSourceArchiveReader().Read(archive);
        var parquet = workspace.GetNode("price");
        Assert.True(parquet.IsBinary);
        Assert.Equal("data/prices.parquet", workspace.GetPath(parquet.Id));
        Assert.Equal("PAR1"u8.ToArray(), parquet.GetFileBytes()[..4]);
        Assert.False(workspace.GetNode("not-runnable").IsPythonFile);
    }

    [Fact]
    public void ImportRejectsPathTraversal()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer,ZipArchiveMode.Create,true))
        {
            var entry = zip.CreateEntry("../outside.csv");
            entry.ExternalAttributes = 0;
            using var stream = entry.Open();
            stream.Write(new byte[]{1,2});
        }
        Assert.ThrowsAny<ArgumentException>(() => ResearchProjectZipCodec.Import(buffer.ToArray()));
    }
}
