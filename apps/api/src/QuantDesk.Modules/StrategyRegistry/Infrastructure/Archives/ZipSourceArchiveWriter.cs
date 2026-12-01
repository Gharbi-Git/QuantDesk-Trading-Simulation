
using System.IO.Compression;
using System.Text.Json;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

public sealed class ZipSourceArchiveWriter
    : ISourceArchiveWriter
{
    private sealed record ArchiveItem(
        string Path,
        byte[] Content,
        bool IsDirectory);

    private static readonly JsonSerializerOptions ManifestOptions =
        new()
        {
            WriteIndented = false,

            DefaultIgnoreCondition =
                System.Text.Json.Serialization
                    .JsonIgnoreCondition.Never
        };

    public SourceArchive Create(
        Guid projectId,
        WorkspaceSnapshot workspace,
        DateTime utcNow)
    {
        if (projectId == Guid.Empty)
        {
            throw new ArgumentException(
                "A valid project identifier is required.",
                nameof(projectId));
        }

        ArgumentNullException.ThrowIfNull(workspace);

        if (utcNow.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException(
                "The archive timestamp must be UTC.",
                nameof(utcNow));
        }

        // Resolve workspace paths and order them
        // independently of the original node order.

        var orderedNodes = workspace.Nodes
            .Select(node => new
            {
                Node = node,
                Path = workspace.GetPath(node.Id)
            })
            .OrderBy(
                item => item.Path,
                StringComparer.Ordinal)
            .ToArray();

        var manifestNodes = orderedNodes
            .Select(item =>
                new SourceArchiveManifestNode(
                    item.Node.Id,
                    item.Node.ParentId,
                    item.Node.Name,
                    item.Node.IsFolder
                        ? SourceArchiveFormat.FolderKind
                        : SourceArchiveFormat.FileKind))
            .ToArray();

        var manifest = new SourceArchiveManifest(
            SourceArchiveFormat.Version,
            manifestNodes);

        var manifestBytes =
            JsonSerializer.SerializeToUtf8Bytes(
                manifest,
                ManifestOptions);

        if (manifestBytes.Length >
            SourceArchiveFormat.MaxManifestBytes)
        {
            throw new InvalidDataException(
                "The source archive manifest exceeds its size limit.");
        }

        var items = new List<ArchiveItem>(
            orderedNodes.Length + 1)
        {
            new(
                SourceArchiveFormat.ManifestPath,
                manifestBytes,
                false)
        };

        long expandedSize =
            manifestBytes.LongLength;

        foreach (var item in orderedNodes)
        {
            var archivePath =
                SourceArchiveFormat.SourcePrefix +
                item.Path;

            if (item.Node.IsFolder)
            {
                items.Add(
                    new ArchiveItem(
                        archivePath + "/",
                        Array.Empty<byte>(),
                        true));

                continue;
            }

            var content =
                SourceArchiveFormat.StrictUtf8.GetBytes(
                    item.Node.Content
                    ?? throw new InvalidOperationException(
                        "A workspace file must contain text."));

            if (content.LongLength >
                WorkspaceLimits.MaxFileBytes)
            {
                throw new InvalidDataException(
                    "A source file exceeds its size limit.");
            }

            expandedSize = checked(
                expandedSize + content.LongLength);

            if (expandedSize >
                WorkspaceLimits.MaxExpandedArchiveBytes)
            {
                throw new InvalidDataException(
                    "The expanded source archive exceeds its size limit.");
            }

            items.Add(
                new ArchiveItem(
                    archivePath,
                    content,
                    false));
        }

        if (items.Count >
            WorkspaceLimits.MaxArchiveEntries)
        {
            throw new InvalidDataException(
                "The source archive contains too many entries.");
        }

        // Prefer ordinary compressed ZIP entries.

        var archiveBytes = BuildZip(
            items,
            new HashSet<string>(
                StringComparer.Ordinal));

        // Highly repetitive but legitimate source code
        // may exceed the permitted compression ratio.
        //
        // Select a deterministic subset of entries to
        // store without compression rather than rejecting
        // otherwise valid source code immediately.

        if (!HasValidCompressionRatio(
                expandedSize,
                archiveBytes.LongLength))
        {
            var storedEntries =
                SelectStoredEntries(
                    items,
                    expandedSize);

            archiveBytes = BuildZip(
                items,
                storedEntries);
        }

        if (archiveBytes.LongLength >
            WorkspaceLimits.MaxCompressedArchiveBytes)
        {
            throw new InvalidDataException(
                "The compressed source archive exceeds its size limit.");
        }

        if (!HasValidCompressionRatio(
                expandedSize,
                archiveBytes.LongLength))
        {
            throw new InvalidDataException(
                "The source archive exceeds its compression ratio limit.");
        }

        // The domain entity owns the digest,
        // immutable content and metadata invariants.

        return SourceArchive.CreateFromValidatedArchive(
            projectId,
            archiveBytes,
            expandedSize,
            items.Count,
            utcNow);
    }

    private static byte[] BuildZip(
        IReadOnlyList<ArchiveItem> items,
        IReadOnlySet<string> storedEntries)
    {
        using var buffer = new MemoryStream();

        using (var archive = new ZipArchive(
                   buffer,
                   ZipArchiveMode.Create,
                   leaveOpen: true,
                   entryNameEncoding:
                       SourceArchiveFormat.StrictUtf8))
        {
            foreach (var item in items)
            {
                var compressionLevel =
                    item.IsDirectory ||
                    storedEntries.Contains(item.Path)
                        ? CompressionLevel.NoCompression
                        : CompressionLevel.Optimal;

                var entry = archive.CreateEntry(
                    item.Path,
                    compressionLevel);

                // Exclude machine-specific timestamps
                // and filesystem permissions.

                entry.LastWriteTime =
                    SourceArchiveFormat.EntryTimestamp;

                entry.ExternalAttributes = 0;

                if (item.IsDirectory)
                {
                    continue;
                }

                using var stream = entry.Open();

                stream.Write(item.Content);
            }
        }

        return buffer.ToArray();
    }

    private static bool HasValidCompressionRatio(
        long expandedSize,
        long compressedSize)
    {
        if (compressedSize <= 0)
        {
            return false;
        }

        return expandedSize <=
            compressedSize *
                (long)WorkspaceLimits.MaxCompressionRatio;
    }

    private static IReadOnlySet<string>
        SelectStoredEntries(
            IReadOnlyList<ArchiveItem> items,
            long expandedSize)
    {
        var selected = new HashSet<string>(
            StringComparer.Ordinal);

        // Ceiling division determines the minimum
        // archive size required by the ratio limit.

        var ratio =
            (long)WorkspaceLimits.MaxCompressionRatio;

        var minimumStoredBytes =
            (expandedSize + ratio - 1) / ratio;

        long selectedBytes = 0;

        // Prefer larger entries to reduce the number
        // of entries that need to be stored.

        var candidates = items
            .Where(item =>
                !item.IsDirectory &&
                item.Content.Length > 0)
            .OrderByDescending(
                item => item.Content.LongLength)
            .ThenBy(
                item => item.Path,
                StringComparer.Ordinal);

        foreach (var candidate in candidates)
        {
            selected.Add(candidate.Path);

            selectedBytes +=
                candidate.Content.LongLength;

            if (selectedBytes >= minimumStoredBytes)
            {
                break;
            }
        }

        return selected;
    }
}
