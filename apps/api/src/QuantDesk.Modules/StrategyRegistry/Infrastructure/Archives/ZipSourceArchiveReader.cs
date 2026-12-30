
using System.IO.Compression;
using System.Text.Json;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

public sealed class ZipSourceArchiveReader
    : ISourceArchiveReader
{
    public WorkspaceSnapshot Read(SourceArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);

        try
        {
            return ReadCore(archive);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception exception)
            when (exception is JsonException
                or ArgumentException
                or InvalidOperationException
                or IOException
                or NotSupportedException)
        {
            throw new InvalidDataException(
                "The source archive is invalid.",
                exception);
        }
    }

    private static WorkspaceSnapshot ReadCore(
        SourceArchive archive)
    {
        ValidateArchiveMetadata(archive);

        var bytes = archive.GetVerifiedContent();

        if (bytes.LongLength != archive.CompressedSizeBytes)
        {
            throw new InvalidDataException(
                "The archive binary length does not match its metadata.");
        }
        var checksums = ZipSourceArchiveStructure.Validate(
            bytes,
            archive.EntryCount);

        using var buffer = new MemoryStream(
            bytes,
            writable: false);

        using var zip = new ZipArchive(
            buffer,
            ZipArchiveMode.Read,
            leaveOpen: false,
            entryNameEncoding: SourceArchiveFormat.StrictUtf8);

        var entries = InspectEntries(zip, archive);

        if (!entries.TryGetValue(
                SourceArchiveFormat.ManifestPath,
                out var manifestEntry))
        {
            throw new InvalidDataException(
                "The source archive manifest is missing.");
        }

        var manifestBytes = ReadEntry(
            manifestEntry,
            SourceArchiveFormat.MaxManifestBytes,
            checksums[manifestEntry.FullName]);

        var manifest = ParseManifest(manifestBytes, archive.FormatVersion);

        // Validate the complete logical tree before
        // reading any source file contents.

        var skeleton = CreateSkeleton(manifest);
        ValidateEntrySet(
            skeleton,
            entries,
            checksums);

        var reconstructedNodes =
            new List<WorkspaceNode>(
                skeleton.Nodes.Count);

        foreach (var node in skeleton.Nodes)
        {
            if (node.IsFolder)
            {
                reconstructedNodes.Add(
                    WorkspaceNode.CreateFolder(
                        node.Id,
                        node.ParentId,
                        node.Name));

                continue;
            }

            var entryPath =
                SourceArchiveFormat.SourcePrefix +
                skeleton.GetPath(node.Id);

            var contentBytes = ReadEntry(
                entries[entryPath],
                WorkspaceLimits.MaxFileBytes,
                checksums[entryPath]);

            // Do not normalize line endings or
            // silently replace invalid UTF-8.

            if (node.IsBinary)
            {
                reconstructedNodes.Add(WorkspaceNode.CreateBinaryFile(node.Id, node.ParentId, node.Name, contentBytes));
                continue;
            }
            var content =
                SourceArchiveFormat.StrictUtf8
                    .GetString(contentBytes);

            reconstructedNodes.Add(
                WorkspaceNode.CreateFile(
                    node.Id,
                    node.ParentId,
                    node.Name,
                    content));
        }

        // Reapply all domain invariants, including
        // aggregate source content quotas.

        return WorkspaceSnapshot.Create(
            reconstructedNodes);
    }

    private static void ValidateArchiveMetadata(
        SourceArchive archive)
    {
        if (!SourceArchive.IsSupportedFormat(archive.FormatVersion))
        {
            throw new InvalidDataException(
                "Unsupported source archive format version.");
        }

        if (archive.CompressedSizeBytes <= 0 ||
            archive.CompressedSizeBytes >
                WorkspaceLimits.MaxCompressedArchiveBytes)
        {
            throw new InvalidDataException(
                "Invalid compressed archive size.");
        }

        if (archive.UncompressedSizeBytes <= 0 ||
            archive.UncompressedSizeBytes >
                WorkspaceLimits.MaxExpandedArchiveBytes)
        {
            throw new InvalidDataException(
                "Invalid expanded archive size.");
        }

        if (archive.EntryCount <= 0 ||
            archive.EntryCount >
                WorkspaceLimits.MaxArchiveEntries)
        {
            throw new InvalidDataException(
                "Invalid source archive entry count.");
        }

        if (archive.UncompressedSizeBytes >
            archive.CompressedSizeBytes *
                (long)WorkspaceLimits.MaxCompressionRatio)
        {
            throw new InvalidDataException(
                "The archive compression ratio exceeds its limit.");
        }

        if (!archive.VerifyIntegrity())
        {
            throw new InvalidDataException(
                "The source archive failed integrity verification.");
        }
    }

    private static Dictionary<string, ZipArchiveEntry>
        InspectEntries(
            ZipArchive zip,
            SourceArchive archive)
    {
        if (zip.Entries.Count != archive.EntryCount ||
            zip.Entries.Count >
                WorkspaceLimits.MaxArchiveEntries)
        {
            throw new InvalidDataException(
                "ZIP entry count does not match archive metadata.");
        }

        var entries =
            new Dictionary<string, ZipArchiveEntry>(
                StringComparer.Ordinal);

        long expandedSize = 0;

        foreach (var entry in zip.Entries)
        {
            if (!entries.TryAdd(
                    entry.FullName,
                    entry))
            {
                throw new InvalidDataException(
                    "Duplicate ZIP entry name.");
            }

            // Our writer emits zero external attributes.
            // Reject filesystem-specific attributes,
            // including symbolic link representations.

            if (entry.ExternalAttributes != 0)
            {
                throw new InvalidDataException(
                    "Unsupported ZIP external attributes.");
            }

            var isManifest = string.Equals(
                entry.FullName,
                SourceArchiveFormat.ManifestPath,
                StringComparison.Ordinal);

            if (!isManifest &&
                !entry.FullName.StartsWith(
                    SourceArchiveFormat.SourcePrefix,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "Unexpected ZIP entry namespace.");
            }

            var isDirectory =
                entry.FullName.EndsWith(
                    "/",
                    StringComparison.Ordinal);

            if (isDirectory && entry.Length != 0)
            {
                throw new InvalidDataException(
                    "A directory entry must not contain source bytes.");
            }

            var maximumLength = isManifest
                ? SourceArchiveFormat.MaxManifestBytes
                : WorkspaceLimits.MaxFileBytes;

            if (entry.Length < 0 ||
                entry.Length > maximumLength)
            {
                throw new InvalidDataException(
                    "A ZIP entry exceeds its expanded size limit.");
            }

            if (entry.CompressedLength < 0 ||
                entry.CompressedLength >
                    archive.CompressedSizeBytes)
            {
                throw new InvalidDataException(
                    "Invalid compressed ZIP entry size.");
            }

            expandedSize = checked(
                expandedSize + entry.Length);

            if (expandedSize >
                WorkspaceLimits.MaxExpandedArchiveBytes)
            {
                throw new InvalidDataException(
                    "The ZIP exceeds its expanded size limit.");
            }
        }

        if (expandedSize !=
            archive.UncompressedSizeBytes)
        {
            throw new InvalidDataException(
                "Expanded ZIP size does not match archive metadata.");
        }

        return entries;
    }

    private static byte[] ReadEntry(
    ZipArchiveEntry entry,
    long maximumBytes,
    uint expectedCrc32)
{
    if (entry.Length < 0 ||
        entry.Length > maximumBytes ||
        entry.Length > int.MaxValue)
    {
        throw new InvalidDataException(
            "The ZIP entry exceeds its read limit.");
    }

    var bytes = new byte[(int)entry.Length];

    using var stream = entry.Open();

    stream.ReadExactly(bytes);

    if (stream.ReadByte() != -1)
    {
        throw new InvalidDataException(
            "The ZIP entry contains unexpected additional bytes.");
    }

    var actualCrc32 =
        ZipSourceArchiveStructure.ComputeCrc32(bytes);

    if (actualCrc32 != expectedCrc32)
    {
        throw new InvalidDataException(
            "ZIP entry CRC32 verification failed.");
    }

    return bytes;
}
    private static SourceArchiveManifest ParseManifest(
        byte[] manifestBytes, string expectedVersion)
    {
        using var document = JsonDocument.Parse(
            manifestBytes,
            new JsonDocumentOptions
            {
                AllowTrailingCommas = false,

                CommentHandling =
                    JsonCommentHandling.Disallow,

                MaxDepth = 8
            });

        var root = RequireExactProperties(
            document.RootElement,
            "formatVersion",
            "nodes");

        var version = RequireString(
            root["formatVersion"]);

        if (!string.Equals(
                version,
                expectedVersion,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Unsupported manifest format version.");
        }

        var nodesElement = root["nodes"];

        if (nodesElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException(
                "Manifest nodes must be an array.");
        }

        if (nodesElement.GetArrayLength() >
            WorkspaceLimits.MaxNodes)
        {
            throw new InvalidDataException(
                "The manifest contains too many nodes.");
        }

        var nodes =
            new List<SourceArchiveManifestNode>(
                nodesElement.GetArrayLength());

        foreach (var nodeElement in
                 nodesElement.EnumerateArray())
        {
            var properties = RequireExactProperties(
                nodeElement,
                "id",
                "parentId",
                "name",
                "kind");

            var id = RequireString(
                properties["id"]);

            var parentIdElement =
                properties["parentId"];

            var parentId =
                parentIdElement.ValueKind ==
                    JsonValueKind.Null
                    ? null
                    : RequireString(parentIdElement);

            var name = RequireString(
                properties["name"]);

            var kind = RequireString(
                properties["kind"]);

            if (kind != SourceArchiveFormat.FileKind &&
                kind != SourceArchiveFormat.FolderKind &&
                !(version == SourceArchive.NativeFormatVersion && kind == SourceArchiveFormat.BinaryKind))
            {
                throw new InvalidDataException(
                    "Unsupported manifest node kind.");
            }

            nodes.Add(
                new SourceArchiveManifestNode(
                    id,
                    parentId,
                    name,
                    kind));
        }

        if (version == SourceArchive.NativeFormatVersion && !nodes.Any(n => n.Kind == SourceArchiveFormat.BinaryKind))
            throw new InvalidDataException("Native archive must contain at least one binary file.");
        return new SourceArchiveManifest(
            version,
            nodes.AsReadOnly());
    }

    private static Dictionary<string, JsonElement>
        RequireExactProperties(
            JsonElement element,
            params string[] expectedProperties)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(
                "A manifest JSON object was expected.");
        }

        var expected = new HashSet<string>(
            expectedProperties,
            StringComparer.Ordinal);

        var actual =
            new Dictionary<string, JsonElement>(
                StringComparer.Ordinal);

        foreach (var property in
                 element.EnumerateObject())
        {
            if (!expected.Contains(property.Name))
            {
                throw new InvalidDataException(
                    "Unknown manifest property.");
            }

            if (!actual.TryAdd(
                    property.Name,
                    property.Value))
            {
                throw new InvalidDataException(
                    "Duplicate manifest property.");
            }
        }

        if (actual.Count != expected.Count)
        {
            throw new InvalidDataException(
                "A required manifest property is missing.");
        }

        return actual;
    }

    private static string RequireString(
        JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException(
                "A manifest string value was expected.");
        }

        return element.GetString()
            ?? throw new InvalidDataException(
                "A manifest string value is missing.");
    }

    private static WorkspaceSnapshot CreateSkeleton(
        SourceArchiveManifest manifest)
    {
        var nodes = manifest.Nodes.Select(
            node =>
                node.Kind == SourceArchiveFormat.FolderKind
                    ? WorkspaceNode.CreateFolder(
                        node.Id,
                        node.ParentId,
                        node.Name)
                    : node.Kind == SourceArchiveFormat.BinaryKind
                    ? WorkspaceNode.CreateBinaryFile(node.Id, node.ParentId, node.Name, Array.Empty<byte>())
                    : WorkspaceNode.CreateFile(
                        node.Id,
                        node.ParentId,
                        node.Name,
                        string.Empty));

        return WorkspaceSnapshot.Create(nodes);
    }

    private static void ValidateEntrySet(
    WorkspaceSnapshot workspace,
    IReadOnlyDictionary<string, ZipArchiveEntry>
        entries,
    IReadOnlyDictionary<string, uint> checksums)
    {
        var expectedPaths = new HashSet<string>(
            StringComparer.Ordinal)
        {
            SourceArchiveFormat.ManifestPath
        };

        foreach (var node in workspace.Nodes)
        {
            var path =
                SourceArchiveFormat.SourcePrefix +
                workspace.GetPath(node.Id);

            if (node.IsFolder)
            {
                path += "/";
            }

            if (!expectedPaths.Add(path))
            {
                throw new InvalidDataException(
                    "Duplicate expected workspace path.");
            }
        }

        // ZIP contents must correspond exactly to
        // the validated logical workspace.

        if (!expectedPaths.SetEquals(entries.Keys))
        {
            throw new InvalidDataException(
                "ZIP entries do not match the workspace manifest.");
        }

        foreach (var node in workspace.Nodes)
        {
            if (!node.IsFolder)
            {
                continue;
            }

            var path =
                SourceArchiveFormat.SourcePrefix +
                workspace.GetPath(node.Id) +
                "/";

            // Verify even empty directory streams.

            ReadEntry(
    entries[path],
    0,
    checksums[path]);
        }
    }
}
