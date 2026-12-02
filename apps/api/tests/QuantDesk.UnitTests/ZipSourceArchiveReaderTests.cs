
using System.IO.Compression;
using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ZipSourceArchiveReaderTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private const string SingleFileManifest =
        """
        {
          "formatVersion": "1.0",
          "nodes": [
            {
              "id": "main",
              "parentId": null,
              "name": "main.py",
              "kind": "file"
            }
          ]
        }
        """;

    private static WorkspaceSnapshot CreateWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.py",
                    "print('QuantDesk')\r\n"),

                WorkspaceNode.CreateFolder(
                    "models",
                    null,
                    "models"),

                WorkspaceNode.CreateFile(
                    "pricing",
                    "models",
                    "pricing.py",
                    "# Pricing — Δ, σ, €\n" +
                    "def price():\n    return 100.0\n"),

                WorkspaceNode.CreateFolder(
                    "empty-folder",
                    "models",
                    "empty_folder"),

                WorkspaceNode.CreateFile(
                    "empty-file",
                    null,
                    "empty.py",
                    string.Empty),

                WorkspaceNode.CreateFile(
                    "unicode",
                    null,
                    "analyse_é.py",
                    "message = '你好'\n")
            });
    }

    private static SourceArchive CreateTestArchive(
        IEnumerable<(string Path, byte[] Content)> entries,
        long expandedSizeAdjustment = 0,
        int entryCountAdjustment = 0)
    {
        var items = entries.ToArray();

        using var buffer = new MemoryStream();

        using (var zip = new ZipArchive(
                   buffer,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            foreach (var item in items)
            {
                var entry = zip.CreateEntry(
                    item.Path,
                    CompressionLevel.NoCompression);

                entry.LastWriteTime =
                    new DateTimeOffset(
                        2000,
                        1,
                        1,
                        0,
                        0,
                        0,
                        TimeSpan.Zero);

                entry.ExternalAttributes = 0;

                using var stream = entry.Open();

                stream.Write(item.Content);
            }
        }

        return SourceArchive.CreateFromValidatedArchive(
            Guid.NewGuid(),
            buffer.ToArray(),
            items.Sum(
                item => item.Content.LongLength)
                + expandedSizeAdjustment,
            items.Length + entryCountAdjustment,
            Now);
    }

    private static (string Path, byte[] Content)
        ManifestEntry(string manifest)
    {
        return (
            "manifest.json",
            Encoding.UTF8.GetBytes(manifest));
    }

    private static (string Path, byte[] Content)
        TextEntry(string path, string content)
    {
        return (
            path,
            Encoding.UTF8.GetBytes(content));
    }

    private static void AssertSameWorkspace(
        WorkspaceSnapshot expected,
        WorkspaceSnapshot actual)
    {
        Assert.Equal(
            expected.Nodes.Count,
            actual.Nodes.Count);

        foreach (var expectedNode in expected.Nodes)
        {
            var actualNode =
                actual.GetNode(expectedNode.Id);

            Assert.Equal(
                expectedNode.Id,
                actualNode.Id);

            Assert.Equal(
                expectedNode.ParentId,
                actualNode.ParentId);

            Assert.Equal(
                expectedNode.Name,
                actualNode.Name);

            Assert.Equal(
                expectedNode.Kind,
                actualNode.Kind);

            Assert.Equal(
                expectedNode.Content,
                actualNode.Content);

            Assert.Equal(
                expected.GetPath(expectedNode.Id),
                actual.GetPath(actualNode.Id));
        }
    }

    [Fact]
    public void ReaderReconstructsCompleteWorkspace()
    {
        var expected = CreateWorkspace();

        var writer = new ZipSourceArchiveWriter();

        var archive = writer.Create(
            Guid.NewGuid(),
            expected,
            Now);

        var reader = new ZipSourceArchiveReader();

        var reconstructed = reader.Read(archive);

        AssertSameWorkspace(
            expected,
            reconstructed);

        Assert.Equal(
            "models/pricing.py",
            reconstructed.ResolvePythonEntryPoint(
                "pricing"));
    }

    [Fact]
    public void EmptyWorkspaceCanBeReconstructed()
    {
        var expected = WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());

        var archive =
            new ZipSourceArchiveWriter().Create(
                Guid.NewGuid(),
                expected,
                Now);

        var result =
            new ZipSourceArchiveReader()
                .Read(archive);

        Assert.Empty(result.Nodes);
    }

    [Fact]
    public void ReadThenWritePreservesArchiveBytes()
    {
        var writer = new ZipSourceArchiveWriter();

        var reader = new ZipSourceArchiveReader();

        var original = writer.Create(
            Guid.NewGuid(),
            CreateWorkspace(),
            Now);

        var reconstructed = reader.Read(original);

        var regenerated = writer.Create(
            original.ProjectId,
            reconstructed,
            Now.AddMinutes(5));

        Assert.NotEqual(
            original.Id,
            regenerated.Id);

        Assert.Equal(
            original.Digest,
            regenerated.Digest);

        Assert.Equal(
            original.GetVerifiedContent(),
            regenerated.GetVerifiedContent());
    }

    [Theory]
    [InlineData(
        """{"formatVersion":"1.0"}""")]
    [InlineData(
        """{"formatVersion":"1.0","nodes":[],"extra":true}""")]
    [InlineData(
        """{"formatVersion":"1.0","formatVersion":"1.0","nodes":[]}""")]
    [InlineData(
        """{"formatVersion":"2.0","nodes":[]}""")]
    [InlineData(
        """{"formatVersion":"1.0","nodes":[{"id":"main","name":"main.py","kind":"file"}]}""")]
    [InlineData(
        """{"formatVersion":"1.0","nodes":[{"id":"main","parentId":null,"name":"main.py","kind":"symlink"}]}""")]
    [InlineData(
        """{"formatVersion":"1.0","nodes":[{"id":"main","parentId":"missing","name":"main.py","kind":"file"}]}""")]
    public void InvalidManifestIsRejected(
        string manifest)
    {
        var archive = CreateTestArchive(
            new[]
            {
                ManifestEntry(manifest)
            });

        var reader =
            new ZipSourceArchiveReader();

        Assert.Throws<InvalidDataException>(
            () => reader.Read(archive));
    }

    [Theory]
    [InlineData("missing-file")]
    [InlineData("extra-file")]
    [InlineData("duplicate-entry")]
    [InlineData("nonempty-directory")]
    public void InvalidEntrySetIsRejected(
        string scenario)
    {
        var entries =
            new List<(string Path, byte[] Content)>
            {
                ManifestEntry(SingleFileManifest)
            };

        switch (scenario)
        {
            case "missing-file":
                break;

            case "extra-file":
                entries.Add(
                    TextEntry(
                        "source/main.py",
                        "print('hello')"));

                entries.Add(
                    TextEntry(
                        "source/extra.py",
                        "undeclared"));

                break;

            case "duplicate-entry":
                entries.Add(
                    TextEntry(
                        "source/main.py",
                        "first"));

                entries.Add(
                    TextEntry(
                        "source/main.py",
                        "second"));

                break;

            case "nonempty-directory":
                entries.Add(
                    TextEntry(
                        "source/main.py",
                        "print('hello')"));

                entries.Add(
                    TextEntry(
                        "source/models/",
                        "unexpected directory bytes"));

                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(scenario));
        }

        var archive =
            CreateTestArchive(entries);

        var reader =
            new ZipSourceArchiveReader();

        Assert.Throws<InvalidDataException>(
            () => reader.Read(archive));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public void IncorrectArchiveMetadataIsRejected(
        long expandedSizeAdjustment,
        int entryCountAdjustment)
    {
        var archive = CreateTestArchive(
            new[]
            {
                ManifestEntry(SingleFileManifest),

                TextEntry(
                    "source/main.py",
                    "print('hello')")
            },
            expandedSizeAdjustment,
            entryCountAdjustment);

        var reader =
            new ZipSourceArchiveReader();

        Assert.Throws<InvalidDataException>(
            () => reader.Read(archive));
    }

    [Fact]
    public void InvalidUtf8SourceIsRejected()
    {
        var archive = CreateTestArchive(
            new[]
            {
                ManifestEntry(SingleFileManifest),

                (
                    "source/main.py",
                    new byte[] { 0xC3, 0x28 }
                )
            });

        var reader =
            new ZipSourceArchiveReader();

        Assert.Throws<InvalidDataException>(
            () => reader.Read(archive));
    }
}
