using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

public sealed class WorkspaceNode
{
    public string Id { get; }

    public string? ParentId { get; }

    public string Name { get; }

    public WorkspaceNodeKind Kind { get; }

    public string? Content { get; }

    public bool IsFile =>
        Kind == WorkspaceNodeKind.File;

    public bool IsFolder =>
        Kind == WorkspaceNodeKind.Folder;

    public bool IsPythonFile =>
        IsFile &&
        Name.EndsWith(
            ".py",
            StringComparison.OrdinalIgnoreCase);

    private WorkspaceNode(
        string id,
        string? parentId,
        string name,
        WorkspaceNodeKind kind,
        string? content)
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

            WorkspacePathRules.GetUtf8ByteCount(content);
        }
        else if (kind == WorkspaceNodeKind.Folder)
        {
            if (content is not null)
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
            Content);
    }

    public WorkspaceNode MoveTo(string? parentId)
    {
        return new WorkspaceNode(
            Id,
            parentId,
            Name,
            Kind,
            Content);
    }

    public WorkspaceNode WithContent(string content)
    {
        if (!IsFile)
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