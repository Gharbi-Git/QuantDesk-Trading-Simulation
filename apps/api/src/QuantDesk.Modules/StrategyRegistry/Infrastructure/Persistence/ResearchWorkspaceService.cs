
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchWorkspaceService
    : IResearchWorkspaceService
{
    private readonly QuantDeskDbContext _context;
    private readonly ISourceArchiveReader _archiveReader;
    private readonly ISourceArchiveWriter _archiveWriter;
    private readonly TimeProvider _timeProvider;

    public ResearchWorkspaceService(
        QuantDeskDbContext context,
        ISourceArchiveReader archiveReader,
        ISourceArchiveWriter archiveWriter,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(archiveReader);
        ArgumentNullException.ThrowIfNull(archiveWriter);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _archiveReader = archiveReader;
        _archiveWriter = archiveWriter;
        _timeProvider = timeProvider;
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

        var project = await FindOwnedProjectAsync(
            ownerUserId,
            projectId,
            cancellationToken);

        if (project is null)
        {
            return null;
        }

        return await ReadWorkspaceAsync(
            project,
            cancellationToken);
    }

    public async Task<ResearchWorkspaceSaveResult>
        SaveOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            SaveResearchWorkspaceRequest request,
            CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty ||
            request is null ||
            !request.IsValid)
        {
            return ResearchWorkspaceSaveResult
                .InvalidInput();
        }

        // This operation owns its write transaction.
        // It must not commit another operation's
        // pending changes.

        if (_context.Database.CurrentTransaction is not null ||
    System.Transactions.Transaction.Current is not null ||
    _context.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException(
                "Workspace saving requires an independent unit of work.");
        }

        var project = await FindOwnedProjectAsync(
            ownerUserId,
            projectId,
            cancellationToken);

        if (project is null)
        {
            return ResearchWorkspaceSaveResult
                .NotFound();
        }

        var expectedRevisionId =
            request.ExpectedRevisionId;

        var expectedProjectVersion =
            project.Version;

        // Reject stale requests before reading
        // source archive bytes or detecting no-ops.

        if (project.CurrentRevisionId !=
            expectedRevisionId)
        {
            return ResearchWorkspaceSaveResult
                .RevisionConflict();
        }

        var current = await ReadWorkspaceAsync(
            project,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        // An initial save must create a revision,
        // even if the submitted workspace is empty.

        if (current.Revision is not null &&
            AreWorkspacesEqual(
                current.Workspace,
                request.Workspace))
        {
            var conflict = await CheckCurrentStateAsync(
                ownerUserId,
                projectId,
                expectedRevisionId,
                expectedProjectVersion,
                cancellationToken);

            if (conflict is not null)
            {
                return conflict;
            }

            return ResearchWorkspaceSaveResult.Success(
                new ResearchWorkspaceSaveReceipt(
                    current.Project,
                    current.Revision,
                    CreatedNewRevision: false));
        }

        var timestamp = GetMutationTimestamp(project);

        SourceArchive archive;

        try
        {
            // Generate the candidate archive before
            // opening the database write transaction.

            archive = _archiveWriter.Create(
                project.Id,
                request.Workspace,
                timestamp);
        }
        catch (InvalidDataException)
        {
            // The production writer uses this exception
            // for archive storage budget violations.
            //
            // Reader integrity failures are deliberately
            // outside this catch block.

            return ResearchWorkspaceSaveResult
                .ArchiveLimitExceeded();
        }

        cancellationToken.ThrowIfCancellationRequested();

        // The project was loaded without tracking.
        // Apply the domain transition to the
        // detached aggregate.

        var revision = project.CreateNextRevision(
            expectedRevisionId,
            archive,
            timestamp);

        var projectSnapshot =
            ResearchProjectSnapshot.FromProject(project);

        var revisionSnapshot =
            ResearchWorkspaceRevisionSnapshot
                .FromEntities(revision, archive);

        var successResult =
            ResearchWorkspaceSaveResult.Success(
                new ResearchWorkspaceSaveReceipt(
                    projectSnapshot,
                    revisionSnapshot,
                    CreatedNewRevision: true));

        await using var transaction =
    await _context.Database.BeginTransactionAsync(
        System.Data.IsolationLevel.ReadCommitted,
        cancellationToken);

        try
        {
            // Serialize head changes with the native execution publication path.
            // Acquire the project row before inserting the next revision number.
            var locked = await _context.ResearchProjects.FromSqlInterpolated(
                $"SELECT * FROM research_projects WHERE id = {projectId} AND owner_user_id = {ownerUserId} AND deleted_at_utc IS NULL FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (locked is null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return ResearchWorkspaceSaveResult.NotFound();
            }
            // Archive generation may have taken time.
            // Check that our original project state
            // is still current before inserting anything.

            var conflict = await CheckCurrentStateAsync(
                ownerUserId,
                projectId,
                expectedRevisionId,
                expectedProjectVersion,
                cancellationToken);

            if (conflict is not null)
            {
                await transaction.RollbackAsync(
                    CancellationToken.None);

                return conflict;
            }

            // Step 1: insert the immutable archive.

            _context.SourceArchives.Add(archive);

            await _context.SaveChangesAsync(
                cancellationToken);

            // Step 2: insert the immutable revision.
            // Its referenced archive already exists.

            _context.WorkspaceRevisions.Add(revision);

            await _context.SaveChangesAsync(
                cancellationToken);

            // Step 3: atomically update the project
            // pointer using the original project state.
            //
            // ExecuteUpdateAsync does not automatically
            // apply EF concurrency tokens, so the version
            // predicate is explicitly included.

            var updatedRows =
                await _context.ResearchProjects
                    .Where(candidate =>
                        candidate.Id == projectId &&
                        candidate.OwnerUserId == ownerUserId &&
                        candidate.DeletedAtUtc == null &&
                        candidate.Version ==
                            expectedProjectVersion &&
                        candidate.CurrentRevisionId ==
                            expectedRevisionId)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(
                                candidate =>
                                    candidate.CurrentRevisionId,
                                project.CurrentRevisionId)
                            .SetProperty(
                                candidate =>
                                    candidate.CurrentRevisionNumber,
                                project.CurrentRevisionNumber)
                            .SetProperty(
                                candidate =>
                                    candidate.Version,
                                project.Version)
                            .SetProperty(
                                candidate =>
                                    candidate.UpdatedAtUtc,
                                project.UpdatedAtUtc),
                        cancellationToken);

            if (updatedRows != 1)
            {
                await transaction.RollbackAsync(
                    CancellationToken.None);

                return ResearchWorkspaceSaveResult
                    .VersionConflict();
            }

            // Step 4: publish all three changes
            // atomically.

            await transaction.CommitAsync(
                cancellationToken);

            // ExecuteUpdateAsync bypasses tracking.
            // Remove any previously tracked instance
            // of this project from the current context.

            DetachTrackedProject(projectId);

            return successResult;
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException
            {
                SqlState: "23505",
                ConstraintName:
                    "ux_workspace_revisions_project_number"
            })
        {
            // Another save inserted the same next
            // revision number before this transaction.

            await transaction.RollbackAsync(
                CancellationToken.None);

            return ResearchWorkspaceSaveResult
                .RevisionConflict();
        }
        finally
        {
            // Do not retain candidate entities in
            // the context after success or failure.
            //
            // An uncommitted transaction is rolled
            // back when disposed.

            _context.Entry(revision).State =
                EntityState.Detached;

            _context.Entry(archive).State =
                EntityState.Detached;
        }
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

    private async Task<ResearchWorkspaceSaveResult?>
        CheckCurrentStateAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid? expectedRevisionId,
            long expectedProjectVersion,
            CancellationToken cancellationToken)
    {
        var project = await FindOwnedProjectAsync(
            ownerUserId,
            projectId,
            cancellationToken);

        if (project is null)
        {
            return ResearchWorkspaceSaveResult
                .NotFound();
        }

        if (project.CurrentRevisionId !=
            expectedRevisionId)
        {
            return ResearchWorkspaceSaveResult
                .RevisionConflict();
        }

        if (project.Version != expectedProjectVersion)
        {
            return ResearchWorkspaceSaveResult
                .VersionConflict();
        }

        return null;
    }

    private async Task<ResearchWorkspaceSnapshot>
        ReadWorkspaceAsync(
            ResearchProject project,
            CancellationToken cancellationToken)
    {
        var projectSnapshot =
            ResearchProjectSnapshot.FromProject(project);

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

        var revision =
            await _context.WorkspaceRevisions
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
                "The current workspace source archive could not be resolved.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var workspace =
            _archiveReader.Read(archive);

        cancellationToken.ThrowIfCancellationRequested();

        var revisionSnapshot =
            ResearchWorkspaceRevisionSnapshot
                .FromEntities(revision, archive);

        return ResearchWorkspaceSnapshot.Create(
            projectSnapshot,
            workspace,
            revisionSnapshot);
    }

    private static bool AreWorkspacesEqual(
        WorkspaceSnapshot current,
        WorkspaceSnapshot submitted)
    {
        if (current.Nodes.Count != submitted.Nodes.Count)
        {
            return false;
        }

        foreach (var node in current.Nodes)
        {
            if (!submitted.ContainsNode(node.Id))
            {
                return false;
            }

            var candidate =
                submitted.GetNode(node.Id);

            if (candidate.Kind != node.Kind || candidate.IsBinary != node.IsBinary ||
                !string.Equals(
                    candidate.Name,
                    node.Name,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    candidate.ParentId,
                    node.ParentId,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    candidate.Content,
                    node.Content,
                    StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private DateTime GetMutationTimestamp(
        ResearchProject project)
    {
        var utcNow =
            _timeProvider.GetUtcNow().UtcDateTime;

        // PostgreSQL timestamps have microsecond
        // precision. .NET ticks are 100 nanoseconds.

        utcNow = new DateTime(
            utcNow.Ticks - utcNow.Ticks % 10,
            DateTimeKind.Utc);

        return utcNow < project.UpdatedAtUtc
            ? project.UpdatedAtUtc
            : utcNow;
    }

    private void DetachTrackedProject(
        Guid projectId)
    {
        var entries = _context.ChangeTracker
            .Entries<ResearchProject>()
            .Where(entry =>
                entry.Entity.Id == projectId)
            .ToArray();

        foreach (var entry in entries)
        {
            entry.State = EntityState.Detached;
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
