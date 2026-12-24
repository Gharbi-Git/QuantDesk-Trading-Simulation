using System.IO.Compression;
using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

/// Plain project ZIP export/import. Never extracts user archives onto disk.
/// Import intentionally accepts a bounded portable ZIP subset, not arbitrary
/// ZIP64/encrypted archives, links, data descriptors or extra fields.
public static class ResearchProjectZipCodec
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static byte[] Export(WorkspaceSnapshot workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var ordered = workspace.Nodes.OrderBy(n => workspace.GetPath(n.Id), StringComparer.Ordinal).ToArray();
        byte[] Build(CompressionLevel level)
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true, Utf8))
            {
                foreach (var node in ordered)
                {
                    var entry = zip.CreateEntry(workspace.GetPath(node.Id) + (node.IsFolder ? "/" : ""),
                        node.IsFolder ? CompressionLevel.NoCompression : level);
                    entry.LastWriteTime = SourceArchiveFormat.EntryTimestamp;
                    entry.ExternalAttributes = 0;
                    if (node.IsFile)
                    {
                        using var stream = entry.Open();
                        stream.Write(node.GetFileBytes());
                    }
                }
            }
            return buffer.ToArray();
        }

        var result = Build(CompressionLevel.Optimal);
        if (workspace.TotalContentBytes > result.LongLength * WorkspaceLimits.MaxCompressionRatio)
            result = Build(CompressionLevel.NoCompression);
        if (result.Length > WorkspaceLimits.MaxCompressedArchiveBytes)
            throw new InvalidDataException("Project ZIP exceeds the 8 MiB transfer limit.");
        return result;
    }

    public static WorkspaceSnapshot Import(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length is < 22 or > WorkspaceLimits.MaxCompressedArchiveBytes)
            throw new InvalidDataException("Invalid ZIP size.");
        using var stream = new MemoryStream(bytes, writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, false, Utf8);
        if (zip.Entries.Count == 0 && bytes.AsSpan().SequenceEqual(new byte[] {
            0x50, 0x4b, 0x05, 0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }))
            return WorkspaceSnapshot.Create([]);
        if (zip.Entries.Count is < 1 or > WorkspaceLimits.MaxNodes)
            throw new InvalidDataException("Invalid ZIP entry count.");
        var checksums = ZipSourceArchiveStructure.Validate(bytes, zip.Entries.Count, portableProjectZip: true);

        long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length < 0 || entry.Length > WorkspaceLimits.MaxFileBytes)
                throw new InvalidDataException("File exceeds the 2 MiB limit.");
            expanded = checked(expanded + entry.Length);
            if (expanded > WorkspaceLimits.MaxSourceContentBytes ||
                expanded > bytes.LongLength * WorkspaceLimits.MaxCompressionRatio)
                throw new InvalidDataException("Expanded ZIP exceeds its limits.");
        }

        var nodes = new Dictionary<string, WorkspaceNode>(StringComparer.Ordinal);
        var declared = new HashSet<string>(StringComparer.Ordinal);
        string? EnsureParent(string path)
        {
            var slash = path.LastIndexOf('/');
            return slash < 0 ? null : EnsureFolder(path[..slash]).Id;
        }
        WorkspaceNode EnsureFolder(string path)
        {
            WorkspacePathRules.ValidateRelativePath(path);
            if (nodes.TryGetValue(path, out var existing))
            {
                if (!existing.IsFolder) throw new InvalidDataException("A ZIP file overlaps a folder.");
                return existing;
            }
            var parent = EnsureParent(path);
            var folder = WorkspaceNode.CreateFolder(Guid.NewGuid().ToString(), parent, path.Split('/')[^1]);
            Add(path, folder);
            return folder;
        }
        void Add(string path, WorkspaceNode node)
        {
            if (nodes.Count >= WorkspaceLimits.MaxNodes || !nodes.TryAdd(path, node))
                throw new InvalidDataException("Too many or duplicate project ZIP nodes.");
        }

        foreach (var entry in zip.Entries)
        {
            var directory = entry.FullName.EndsWith('/');
            var path = directory ? entry.FullName[..^1] : entry.FullName;
            WorkspacePathRules.ValidateRelativePath(path);
            if (!declared.Add(path))
                throw new InvalidDataException("Duplicate project ZIP path.");
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType != 0 && unixType != (directory ? 0x4000 : 0x8000))
                throw new InvalidDataException("Unsupported ZIP entry type.");
            var content = new byte[(int)entry.Length];
            using (var input = entry.Open())
            {
                input.ReadExactly(content);
                if (input.ReadByte() != -1)
                    throw new InvalidDataException("ZIP entry length mismatch.");
            }
            if (!checksums.TryGetValue(entry.FullName, out var crc) ||
                ZipSourceArchiveStructure.ComputeCrc32(content) != crc)
                throw new InvalidDataException("ZIP CRC mismatch.");
            if (directory)
            {
                if (content.Length != 0) throw new InvalidDataException("Folder contains data.");
                EnsureFolder(path);
                continue;
            }
            var parent = EnsureParent(path);
            var name = path.Split('/')[^1];
            var native = new[] { ".png", ".jpg", ".jpeg", ".parquet", ".pqt", ".npy", ".npz", ".bin", ".pdf", ".zip" };
            WorkspaceNode node;
            try
            {
                var text = Utf8.GetString(content);
                var binary = native.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) ||
                    text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
                node = binary ? WorkspaceNode.CreateBinaryFile(Guid.NewGuid().ToString(), parent, name, content)
                    : WorkspaceNode.CreateFile(Guid.NewGuid().ToString(), parent, name, text);
            }
            catch (DecoderFallbackException)
            {
                node = WorkspaceNode.CreateBinaryFile(Guid.NewGuid().ToString(), parent, name, content);
            }
            Add(path, node);
        }
        // Authoritative portable names, hierarchy, per-file/total limits and
        // pinned Unicode case folding are checked by the existing domain.
        return WorkspaceSnapshot.Create(nodes.Values);
    }
}
