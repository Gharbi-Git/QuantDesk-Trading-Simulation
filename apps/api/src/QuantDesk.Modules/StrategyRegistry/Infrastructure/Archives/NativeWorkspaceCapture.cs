using System.IO.Compression;
using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

/// <summary>
/// Bounded decoding of the trusted holder's gzip/GNU tar stream. No extraction,
/// no pathname access, no user-provided tar metadata used as execution authority.
/// The complete tree, not just new files, is represented.
/// </summary>
public static class NativeWorkspaceCapture
{
    private const int Block = 512;
    private const int MaxTarBytes = 35 * WorkspaceLimits.MiB;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> BinaryExtensions = new(
        [".png", ".jpg", ".jpeg", ".parquet", ".pqt", ".npy", ".npz", ".bin", ".pdf", ".zip"],
        StringComparer.OrdinalIgnoreCase);
    private sealed record Item(bool Directory, byte[] Bytes);

    public static WorkspaceSnapshot Decode(string hex, WorkspaceSnapshot original)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (hex.Length is < 2 or > 2 * WorkspaceLimits.MaxCompressedArchiveBytes || hex.Length % 2 != 0)
            throw new InvalidDataException("Native workspace capture size is invalid.");
        using var compressed = new MemoryStream(Convert.FromHexString(hex), writable: false);
        using var input = new GZipStream(compressed, CompressionMode.Decompress);
        var items = new Dictionary<string, Item>(StringComparer.Ordinal);
        var rootSeen = false;
        string? longName = null;
        var expanded = 0;
        long contentBytes = 0;
        var header = new byte[Block];

        void Read(Span<byte> into)
        {
            expanded = checked(expanded + into.Length);
            if (expanded > MaxTarBytes) throw new InvalidDataException("Native workspace capture exceeds its expansion ceiling.");
            input.ReadExactly(into);
        }
        byte[] Body(long size)
        {
            if (size < 0 || size > WorkspaceLimits.MaxFileBytes)
                throw new InvalidDataException("Native workspace file exceeds its limit.");
            var bytes = new byte[(int)size];
            Read(bytes);
            var padding = (Block - bytes.Length % Block) % Block;
            if (padding > 0)
            {
                var pad = new byte[padding];
                Read(pad);
                if (!Zero(pad)) throw new InvalidDataException("Nonzero tar padding.");
            }
            return bytes;
        }
        while (true)
        {
            Read(header);
            if (Zero(header))
            {
                Read(header);
                if (!Zero(header) || longName is not null || !rootSeen)
                    throw new InvalidDataException("Incomplete native workspace tar.");
                // GNU tar pads its output to a blocking factor. Allow only zeros
                // and account for every decompressed byte, including trailing data.
                var trailing = new byte[4096];
                int read;
                while ((read = input.Read(trailing)) > 0)
                {
                    expanded = checked(expanded + read);
                    if (expanded > MaxTarBytes || !Zero(trailing.AsSpan(0, read)))
                        throw new InvalidDataException("Unexpected native tar trailing data.");
                }
                break;
            }
            var checksum = Octal(header.AsSpan(148, 8));
            long actual = 0;
            for (var i = 0; i < Block; i++) actual += i is >= 148 and < 156 ? 32 : header[i];
            if (checksum != actual) throw new InvalidDataException("Invalid native tar checksum.");
            var gnu = header.AsSpan(257, 8).SequenceEqual("ustar  \0"u8);
            var ustar = header.AsSpan(257, 6).SequenceEqual("ustar\0"u8) && header.AsSpan(263, 2).SequenceEqual("00"u8);
            if (!gnu && !ustar) throw new InvalidDataException("Unsupported native tar format.");
            var type = header[156];
            var size = Octal(header.AsSpan(124, 12));
            var name = longName ?? Field(header.AsSpan(0, 100));
            if (ustar && longName is null)
            {
                var prefix = Field(header.AsSpan(345, 155));
                if (prefix.Length > 0) name = prefix + "/" + name;
            }
            if (type == (byte)'L')
            {
                if (!gnu || longName is not null || name != "././@LongLink" ||
                    size is < 2 or > WorkspacePathRules.MaxPathBytes + 4)
                    throw new InvalidDataException("Invalid GNU long path record.");
                var bytes = Body(size);
                if (bytes[^1] != 0 || bytes.AsSpan(0, bytes.Length - 1).Contains((byte)0))
                    throw new InvalidDataException("Invalid long path termination.");
                longName = Utf8.GetString(bytes.AsSpan(0, bytes.Length - 1));
                continue;
            }
            name = longName ?? name;
            longName = null;
            var directory = type == (byte)'5';
            if (!directory && type is not (0 or (byte)'0'))
                throw new InvalidDataException("Links and special filesystem entries are not publishable.");
            if (directory && size != 0) throw new InvalidDataException("Directory contains bytes.");
            if (name is "." or "./")
            {
                if (rootSeen || !directory || items.Count != 0) throw new InvalidDataException("Invalid workspace tar root.");
                rootSeen = true;
                continue;
            }
            if (!rootSeen || !name.StartsWith("./", StringComparison.Ordinal))
                throw new InvalidDataException("Native workspace path is not relative to its root.");
            var path = name[2..];
            if (directory && path.EndsWith('/')) path = path[..^1];
            WorkspacePathRules.ValidateRelativePath(path);
            if (items.Count >= WorkspaceLimits.MaxNodes || items.ContainsKey(path))
                throw new InvalidDataException("Duplicate or excessive native workspace entries.");
            contentBytes = checked(contentBytes + size);
            if (contentBytes > WorkspaceLimits.MaxSourceContentBytes)
                throw new InvalidDataException("Native workspace content exceeds its limit.");
            items.Add(path, new(directory, Body(size)));
        }

