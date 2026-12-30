
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public sealed record SaveResearchWorkspaceRequest(
    Guid? ExpectedRevisionId,
    WorkspaceSnapshot Workspace)
{
    public bool IsValid =>
        ExpectedRevisionId != Guid.Empty &&
        Workspace is not null;
}

public sealed record ResearchWorkspaceRevisionSnapshot(
    Guid Id,
    Guid ProjectId,
    long RevisionNumber,
    Guid SourceArchiveId,
    string FormatVersion,
    string ArchiveDigest,
    long CompressedSizeBytes,
    long UncompressedSizeBytes,
    int EntryCount,
    DateTime CreatedAtUtc)
{
    public static ResearchWorkspaceRevisionSnapshot FromEntities(
        WorkspaceRevision revision,
        SourceArchive archive)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(archive);

        if (revision.SourceArchiveId != archive.Id ||
            revision.ProjectId != archive.ProjectId)
        {
            throw new ArgumentException(
                "The source archive does not belong to the revision.",
                nameof(archive));
        }

        return new ResearchWorkspaceRevisionSnapshot(
            revision.Id,
            revision.ProjectId,
            revision.RevisionNumber,
            archive.Id,
            archive.FormatVersion,
            archive.Digest,
            archive.CompressedSizeBytes,
            archive.UncompressedSizeBytes,
            archive.EntryCount,
            revision.CreatedAtUtc);
    }
}

public sealed record ResearchWorkspaceSnapshot
{
    public ResearchProjectSnapshot Project { get; }

    public WorkspaceSnapshot Workspace { get; }

    public ResearchWorkspaceRevisionSnapshot? Revision { get; }

    public bool HasRevision => Revision is not null;

    private ResearchWorkspaceSnapshot(
        ResearchProjectSnapshot project,
        WorkspaceSnapshot workspace,
        ResearchWorkspaceRevisionSnapshot? revision)
    {
        Project = project;

        Workspace = workspace;

        Revision = revision;
    }

    public static ResearchWorkspaceSnapshot Create(
        ResearchProjectSnapshot project,
        WorkspaceSnapshot workspace,
        ResearchWorkspaceRevisionSnapshot? revision)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(workspace);

        ResearchWorkspaceContractRules.ValidateCurrentRevision(
            project,
            revision);

        if (revision is null &&
            workspace.Nodes.Count != 0)
        {
            throw new ArgumentException(
                "A project without a saved revision must have an empty workspace.",
                nameof(workspace));
        }

        return new ResearchWorkspaceSnapshot(
            project,
            workspace,
            revision);
    }
}

public sealed record ResearchWorkspaceSaveReceipt(
    ResearchProjectSnapshot Project,
    ResearchWorkspaceRevisionSnapshot Revision,
    bool CreatedNewRevision);

internal static class ResearchWorkspaceContractRules
{
    public static void ValidateCurrentRevision(
        ResearchProjectSnapshot project,
        ResearchWorkspaceRevisionSnapshot? revision)
    {
        ArgumentNullException.ThrowIfNull(project);

        if (project.DeletedAtUtc is not null)
        {
            throw new ArgumentException(
                "A deleted project cannot expose an active workspace.",
                nameof(project));
        }

        if (revision is null)
        {
            if (project.CurrentRevisionId is not null ||
                project.CurrentRevisionNumber != 0)
            {
                throw new ArgumentException(
                    "The project requires a current workspace revision.",
                    nameof(revision));
            }

            return;
        }

        if (revision.Id == Guid.Empty ||
            revision.SourceArchiveId == Guid.Empty ||
            revision.RevisionNumber <= 0 ||
            revision.ProjectId != project.Id ||
            revision.Id != project.CurrentRevisionId ||
            revision.RevisionNumber !=
                project.CurrentRevisionNumber)
        {
            throw new ArgumentException(
                "The workspace revision does not match the project.",
                nameof(revision));
        }
    }
}
