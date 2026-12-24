using System.Collections.ObjectModel;
using System.Security.Cryptography;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

// Additive FE18 foundation. Intentionally not registered with the live
// v1 persistence path until archive/transport/settlement are upgraded together.
public sealed class NativeWorkspaceEntry
{
    private readonly byte[]? _bytes;

    public string Id { get; }
    public string Path { get; }
    public bool IsFolder => _bytes is null;
    public int SizeBytes => _bytes?.Length ?? 0;
    public string? Sha256 { get; }

    private NativeWorkspaceEntry(string id, string path, byte[]? bytes)
    {
        Id = WorkspacePathRules.ValidateIdentifier(id);
        Path = WorkspacePathRules.ValidateRelativePath(path);
        if (bytes is { Length: > WorkspaceLimits.MaxFileBytes })
            throw new ArgumentException("Native workspace file exceeds its size limit.", nameof(bytes));

        _bytes = bytes?.ToArray();
        Sha256 = _bytes is null
            ? null
            : "sha256:" + Convert.ToHexString(SHA256.HashData(_bytes)).ToLowerInvariant();
    }

    public static NativeWorkspaceEntry Folder(string id, string path) => new(id, path, null);

    public static NativeWorkspaceEntry File(string id, string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return new(id, path, bytes);
    }

    // A caller cannot mutate stored snapshot bytes through this accessor.
    public byte[] ReadBytes() => _bytes?.ToArray()
        ?? throw new InvalidOperationException("A directory has no file content.");
}

public sealed class NativeWorkspaceSnapshot
{
    public IReadOnlyDictionary<string, NativeWorkspaceEntry> Entries { get; }
    public long TotalContentBytes { get; }

    private NativeWorkspaceSnapshot(
        Dictionary<string, NativeWorkspaceEntry> entries,
        long total)
    {
        Entries = new ReadOnlyDictionary<string, NativeWorkspaceEntry>(entries);
        TotalContentBytes = total;
    }

    public static NativeWorkspaceSnapshot Create(IEnumerable<NativeWorkspaceEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var paths = new Dictionary<string, NativeWorkspaceEntry>(StringComparer.Ordinal);
        var folded = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;

        foreach (var entry in entries)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (paths.Count >= WorkspaceLimits.MaxNodes ||
                !paths.TryAdd(entry.Path, entry) ||
                !folded.Add(UnicodeCaseFolding.Fold(entry.Path)) ||
                !ids.Add(entry.Id))
                throw new ArgumentException("Duplicate or excessive native workspace entries.", nameof(entries));

            total = checked(total + entry.SizeBytes);
            if (total > WorkspaceLimits.MaxSourceContentBytes)
                throw new ArgumentException("Native workspace content exceeds its limit.", nameof(entries));
        }

        foreach (var entry in paths.Values)
        {
            var separator = entry.Path.LastIndexOf('/');
            if (separator >= 0 &&
                (!paths.TryGetValue(entry.Path[..separator], out var parent) || !parent.IsFolder))
                throw new ArgumentException("Native workspace parent is not a directory.", nameof(entries));
        }

        return new(paths, total);
    }

    // No mutation or migration of the original immutable legacy revision.
    public static NativeWorkspaceSnapshot FromLegacy(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Create(snapshot.Nodes.Select(node => node.IsFolder
            ? NativeWorkspaceEntry.Folder(node.Id, snapshot.GetPath(node.Id))
            : NativeWorkspaceEntry.File(node.Id, snapshot.GetPath(node.Id), node.GetFileBytes())));
    }

    // The captured snapshot is a proposed complete final tree, not a command
    // to modify the server. Ignore caller-provided identities; preserve stable
    // server identities only for surviving paths of the same type.
    public NativeWorkspaceSnapshot WithCapturedTree(
        NativeWorkspaceSnapshot captured,
        Func<string> allocateId)
    {
        ArgumentNullException.ThrowIfNull(captured);
        ArgumentNullException.ThrowIfNull(allocateId);
        return Create(captured.Entries.Values.Select(entry =>
        {
            var id = Entries.TryGetValue(entry.Path, out var previous) &&
                     previous.IsFolder == entry.IsFolder
                ? previous.Id
                : allocateId();

            // Prevent reuse of a deleted legacy ID when allocating a new path.
            if ((!Entries.TryGetValue(entry.Path, out var surviving) ||
                surviving.IsFolder != entry.IsFolder) &&
                Entries.Values.Any(candidate => candidate.Id == id))
                throw new ArgumentException("New entries require fresh server identities.");

            return entry.IsFolder
                ? NativeWorkspaceEntry.Folder(id, entry.Path)
                : NativeWorkspaceEntry.File(id, entry.Path, entry.ReadBytes());
        }));
    }

    public bool HasSameTree(NativeWorkspaceSnapshot other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Entries.Count == other.Entries.Count && Entries.All(pair =>
            other.Entries.TryGetValue(pair.Key, out var value) &&
            value.Id == pair.Value.Id &&
            value.IsFolder == pair.Value.IsFolder &&
            value.SizeBytes == pair.Value.SizeBytes &&
            value.Sha256 == pair.Value.Sha256);
    }
}
