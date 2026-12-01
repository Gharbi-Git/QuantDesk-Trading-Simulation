
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchWorkspaceService
    : IResearchWorkspaceService
{
    private readonly QuantDeskDbContext _context;

    private readonly ISourceArchiveReader _archiveReader;

    public ResearchWorkspaceService(
        QuantDeskDbContext context,
        ISourceArchiveReader archiveReader)
    {
        ArgumentNullException.ThrowIfNull(context);

        ArgumentNullException.ThrowIfNull(archiveReader);

        _context = context;

        _archiveReader = archiveReader;
    }

    public async Task<ResearchWorkspaceSnapshot?>
        LoadOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty)
        {
            return null;
        }

        // Ownership and active project status must
        // be established before accessing revisions
        // or retrieving source archive bytes.

        var project = await _context.ResearchProjects
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate =>
                    candidate.Id == projectId &&
                    candidate.OwnerUserId == ownerUserId &&
                    candidate.DeletedAtUtc == null,
                cancellationToken);

        if (project is null)
        {
            return null;
        }

        var projectSnapshot =
            ResearchProjectSnapshot.FromProject(project);

        // Metadata-only projects created before
        // initial workspace materialization have
        // no current revision.

        if (project.CurrentRevisionId is null)
        {
            if (project.CurrentRevisionNumber != 0)
            {
                throw new InvalidDataException(
                    "The project revision state is inconsistent.");
            }

            var emptyWorkspace =
                WorkspaceSnapshot.Create(
                    Array.Empty<WorkspaceNode>());

            return ResearchWorkspaceSnapshot.Create(
                projectSnapshot,
                emptyWorkspace,
                null);
        }

        var revisionId =
            project.CurrentRevisionId.Value;

        if (revisionId == Guid.Empty ||
            project.CurrentRevisionNumber <= 0)
        {
            throw new InvalidDataException(
                "The current project revision is invalid.");
        }

        // Resolve the exact immutable revision
        // identified by the project snapshot.

        var revision = await _context.WorkspaceRevisions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate =>
                    candidate.ProjectId == project.Id &&
                    candidate.Id == revisionId &&
                    candidate.RevisionNumber ==
                        project.CurrentRevisionNumber,
                cancellationToken);

        if (revision is null)
        {
            throw new InvalidDataException(
                "The current workspace revision could not be resolved.");
        }

        // Archive access remains restricted to
        // the already-authorized project.

        var archive = await _context.SourceArchives
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate =>
                    candidate.ProjectId == project.Id &&
                    candidate.Id ==
                        revision.SourceArchiveId,
                cancellationToken);

        if (archive is null)
        {
            throw new InvalidDataException(
                "The current workspace source archive could not be resolved.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // All binary validation, SHA-256,
        // CRC32 checks, ZIP structure checks,
        // manifest validation and workspace
        // reconstruction belong to the reader.

        var workspace = _archiveReader.Read(
            archive);

        cancellationToken.ThrowIfCancellationRequested();

        var revisionSnapshot =
            ResearchWorkspaceRevisionSnapshot
                .FromEntities(
                    revision,
                    archive);

        return ResearchWorkspaceSnapshot.Create(
            projectSnapshot,
            workspace,
            revisionSnapshot);
    }

    public Task<ResearchWorkspaceSaveResult>
        SaveOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            SaveResearchWorkspaceRequest request,
            CancellationToken cancellationToken = default)
    {
        // Implemented in Phase 4.6C.
        //
        // Do not expose this incomplete service
        // through production HTTP endpoints yet.

        throw new NotSupportedException(
            "Transactional workspace saving is not implemented yet.");
    }

    private static void ValidateOwner(
        Guid ownerUserId)
    {
        if (ownerUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "A valid internal owner identifier is required.",
                nameof(ownerUserId));
        }
    }
}
