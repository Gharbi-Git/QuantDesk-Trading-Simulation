
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ZipSourceArchiveWriterTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static WorkspaceNode[] CreateNodes()
    {
        return
        [
            WorkspaceNode.CreateFile(
                "main",
                null,
                "main.py",
                "print('QuantDesk')\n"),

            WorkspaceNode.CreateFolder(
                "models",
                null,
                "models"),

            WorkspaceNode.CreateFile(
                "pricing",
                "models",
                "pricing.py",
                "def price():\n    return 100.0\n")
        ];
    }

    private static byte[] ReadEntry(
        ZipArchiveEntry entry)
    {
        using var input = entry.Open();

        using var output = new MemoryStream();

        input.CopyTo(output);

        return output.ToArray();
    }

    [Fact]
    public void ArchiveContainsManifestAndSourceEntries()
    {
        var workspace =
            WorkspaceSnapshot.Create(CreateNodes());

        var projectId = Guid.NewGuid();

        var writer = new ZipSourceArchiveWriter();

        var result = writer.Create(
            projectId,
            workspace,
            Now);

        Assert.Equal(projectId, result.ProjectId);

        Assert.Equal("1.0", result.FormatVersion);

        Assert.Equal(4, result.EntryCount);

        Assert.Equal(Now, result.CreatedAtUtc);

        Assert.True(result.VerifyIntegrity());

        using var buffer =
            new MemoryStream(
                result.GetVerifiedContent());

        using var archive =
            new ZipArchive(
                buffer,
                ZipArchiveMode.Read);

        var expectedEntries = new[]
        {
            "manifest.json",
            "source/main.py",
            "source/models/",
            "source/models/pricing.py"
        };

        Assert.Equal(
            expectedEntries,
            archive.Entries
                .Select(entry => entry.FullName)
                .ToArray());

        var manifestEntry =
            archive.GetEntry("manifest.json");

        Assert.NotNull(manifestEntry);

        using var manifest =
            JsonDocument.Parse(
                ReadEntry(manifestEntry!));

        var root = manifest.RootElement;

        Assert.Equal(
            "1.0",
            root.GetProperty("formatVersion")
                .GetString());

        var nodes = root.GetProperty("nodes")
            .EnumerateArray()
            .ToArray();

        Assert.Equal(3, nodes.Length);

        Assert.Equal(
            "main",
            nodes[0].GetProperty("id").GetString());

        Assert.Equal(
            JsonValueKind.Null,
            nodes[0].GetProperty("parentId").ValueKind);

        Assert.Equal(
            "file",
            nodes[0].GetProperty("kind").GetString());

        Assert.Equal(
            "models",
            nodes[1].GetProperty("id").GetString());

        Assert.Equal(
            "folder",
            nodes[1].GetProperty("kind").GetString());

        Assert.Equal(
            "pricing",
            nodes[2].GetProperty("id").GetString());

        Assert.Equal(
            "models",
            nodes[2].GetProperty("parentId").GetString());

        Assert.Equal(
            "pricing.py",
            nodes[2].GetProperty("name").GetString());

        Assert.False(
            root.TryGetProperty("projectId", out _));

        Assert.False(
            root.TryGetProperty("ownerUserId", out _));

        Assert.All(
            nodes,
            node =>
                Assert.False(
                    node.TryGetProperty("content", out _)));

        var source = archive.GetEntry(
            "source/models/pricing.py");

        Assert.NotNull(source);

        Assert.Equal(
            "def price():\n    return 100.0\n",
            Encoding.UTF8.GetString(
                ReadEntry(source!)));
    }

    [Fact]
    public void IdenticalWorkspaceProducesIdenticalArchiveBytes()
    {
        var nodes = CreateNodes();

        var firstWorkspace =
            WorkspaceSnapshot.Create(nodes);

        var secondWorkspace =
            WorkspaceSnapshot.Create(
                nodes.Reverse());

        var writer = new ZipSourceArchiveWriter();

        var first = writer.Create(
            Guid.NewGuid(),
            firstWorkspace,
            Now);

        var second = writer.Create(
            Guid.NewGuid(),
            secondWorkspace,
            Now.AddHours(1));

        // Database entity identifiers and creation
        // timestamps are not part of archive bytes.

        Assert.NotEqual(first.Id, second.Id);

        Assert.NotEqual(
            first.CreatedAtUtc,
            second.CreatedAtUtc);

        Assert.Equal(
            first.Digest,
            second.Digest);

        Assert.Equal(
            first.GetVerifiedContent(),
            second.GetVerifiedContent());
    }

    [Fact]
    public void UnicodeSourceContentIsPreservedWithoutBom()
    {
        const string source =
            "# Analyse financière — Δ, σ, €\r\n" +
            "message = '你好'\r\n";

        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "analysis",
                    null,
                    "analyse_é.py",
                    source)
            });

        var writer = new ZipSourceArchiveWriter();

        var result = writer.Create(
            Guid.NewGuid(),
            workspace,
            Now);

        using var buffer =
            new MemoryStream(
                result.GetVerifiedContent());

        using var archive =
            new ZipArchive(
                buffer,
                ZipArchiveMode.Read);

        var entry = archive.GetEntry(
            "source/analyse_é.py");

        Assert.NotNull(entry);

        var bytes = ReadEntry(entry!);

        Assert.Equal(
            Encoding.UTF8.GetBytes(source),
            bytes);

        Assert.False(
            bytes.AsSpan().StartsWith(
                Encoding.UTF8.GetPreamble()));

        Assert.Equal(
            source,
            Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void EmptyFoldersAndEmptyFilesArePreserved()
    {
        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFolder(
                    "empty-folder",
                    null,
                    "empty_folder"),

                WorkspaceNode.CreateFile(
                    "empty-file",
                    null,
                    "empty.py",
                    "")
            });

        var result =
            new ZipSourceArchiveWriter().Create(
                Guid.NewGuid(),
                workspace,
                Now);

        using var buffer =
            new MemoryStream(
                result.GetVerifiedContent());

        using var archive =
            new ZipArchive(
                buffer,
                ZipArchiveMode.Read);

        Assert.Equal(3, archive.Entries.Count);

        var folder = archive.GetEntry(
            "source/empty_folder/");

        var file = archive.GetEntry(
            "source/empty.py");

        Assert.NotNull(folder);

        Assert.NotNull(file);

        Assert.Equal(0L, folder!.Length);

        Assert.Equal(0L, file!.Length);

        Assert.Empty(ReadEntry(file));
    }

    [Fact]
    public void HighlyCompressibleSourceRespectsArchiveRatio()
    {
        var source =
            new string('a', 1024 * 1024);

        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "repetitive",
                    null,
                    "repetitive.py",
                    source)
            });

        var writer = new ZipSourceArchiveWriter();

        var result = writer.Create(
            Guid.NewGuid(),
            workspace,
            Now);

        Assert.True(
            result.UncompressedSizeBytes <=
            result.CompressedSizeBytes *
                (long)WorkspaceLimits.MaxCompressionRatio);

        Assert.True(
            result.CompressedSizeBytes <=
            WorkspaceLimits.MaxCompressedArchiveBytes);

        Assert.True(result.VerifyIntegrity());

        using var buffer =
            new MemoryStream(
                result.GetVerifiedContent());

        using var archive =
            new ZipArchive(
                buffer,
                ZipArchiveMode.Read);

        var entry = archive.GetEntry(
            "source/repetitive.py");

        Assert.NotNull(entry);

        Assert.Equal(
            source,
            Encoding.UTF8.GetString(
                ReadEntry(entry!)));

        // Selective storage is deterministic too.

        var repeated = writer.Create(
            Guid.NewGuid(),
            workspace,
            Now.AddMinutes(1));

        Assert.Equal(
            result.GetVerifiedContent(),
            repeated.GetVerifiedContent());
    }

    [Fact]
    public void ArchiveMetadataMatchesActualZipContents()
    {
        var workspace =
            WorkspaceSnapshot.Create(CreateNodes());

        var result =
            new ZipSourceArchiveWriter().Create(
                Guid.NewGuid(),
                workspace,
                Now);

        var bytes = result.GetVerifiedContent();

        using var buffer = new MemoryStream(bytes);

        using var archive =
            new ZipArchive(
                buffer,
                ZipArchiveMode.Read);

        Assert.Equal(
            bytes.LongLength,
            result.CompressedSizeBytes);

        Assert.Equal(
            archive.Entries.Count,
            result.EntryCount);

        Assert.Equal(
            archive.Entries.Sum(
                entry => entry.Length),
            result.UncompressedSizeBytes);

        Assert.StartsWith(
            "sha256:",
            result.Digest);

        Assert.Equal(71, result.Digest.Length);

        Assert.True(result.VerifyIntegrity());
    }

    [Fact]
    public void EmptyWorkspaceProducesManifestOnly()
    {
        var workspace = WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());

        var result =
            new ZipSourceArchiveWriter().Create(
                Guid.NewGuid(),
                workspace,
                Now);

        using var buffer =
            new MemoryStream(
                result.GetVerifiedContent());

        using var archive =
            new ZipArchive(
                buffer,
                ZipArchiveMode.Read);

        var entry = Assert.Single(
            archive.Entries);

        Assert.Equal(
            "manifest.json",
            entry.FullName);

        using var manifest =
            JsonDocument.Parse(
                ReadEntry(entry));

        Assert.Equal(
            0,
            manifest.RootElement
                .GetProperty("nodes")
                .GetArrayLength());

        Assert.Equal(
            1,
            result.EntryCount);
    }

    [Fact]
    public void EmptyProjectIdIsRejected()
    {
        var workspace =
            WorkspaceSnapshot.Create(CreateNodes());

        var writer = new ZipSourceArchiveWriter();

        Assert.Throws<ArgumentException>(
            () => writer.Create(
                Guid.Empty,
                workspace,
                Now));
    }

    [Fact]
    public void NonUtcArchiveTimestampIsRejected()
    {
        var workspace =
            WorkspaceSnapshot.Create(CreateNodes());

        var writer = new ZipSourceArchiveWriter();

        var unspecified =
            DateTime.SpecifyKind(
                Now,
                DateTimeKind.Unspecified);

        Assert.Throws<ArgumentException>(
            () => writer.Create(
                Guid.NewGuid(),
                workspace,
                unspecified));
    }
}
