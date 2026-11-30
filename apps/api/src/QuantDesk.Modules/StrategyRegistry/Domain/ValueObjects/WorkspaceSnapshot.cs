using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

public sealed class WorkspaceSnapshot
{
    private readonly IReadOnlyList<WorkspaceNode> _nodes;

    private readonly Dictionary<string, WorkspaceNode> _nodesById;

    private readonly Dictionary<string, string> _pathsById;

    public IReadOnlyList<WorkspaceNode> Nodes => _nodes;

    public int NodeCount => _nodes.Count;

    public int FileCount { get; }

    public int FolderCount { get; }

    public long TotalContentBytes { get; }

    private WorkspaceSnapshot(
        WorkspaceNode[] nodes,
        Dictionary<string, WorkspaceNode> nodesById,
        Dictionary<string, string> pathsById,
        int fileCount,
        long totalContentBytes)
    {
        _nodes = Array.AsReadOnly(nodes);

        _nodesById = nodesById;

        _pathsById = pathsById;

        FileCount = fileCount;

        FolderCount = nodes.Length - fileCount;

        TotalContentBytes = totalContentBytes;
    }

    public static WorkspaceSnapshot Create(
        IEnumerable<WorkspaceNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var materialized = new List<WorkspaceNode>();

        var nodesById =
            new Dictionary<string, WorkspaceNode>(
                StringComparer.Ordinal);

        var fileCount = 0;

        long totalContentBytes = 0;

        foreach (var node in nodes)
        {
            if (node is null)
            {
                throw new ArgumentException(
                    "Workspace nodes cannot be null.",
                    nameof(nodes));
            }

            if (materialized.Count >= WorkspaceLimits.MaxNodes)
            {
                throw new ArgumentException(
                    "The workspace exceeds its maximum node count.",
                    nameof(nodes));
            }

            if (!nodesById.TryAdd(node.Id, node))
            {
                throw new ArgumentException(
                    $"Duplicate workspace node identifier: {node.Id}.",
                    nameof(nodes));
            }

            if (node.IsFile)
            {
                var bytes =
                    WorkspacePathRules.GetUtf8ByteCount(
                        node.Content!);

                if (bytes > WorkspaceLimits.MaxFileBytes)
                {
                    throw new ArgumentException(
                        $"File exceeds its size limit: {node.Name}.",
                        nameof(nodes));
                }

                totalContentBytes = checked(
                    totalContentBytes + bytes);

                if (totalContentBytes >
                    WorkspaceLimits.MaxSourceContentBytes)
                {
                    throw new ArgumentException(
                        "Workspace source content exceeds its size limit.",
                        nameof(nodes));
                }

                fileCount++;
            }

            materialized.Add(node);
        }

        ValidateParents(nodesById);

        ValidateSiblingNames(materialized);

        var pathsById = ResolvePaths(
            materialized,
            nodesById);

        return new WorkspaceSnapshot(
            materialized.ToArray(),
            nodesById,
            pathsById,
            fileCount,
            totalContentBytes);
    }

    public WorkspaceNode GetNode(string nodeId)
    {
        WorkspacePathRules.ValidateIdentifier(nodeId);

        if (!_nodesById.TryGetValue(
                nodeId,
                out var node))
        {
            throw new KeyNotFoundException(
                $"Workspace node not found: {nodeId}.");
        }

        return node;
    }

    public bool ContainsNode(string nodeId)
    {
        WorkspacePathRules.ValidateIdentifier(nodeId);

        return _nodesById.ContainsKey(nodeId);
    }

    public string GetPath(string nodeId)
    {
        WorkspacePathRules.ValidateIdentifier(nodeId);

        if (!_pathsById.TryGetValue(
                nodeId,
                out var path))
        {
            throw new KeyNotFoundException(
                $"Workspace node not found: {nodeId}.");
        }

        return path;
    }

    public string ResolvePythonEntryPoint(
        string entryPointFileId)
    {
        var node = GetNode(entryPointFileId);

        if (!node.IsPythonFile)
        {
            throw new InvalidOperationException(
                "The selected entry point must be a Python file.");
        }

        return GetPath(entryPointFileId);
    }

    private static void ValidateParents(
        Dictionary<string, WorkspaceNode> nodesById)
    {
        foreach (var node in nodesById.Values)
        {
            if (node.ParentId is null)
            {
                continue;
            }

            if (!nodesById.TryGetValue(
                    node.ParentId,
                    out var parent))
            {
                throw new ArgumentException(
                    $"Parent folder does not exist: {node.ParentId}.");
            }

            if (!parent.IsFolder)
            {
                throw new ArgumentException(
                    $"A workspace node cannot have a file as its parent: {node.Id}.");
            }
        }
    }

    private static void ValidateSiblingNames(
        IEnumerable<WorkspaceNode> nodes)
    {
        var siblingNames =
            new HashSet<(string? ParentId, string FoldedName)>();

        foreach (var node in nodes)
        {
            var foldedName =
                UnicodeCaseFolding.Fold(node.Name);

            var key = (
                node.ParentId,
                foldedName);

            if (!siblingNames.Add(key))
            {
                throw new ArgumentException(
                    $"Duplicate workspace sibling name: {node.Name}.");
            }
        }
    }

    private static Dictionary<string, string> ResolvePaths(
        IEnumerable<WorkspaceNode> nodes,
        Dictionary<string, WorkspaceNode> nodesById)
    {
        var result =
            new Dictionary<string, string>(
                StringComparer.Ordinal);

        var foldedPaths = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var node in nodes)
        {
            var path = ResolvePath(
                node,
                nodesById);

            WorkspacePathRules.ValidateRelativePath(path);

            if (!foldedPaths.Add(
                    UnicodeCaseFolding.Fold(path)))
            {
                throw new ArgumentException(
                    $"Duplicate portable workspace path: {path}.");
            }

            result.Add(
                node.Id,
                path);
        }

        return result;
    }

    private static string ResolvePath(
        WorkspaceNode node,
        Dictionary<string, WorkspaceNode> nodesById)
    {
        var visited = new HashSet<string>(
            StringComparer.Ordinal);

        var segments = new List<string>();

        WorkspaceNode? current = node;

        while (current is not null)
        {
            if (!visited.Add(current.Id))
            {
                throw new ArgumentException(
                    $"Circular workspace hierarchy: {current.Id}.");
            }

            if (segments.Count >=
                WorkspacePathRules.MaxPathDepth)
            {
                throw new ArgumentException(
                    "The workspace exceeds its maximum path depth.");
            }

            segments.Add(current.Name);

            current = current.ParentId is null
                ? null
                : nodesById[current.ParentId];
        }

        segments.Reverse();

        return string.Join("/", segments);
    }
}