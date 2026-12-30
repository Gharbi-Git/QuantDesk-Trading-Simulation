
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Api.Research;

public sealed record ResearchWorkspaceNodeResponse(
    string Id,
    string? ParentId,
    string Name,
    string Kind,
    string? Content)
{
    public static ResearchWorkspaceNodeResponse FromNode(
        WorkspaceNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var kind = node.Kind switch
        {
            WorkspaceNodeKind.File => node.IsBinary ? "binary" : "file",

            WorkspaceNodeKind.Folder => "folder",

            _ => throw new InvalidOperationException(
                "Unsupported workspace node kind.")
        };

        return new ResearchWorkspaceNodeResponse(
            node.Id,
            node.ParentId,
            node.Name,
            kind,
            node.Content);
    }
}

public sealed record ResearchWorkspaceContentResponse(
    IReadOnlyList<ResearchWorkspaceNodeResponse> Nodes)
{
    public static ResearchWorkspaceContentResponse FromSnapshot(
        WorkspaceSnapshot workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        return new ResearchWorkspaceContentResponse(
            workspace.Nodes
                .Select(
                    ResearchWorkspaceNodeResponse.FromNode)
                .ToArray());
    }
}

public sealed record ResearchWorkspaceRevisionResponse(
    Guid Id,
    Guid ProjectId,
    long RevisionNumber,
    string FormatVersion,
    string ArchiveDigest,
    long CompressedSizeBytes,
    long UncompressedSizeBytes,
    int EntryCount,
    DateTime CreatedAtUtc)
{
    public static ResearchWorkspaceRevisionResponse FromSnapshot(
        ResearchWorkspaceRevisionSnapshot revision)
    {
        ArgumentNullException.ThrowIfNull(revision);

        return new ResearchWorkspaceRevisionResponse(
            revision.Id,
            revision.ProjectId,
            revision.RevisionNumber,
            revision.FormatVersion,
            revision.ArchiveDigest,
            revision.CompressedSizeBytes,
            revision.UncompressedSizeBytes,
            revision.EntryCount,
            revision.CreatedAtUtc);
    }
}

public sealed record ResearchWorkspaceResponse(
    ResearchProjectResponse Project,
    ResearchWorkspaceRevisionResponse? Revision,
    ResearchWorkspaceContentResponse Workspace)
{
    public static ResearchWorkspaceResponse FromSnapshot(
        ResearchWorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return new ResearchWorkspaceResponse(
            ResearchProjectResponse.FromSnapshot(
                snapshot.Project),

            snapshot.Revision is null
                ? null
                : ResearchWorkspaceRevisionResponse.FromSnapshot(
                    snapshot.Revision),

            ResearchWorkspaceContentResponse.FromSnapshot(
                snapshot.Workspace));
    }
}
