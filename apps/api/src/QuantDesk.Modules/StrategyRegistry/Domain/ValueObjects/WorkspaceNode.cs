using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

public sealed class WorkspaceNode
{
    public string Id { get; }

    public string? ParentId { get; }

    public string Name { get; }

    public WorkspaceNodeKind Kind { get; }

    public string? Content { get; }
    // Canonical base64 is transport-only. The source ZIP contains native bytes.
    public bool IsBinary { get; }
    public int ContentByteCount => IsFolder ? 0 : IsBinary
        ? Convert.FromBase64String(Content!).Length
        : WorkspacePathRules.GetUtf8ByteCount(Content!);

    public byte[] GetFileBytes()
    {
        if (!IsFile) throw new InvalidOperationException("Folders contain no bytes.");
        return IsBinary ? Convert.FromBase64String(Content!) : new UTF8Encoding(false, true).GetBytes(Content!);
    }

    public bool IsFile =>
        Kind == WorkspaceNodeKind.File;

    public bool IsFolder =>
        Kind == WorkspaceNodeKind.Folder;

    public bool IsPythonFile =>
        IsFile && !IsBinary &&
        Name.EndsWith(
            ".py",
            StringComparison.OrdinalIgnoreCase);

    private WorkspaceNode(
        string id,
        string? parentId,
        string name,
        WorkspaceNodeKind kind,
        string? content, bool isBinary = false)
    {
        Id = WorkspacePathRules.ValidateIdentifier(id);

        if (parentId is not null)
        {
            WorkspacePathRules.ValidateIdentifier(parentId);

            if (string.Equals(
                    Id,
                    parentId,
                    StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "A workspace node cannot be its own parent.",
                    nameof(parentId));
            }
        }

        ParentId = parentId;

        Name = WorkspacePathRules.ValidateName(name);

        Kind = kind;

        if (kind == WorkspaceNodeKind.File)
        {
            ArgumentNullException.ThrowIfNull(content);

            if (isBinary)
            {
                if (content.Length > ((WorkspaceLimits.MaxFileBytes + 2) / 3) * 4)
                    throw new ArgumentException("Binary file exceeds the size limit.");
                byte[] bytes;
                try { bytes = Convert.FromBase64String(content); }
                catch (FormatException ex) { throw new ArgumentException("Invalid binary file encoding.", ex); }
                if (bytes.Length > WorkspaceLimits.MaxFileBytes || Convert.ToBase64String(bytes) != content)
                    throw new ArgumentException("Binary file is oversized or not canonically encoded.");
            }
            else WorkspacePathRules.GetUtf8ByteCount(content);
        }
        else if (kind == WorkspaceNodeKind.Folder)
        {
            if (content is not null || isBinary)
            {
                throw new ArgumentException(
                    "Folders cannot contain text content.",
                    nameof(content));
            }
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        Content = content;
        IsBinary = isBinary;
    }

    public static WorkspaceNode CreateFile(
        string id,
        string? parentId,
        string name,
        string content)
    {
        return new WorkspaceNode(
            id,
            parentId,
            name,
            WorkspaceNodeKind.File,
            content);
    }

    public static WorkspaceNode CreateBinaryFile(string id, string? parentId, string name, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > WorkspaceLimits.MaxFileBytes)
            throw new ArgumentException("Binary file exceeds the size limit.");
        return new(id, parentId, name, WorkspaceNodeKind.File, Convert.ToBase64String(bytes), true);
    }

    public static WorkspaceNode CreateEncodedBinaryFile(string id, string? parentId, string name, string base64)
        => new(id, parentId, name, WorkspaceNodeKind.File, base64, true);

    public static WorkspaceNode CreateFolder(
        string id,
        string? parentId,
        string name)
    {
        return new WorkspaceNode(
            id,
            parentId,
            name,
            WorkspaceNodeKind.Folder,
            null);
    }

    public WorkspaceNode Rename(string name)
    {
        return new WorkspaceNode(
            Id,
            ParentId,
            name,
            Kind,
            Content, IsBinary);
    }

    public WorkspaceNode MoveTo(string? parentId)
    {
        return new WorkspaceNode(
            Id,
            parentId,
            Name,
            Kind,
            Content, IsBinary);
    }

    public WorkspaceNode WithContent(string content)
    {
        if (!IsFile || IsBinary)
        {
            throw new InvalidOperationException(
                "Only files can contain text content.");
        }

        return new WorkspaceNode(
            Id,
            ParentId,
            Name,
            Kind,
            content);
    }
}