        var prior = original.Nodes.ToDictionary(n => original.GetPath(n.Id), StringComparer.Ordinal);
        var nodes = new Dictionary<string, WorkspaceNode>(StringComparer.Ordinal);
        foreach (var pair in items.OrderBy(x => x.Key.Count(c => c == '/')).ThenBy(x => x.Key, StringComparer.Ordinal))
        {
            var path = pair.Key;
            var item = pair.Value;
            var slash = path.LastIndexOf('/');
            var name = path[(slash + 1)..];
            string? parent = null;
            if (slash >= 0)
            {
                if (!nodes.TryGetValue(path[..slash], out var parentNode) || !parentNode.IsFolder)
                    throw new InvalidDataException("The native workspace is missing a parent folder.");
                parent = parentNode.Id;
            }
            prior.TryGetValue(path, out var existing);
            if (existing is not null && existing.IsFolder != item.Directory)
                throw new InvalidDataException("A project path changed file/folder kind.");
            var id = existing?.Id ?? Guid.NewGuid().ToString("D");
            WorkspaceNode node;
            if (item.Directory) node = WorkspaceNode.CreateFolder(id, parent, name);
            else if (existing is not null && existing.GetFileBytes().AsSpan().SequenceEqual(item.Bytes))
                node = existing;
            else if (existing?.IsBinary == true || BinaryExtensions.Contains(Path.GetExtension(name)))
                node = WorkspaceNode.CreateBinaryFile(id, parent, name, item.Bytes);
            else
            {
                try
                {
                    var text = Utf8.GetString(item.Bytes);
                    node = text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))
                        ? WorkspaceNode.CreateBinaryFile(id, parent, name, item.Bytes)
                        : WorkspaceNode.CreateFile(id, parent, name, text);
                }
                catch (DecoderFallbackException) { node = WorkspaceNode.CreateBinaryFile(id, parent, name, item.Bytes); }
            }
            nodes.Add(path, node);
        }
        // Existing validation includes 511 nodes, exact hierarchy, NFC,
        // portable Unicode case folding, 2 MiB/file and 32 MiB total.
        return WorkspaceSnapshot.Create(nodes.Values);
    }

    private static bool Zero(ReadOnlySpan<byte> span)
    {
        foreach (var value in span) if (value != 0) return false;
        return true;
    }

    private static string Field(ReadOnlySpan<byte> span)
    {
        var end = span.IndexOf((byte)0);
        if (end < 0) end = span.Length;
        if (!Zero(span[end..])) throw new InvalidDataException("Invalid native tar string padding.");
        return Utf8.GetString(span[..end]);
    }

    private static long Octal(ReadOnlySpan<byte> span)
    {
        long value = 0;
        var index = 0;
        while (index < span.Length && span[index] == 32) index++;
        var start = index;
        while (index < span.Length && span[index] is >= (byte)'0' and <= (byte)'7')
            value = checked(value * 8 + span[index++] - (byte)'0');
        if (index == start) throw new InvalidDataException("Invalid native tar numeric field.");
        for (; index < span.Length; index++)
            if (span[index] is not (0 or 32)) throw new InvalidDataException("Invalid native tar numeric padding.");
        return value;
    }
}
