
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchWorkspaceHistoryService
    : IResearchWorkspaceHistoryService
{
    private readonly QuantDeskDbContext _context;

    private readonly ISourceArchiveReader _archiveReader;

    public ResearchWorkspaceHistoryService(
        QuantDeskDbContext context,
        ISourceArchiveReader archiveReader)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(archiveReader);

        _context = context;
        _archiveReader = archiveReader;
    }

    public async Task<ResearchWorkspaceHistoryPage?>
        ListOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            long? beforeRevisionNumber = null,
            int limit =
                ResearchWorkspaceHistoryPagination.DefaultLimit,
            CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        cancellationToken.ThrowIfCancellationRequested();

        if (!ResearchWorkspaceHistoryPagination.IsValid(
                beforeRevisionNumber,
                limit))
        {
            throw new ArgumentOutOfRangeException(
                nameof(limit),
                "Invalid workspace history pagination.");
        }

        if (projectId == Guid.Empty)
        {
            return null;
        }

        var project = await FindOwnedProjectAsync(
            ownerUserId,
            projectId,
            cancellationToken);

        if (project is null)
        {
            return null;
        }

        ValidateProjectRevisionState(project);

        if (project.CurrentRevisionId is null)
        {
            return new ResearchWorkspaceHistoryPage(
                project.Id,
                null,
                0,
                Array.Empty<
                    ResearchWorkspaceRevisionSnapshot>(),
                limit,
                null);
        }

        // Restrict history to the revision boundary
        // observed by the initial authorized read.

        var revisions =
            _context.WorkspaceRevisions
                .AsNoTracking()
                .Where(revision =>
                    revision.ProjectId == project.Id &&
                    revision.RevisionNumber <=
                        project.CurrentRevisionNumber);

        // Exclusive cursor prevents duplicate
        // results across successive history pages.

        if (beforeRevisionNumber.HasValue)
        {
            var cursor = beforeRevisionNumber.Value;

            revisions = revisions.Where(
                revision =>
                    revision.RevisionNumber < cursor);
        }

        // Explicit metadata projection.
        //
        // Do not materialize SourceArchive entities
        // or retrieve their bytea content.

        var query =
            from revision in revisions

            join archive in
                _context.SourceArchives.AsNoTracking()

                on new
                {
                    revision.ProjectId,
                    Id = revision.SourceArchiveId
                }

                equals new
                {
                    archive.ProjectId,
                    archive.Id
                }

            orderby revision.RevisionNumber descending

            select new ResearchWorkspaceRevisionSnapshot(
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

        // Fetch one additional record to detect
        // whether another history page exists.

        var items = await query
            .Take(limit + 1)
            .ToListAsync(cancellationToken);

        var hasMore = items.Count > limit;

        if (hasMore)
        {
            items.RemoveAt(items.Count - 1);
        }

        long? nextCursor = hasMore
            ? items[^1].RevisionNumber
            : null;

        return new ResearchWorkspaceHistoryPage(
            project.Id,
            project.CurrentRevisionId,
            project.CurrentRevisionNumber,
            items.AsReadOnly(),
            limit,
            nextCursor);
    }

    public async Task<HistoricalResearchWorkspaceSnapshot?>
        LoadRevisionOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid revisionId,
            CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty ||
            revisionId == Guid.Empty)
        {
            return null;
        }

        // Ownership must be established before
        // accessing a historical revision.

        var project = await FindOwnedProjectAsync(
            ownerUserId,
            projectId,
            cancellationToken);

        if (project is null)
        {
            return null;
        }

        ValidateProjectRevisionState(project);

        if (project.CurrentRevisionId is null)
        {
            return null;
        }

        // Resolve only the requested revision
        // belonging to the authorized project.

        var revision =
            await _context.WorkspaceRevisions
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    candidate =>
                        candidate.Id == revisionId &&
                        candidate.ProjectId == project.Id &&
                        candidate.RevisionNumber <=
                            project.CurrentRevisionNumber,
                    cancellationToken);

        if (revision is null)
        {
            return null;
        }

        var archive =
            await _context.SourceArchives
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
                "The historical workspace archive could not be resolved.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var workspace = _archiveReader.Read(
            archive);

        cancellationToken.ThrowIfCancellationRequested();

        var revisionSnapshot =
            ResearchWorkspaceRevisionSnapshot
                .FromEntities(
                    revision,
                    archive);

        return new HistoricalResearchWorkspaceSnapshot(
            revisionSnapshot,
            workspace);
    }

    private Task<ResearchProject?>
        FindOwnedProjectAsync(
            Guid ownerUserId,
            Guid projectId,
            CancellationToken cancellationToken)
    {
        return _context.ResearchProjects
            .AsNoTracking()
            .SingleOrDefaultAsync(
                candidate =>
                    candidate.Id == projectId &&
                    candidate.OwnerUserId == ownerUserId &&
                    candidate.DeletedAtUtc == null,
                cancellationToken);
    }

    private static void ValidateProjectRevisionState(
        ResearchProject project)
    {
        if (project.CurrentRevisionId is null)
        {
            if (project.CurrentRevisionNumber != 0)
            {
                throw new InvalidDataException(
                    "The project revision state is inconsistent.");
            }

            return;
        }

        if (project.CurrentRevisionId == Guid.Empty ||
            project.CurrentRevisionNumber <= 0)
        {
            throw new InvalidDataException(
                "The current project revision is invalid.");
        }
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
