
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ZipSourceArchiveSecurityTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private sealed record ManifestNode(
        string Id,
        string? ParentId,
        string Name,
        string Kind);

    private sealed record TestEntry(
        string Path,
        byte[] Content,
        CompressionLevel Compression =
            CompressionLevel.NoCompression);

    private static TestEntry Manifest(
        params ManifestNode[] nodes)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                formatVersion = "1.0",
                nodes
            },
            new JsonSerializerOptions
            {
                PropertyNamingPolicy =
                    JsonNamingPolicy.CamelCase
            });

        return new TestEntry(
            "manifest.json",
            bytes);
    }

    private static TestEntry Text(
        string path,
        string content = "")
    {
        return new TestEntry(
            path,
            Encoding.UTF8.GetBytes(content));
    }

    private static SourceArchive BuildArchive(
        IReadOnlyList<TestEntry> entries,
        long? declaredExpandedSize = null,
        int? declaredEntryCount = null)
    {
        using var buffer = new MemoryStream();

        using (var zip = new ZipArchive(
                   buffer,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            foreach (var item in entries)
            {
                var entry = zip.CreateEntry(
                    item.Path,
                    item.Compression);

                entry.LastWriteTime =
                    new DateTimeOffset(
                        2000, 1, 1,
                        0, 0, 0,
                        TimeSpan.Zero);

                entry.ExternalAttributes = 0;

                using var stream = entry.Open();

                stream.Write(item.Content);
            }
        }

        return SourceArchive.CreateFromValidatedArchive(
            Guid.NewGuid(),
            buffer.ToArray(),
            declaredExpandedSize ??
                entries.Sum(
                    entry => entry.Content.LongLength),
            declaredEntryCount ?? entries.Count,
            Now);
    }

    private static void AssertRejected(
        SourceArchive archive)
    {
        // A correct SHA-256 digest alone must
        // never be sufficient for acceptance.

        Assert.True(archive.VerifyIntegrity());

        Assert.Throws<InvalidDataException>(
            () => new ZipSourceArchiveReader()
                .Read(archive));
    }

    // --------------------------------------------
    // Malicious workspace paths
    // --------------------------------------------

    [Theory]
    [InlineData("../escape.py")]
    [InlineData("/absolute.py")]
    [InlineData("C:\\absolute.py")]
    [InlineData("nested/file.py")]
    [InlineData("nested\\file.py")]
    [InlineData("CON.py")]
    [InlineData("NUL")]
    [InlineData("trailing.py.")]
    [InlineData("trailing.py ")]
    [InlineData(".")]
    public void MaliciousWorkspaceNamesAreRejected(
        string name)
    {
        var archive = BuildArchive(
            new TestEntry[]
            {
                Manifest(
                    new ManifestNode(
                        "main",
                        null,
                        name,
                        "file")),

                Text(
                    "source/" + name,
                    "print('test')")
            });

        AssertRejected(archive);
    }

    [Theory]
    [InlineData("source/../escape.py")]
    [InlineData("source//main.py")]
    [InlineData("source/./main.py")]
    [InlineData("source/Main.py")]
    public void ZipPathsMustExactlyMatchManifest(
        string unexpectedPath)
    {
        var archive = BuildArchive(
            new TestEntry[]
            {
                Manifest(
                    new ManifestNode(
                        "main",
                        null,
                        "main.py",
                        "file")),

                Text(
                    unexpectedPath,
                    "print('test')")
            });

        AssertRejected(archive);
    }

    // --------------------------------------------
    // Unicode and case-folding collisions
    // --------------------------------------------

    [Theory]
    [InlineData("main.py", "MAIN.py")]
    [InlineData("Straße.py", "STRASSE.py")]
    [InlineData("caf\u00E9.py", "cafe\u0301.py")]
    public void AmbiguousUnicodePathsAreRejected(
        string firstName,
        string secondName)
    {
        var archive = BuildArchive(
            new TestEntry[]
            {
                Manifest(
                    new ManifestNode(
                        "first",
                        null,
                        firstName,
                        "file"),

                    new ManifestNode(
                        "second",
                        null,
                        secondName,
                        "file")),

                Text("source/" + firstName),

                Text("source/" + secondName)
            });

        AssertRejected(archive);
    }

    // --------------------------------------------
    // Invalid workspace relationships
    // --------------------------------------------

    [Theory]
    [InlineData("duplicate-id")]
    [InlineData("missing-parent")]
    [InlineData("file-as-parent")]
    [InlineData("cycle")]
    public void InvalidWorkspaceRelationshipsAreRejected(
        string scenario)
    {
        ManifestNode[] nodes = scenario switch
        {
            "duplicate-id" =>
            [
                new("same", null, "first.py", "file"),
                new("same", null, "second.py", "file")
            ],

            "missing-parent" =>
            [
                new("main", "missing", "main.py", "file")
            ],

            "file-as-parent" =>
            [
                new("main", null, "main.py", "file"),
                new("child", "main", "child.py", "file")
            ],

            "cycle" =>
            [
                new("a", "b", "folder_a", "folder"),
                new("b", "a", "folder_b", "folder")
            ],

            _ => throw new ArgumentOutOfRangeException(
                nameof(scenario))
        };

        var entries = new List<TestEntry>
        {
            Manifest(nodes)
        };

        switch (scenario)
        {
            case "duplicate-id":
                entries.Add(Text("source/first.py"));
                entries.Add(Text("source/second.py"));
                break;

            case "missing-parent":
                entries.Add(Text("source/main.py"));
                break;

            case "file-as-parent":
                entries.Add(Text("source/main.py"));
                entries.Add(Text("source/main.py/child.py"));
                break;

            case "cycle":
                entries.Add(Text("source/folder_a/"));
                entries.Add(Text("source/folder_b/"));
                break;
        }

        var archive = BuildArchive(entries);

        AssertRejected(archive);
    }

    [Fact]
    public void ExcessiveWorkspaceDepthIsRejected()
    {
        var nodes = new List<ManifestNode>();

        var entries = new List<TestEntry>();

        string? parentId = null;

        var path = "source/";

        // Existing domain maximum: 16 path segments.

        for (var index = 0; index < 17; index++)
        {
            var id = $"folder-{index}";

            var name = $"f{index}";

            nodes.Add(
                new ManifestNode(
                    id,
                    parentId,
                    name,
                    "folder"));

            path += name + "/";

            entries.Add(Text(path));

            parentId = id;
        }

        entries.Insert(
            0,
            Manifest(nodes.ToArray()));

        AssertRejected(BuildArchive(entries));
    }

    // --------------------------------------------
    // Manifest size boundaries
    // --------------------------------------------

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void ManifestSizeBoundaryIsEnforced(
        int extraBytes,
        bool shouldAccept)
    {
        const int maximumManifestBytes =
            1024 * 1024;

        var original = Manifest();

        var targetLength =
            maximumManifestBytes + extraBytes;

        // Trailing JSON whitespace is valid.
        // This isolates the manifest byte limit
        // from JSON syntax and node count.

        var bytes = new byte[targetLength];

        Array.Fill(bytes, (byte)' ');

        original.Content.CopyTo(bytes, 0);

        var archive = BuildArchive(
            new[]
            {
                new TestEntry(
                    "manifest.json",
                    bytes)
            });

        if (shouldAccept)
        {
            var result =
                new ZipSourceArchiveReader()
                    .Read(archive);

            Assert.Empty(result.Nodes);
        }
        else
        {
            AssertRejected(archive);
        }
    }

    // --------------------------------------------
    // Individual file size boundaries
    // --------------------------------------------

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void SourceFileSizeBoundaryIsEnforced(
        int extraBytes,
        bool shouldAccept)
    {
        var maximumFileBytes =
            checked((int)WorkspaceLimits.MaxFileBytes);

        var content =
            new string(
                'a',
                maximumFileBytes + extraBytes);

        var archive = BuildArchive(
            new TestEntry[]
            {
                Manifest(
                    new ManifestNode(
                        "main",
                        null,
                        "main.py",
                        "file")),

                Text(
                    "source/main.py",
                    content)
            });

        if (shouldAccept)
        {
            var result =
                new ZipSourceArchiveReader()
                    .Read(archive);

            Assert.Equal(
                content,
                result.GetNode("main").Content);
        }
        else
        {
            AssertRejected(archive);
        }
    }

    // --------------------------------------------
    // Entry count boundaries
    // --------------------------------------------

    [Fact]
    public void ExcessivePhysicalEntryCountIsRejected()
    {
        var nodes = Enumerable.Range(
                0,
                WorkspaceLimits.MaxArchiveEntries)
            .Select(index =>
                new ManifestNode(
                    $"file-{index}",
                    null,
                    $"file_{index}.py",
                    "file"))
            .ToArray();

        var entries = new List<TestEntry>
        {
            Manifest(nodes)
        };

        entries.AddRange(
            nodes.Select(
                node => Text(
                    "source/" + node.Name)));

        Assert.Equal(
            WorkspaceLimits.MaxArchiveEntries + 1,
            entries.Count);

        // Simulate metadata claiming that the archive
        // is within its permitted entry count.

        var archive = BuildArchive(
            entries,
            declaredEntryCount:
                WorkspaceLimits.MaxArchiveEntries);

        AssertRejected(archive);
    }

    [Fact]
    public void MaximumWorkspaceNodeCountIsAccepted()
    {
        var nodes = Enumerable.Range(
                0,
                WorkspaceLimits.MaxNodes)
            .Select(index =>
                WorkspaceNode.CreateFile(
                    $"file-{index}",
                    null,
                    $"file_{index}.py",
                    string.Empty))
            .ToArray();

        var workspace =
            WorkspaceSnapshot.Create(nodes);

        var archive =
            new ZipSourceArchiveWriter().Create(
                Guid.NewGuid(),
                workspace,
                Now);

        Assert.Equal(
            WorkspaceLimits.MaxArchiveEntries,
            archive.EntryCount);

        var reconstructed =
            new ZipSourceArchiveReader()
                .Read(archive);

        Assert.Equal(
            WorkspaceLimits.MaxNodes,
            reconstructed.Nodes.Count);

        foreach (var node in nodes)
        {
            Assert.Equal(
                node.Name,
                reconstructed.GetNode(node.Id).Name);

            Assert.Equal(
                string.Empty,
                reconstructed.GetNode(node.Id).Content);
        }
    }

    // --------------------------------------------
    // Total expanded archive size boundaries
    // --------------------------------------------

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void TotalExpandedSizeBoundaryIsEnforced(
        int extraBytes,
        bool shouldAccept)
    {
        var maximumFileBytes =
            checked((int)WorkspaceLimits.MaxFileBytes);

        var maximumExpandedBytes =
            (long)WorkspaceLimits.MaxExpandedArchiveBytes;

        var fileCount = checked(
            (int)(maximumExpandedBytes /
                  maximumFileBytes));

        var nodes = Enumerable.Range(0, fileCount)
            .Select(index =>
                new ManifestNode(
                    $"file-{index}",
                    null,
                    $"file_{index}.py",
                    "file"))
            .ToArray();

        var manifest = Manifest(nodes);

        var entries = new List<TestEntry>
        {
            manifest
        };

        var fullContent =
            new byte[maximumFileBytes];

        Array.Fill(
            fullContent,
            (byte)'a');

        var finalFileSize =
            maximumFileBytes -
            manifest.Content.Length +
            extraBytes;

        Assert.InRange(
            finalFileSize,
            1,
            maximumFileBytes);

        for (var index = 0;
             index < nodes.Length;
             index++)
        {
            var isLast =
                index == nodes.Length - 1;

            var content = isLast
                ? fullContent.AsSpan(
                    0,
                    finalFileSize).ToArray()
                : fullContent;

            // Store one file without compression.
            // This keeps the overall compression
            // ratio below the existing 100:1 limit.

            var compression = index == 0
                ? CompressionLevel.NoCompression
                : CompressionLevel.Optimal;

            entries.Add(
                new TestEntry(
                    "source/" + nodes[index].Name,
                    content,
                    compression));
        }

        Assert.Equal(
            maximumExpandedBytes + extraBytes,
            entries.Sum(
                entry => entry.Content.LongLength));

        var archive = BuildArchive(
            entries,
            declaredExpandedSize:
                maximumExpandedBytes);

        if (shouldAccept)
        {
            var reconstructed =
                new ZipSourceArchiveReader()
                    .Read(archive);

            Assert.Equal(
                fileCount,
                reconstructed.Nodes.Count);

            var totalSourceBytes =
                reconstructed.Nodes.Sum(
                    node => (long)Encoding.UTF8
                        .GetByteCount(node.Content!));

            Assert.Equal(
                maximumExpandedBytes -
                    manifest.Content.LongLength,
                totalSourceBytes);
        }
        else
        {
            AssertRejected(archive);
        }
    }

    // --------------------------------------------
    // Production writer storage budgets
    // --------------------------------------------

    [Fact]
    public void WriterRejectsExpandedSizeIncludingManifest()
    {
        var maximumFileBytes =
            checked((int)WorkspaceLimits.MaxFileBytes);

        var fileCount = checked(
            (int)(WorkspaceLimits.MaxSourceContentBytes /
                  maximumFileBytes));

        var content =
            new string(
                'a',
                maximumFileBytes);

        var nodes = Enumerable.Range(0, fileCount)
            .Select(index =>
                WorkspaceNode.CreateFile(
                    $"file-{index}",
                    null,
                    $"file_{index}.py",
                    content))
            .ToArray();

        // Source contents alone satisfy the domain
        // quota, but the manifest adds extra bytes.

        var workspace =
            WorkspaceSnapshot.Create(nodes);

        var writer =
            new ZipSourceArchiveWriter();

        Assert.Throws<InvalidDataException>(
            () => writer.Create(
                Guid.NewGuid(),
                workspace,
                Now));
    }

    [Fact]
    public void WriterRejectsOversizedCompressedArchive()
    {
        const int fileCount = 6;

        var maximumFileBytes =
            checked((int)WorkspaceLimits.MaxFileBytes);

        var random = new Random(42);

        var nodes =
            new List<WorkspaceNode>();

        var bytes =
            new byte[maximumFileBytes];

        var characters =
            new char[maximumFileBytes];

        for (var index = 0;
             index < fileCount;
             index++)
        {
            random.NextBytes(bytes);

            for (var position = 0;
                 position < bytes.Length;
                 position++)
            {
                // Deterministic printable ASCII.
                // High-entropy text compresses poorly.

                characters[position] =
                    (char)(33 + bytes[position] % 94);
            }

            nodes.Add(
                WorkspaceNode.CreateFile(
                    $"file-{index}",
                    null,
                    $"file_{index}.py",
                    new string(characters)));
        }

        var workspace =
            WorkspaceSnapshot.Create(nodes);

        var writer =
            new ZipSourceArchiveWriter();

        Assert.Throws<InvalidDataException>(
            () => writer.Create(
                Guid.NewGuid(),
                workspace,
                Now));
    }

    [Fact]
    public void HighlyCompressibleSourceSurvivesSecureReader()
    {
        var content =
            new string(
                'x',
                checked((int)WorkspaceLimits.MaxFileBytes));

        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.py",
                    content)
            });

        var archive =
            new ZipSourceArchiveWriter().Create(
                Guid.NewGuid(),
                workspace,
                Now);

        Assert.True(
            archive.UncompressedSizeBytes <=
            archive.CompressedSizeBytes *
                (long)WorkspaceLimits.MaxCompressionRatio);

        Assert.True(
            archive.CompressedSizeBytes <=
            WorkspaceLimits.MaxCompressedArchiveBytes);

        var reconstructed =
            new ZipSourceArchiveReader()
                .Read(archive);

        Assert.Equal(
            content,
            reconstructed.GetNode("main").Content);
    }
}
