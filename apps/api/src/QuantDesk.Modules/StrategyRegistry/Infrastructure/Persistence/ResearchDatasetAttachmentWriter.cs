
using System.Data;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed partial class ResearchDatasetAttachmentWriter
{


    private readonly QuantDeskDbContext _context;

    private readonly IResearchDatasetAccessResolver _accessResolver;

    private readonly TimeProvider _timeProvider;

    public ResearchDatasetAttachmentWriter(
        QuantDeskDbContext context,
        IResearchDatasetAccessResolver accessResolver,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(accessResolver);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _accessResolver = accessResolver;
        _timeProvider = timeProvider;
    }

    public async Task<ResearchDatasetAttachmentCommandResult>
        CreateOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            CreateResearchDatasetAttachmentRequest? request,
            CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty ||
            request is null ||
            !request.IsValid)
        {
            return ResearchDatasetAttachmentCommandResult
                .InvalidInput();
        }

        EnsureMutationContext();

        // Establish ownership before consulting the
        // dataset authorization provider.

        var initialProject =
            await _context.ResearchProjects
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    project =>
                        project.Id == projectId &&
                        project.OwnerUserId == ownerUserId &&
                        project.DeletedAtUtc == null,
                    cancellationToken);

        if (initialProject is null)
        {
            return ResearchDatasetAttachmentCommandResult
                .ProjectNotFound();
        }

        // Validate the complete domain request before
        // sending any dataset reference to the resolver.
        //
        // This candidate is not tracked or persisted.

        DatasetAttachment candidate;

        try
        {
            candidate =
                DatasetAttachment.Create(
                    initialProject,
                    request.DatasetId!,
                    request.DatasetVersion!,
                    request.Alias!,
                    request.Format,
                    GetUtcTimestamp(
                        initialProject.UpdatedAtUtc));
        }
        catch (ArgumentException)
        {
            return ResearchDatasetAttachmentCommandResult
                .InvalidInput();
        }

        // Authorization deliberately happens outside
        // the project mutation transaction.

        var resolution =
            await _accessResolver.ResolveAuthorizedAsync(
                ownerUserId,
                projectId,
                candidate.DatasetId,
                candidate.DatasetVersion,
                candidate.Format,
                cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        // Fail closed if the resolver denies access
        // or returns a different authorization scope.

        if (resolution is null ||
            !resolution.Matches(
                ownerUserId,
                projectId,
                request.DatasetId!,
                request.DatasetVersion!,
                request.Format) ||
            !resolution.Matches(
                ownerUserId,
                projectId,
                candidate.DatasetId,
                candidate.DatasetVersion,
                candidate.Format))
        {
            return ResearchDatasetAttachmentCommandResult
                .DatasetUnavailable();
        }

        EnsureMutationContext();

        // Local persistence begins only after successful
        // dataset authorization.

        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

        DatasetAttachment? attachment = null;

        try
        {
            // The project may have been deleted while
            // dataset authorization was in progress.

            var project =
                await LockOwnedProjectAsync(
                    ownerUserId,
                    projectId,
                    cancellationToken);

            if (project is null)
            {
                return ResearchDatasetAttachmentCommandResult
                    .ProjectNotFound();
            }

            // Recreate the validated domain entity
            // against the current locked project state.

            attachment =
                DatasetAttachment.Create(
                    project,
                    candidate.DatasetId,
                    candidate.DatasetVersion,
                    candidate.Alias,
                    candidate.Format,
                    GetUtcTimestamp(
                        project.UpdatedAtUtc));

            var aliasExists =
                await _context.DatasetAttachments
                    .AsNoTracking()
                    .AnyAsync(
                        existing =>
                            existing.ProjectId == projectId &&
                            existing.Alias == attachment.Alias,
                        cancellationToken);

            if (aliasExists)
            {
                return ResearchDatasetAttachmentCommandResult
                    .AliasConflict();
            }

            var existingCount =
                await _context.DatasetAttachments
                    .CountAsync(
                        existing =>
                            existing.ProjectId == projectId,
                        cancellationToken);

            if (existingCount >=
                DatasetAttachmentRules.MaxAttachmentsPerProject)
            {
                return ResearchDatasetAttachmentCommandResult
                    .LimitExceeded();
            }

            _context.DatasetAttachments.Add(
                attachment);

            await _context.SaveChangesAsync(
                cancellationToken);

            var snapshot =
                ResearchDatasetAttachmentSnapshot
                    .FromAttachment(attachment);

            await transaction.CommitAsync(
                cancellationToken);

            return ResearchDatasetAttachmentCommandResult
                .Success(snapshot);
        }
        finally
        {
            // Uncommitted transactions are rolled
            // back through transaction disposal.
            //
            // Do not leave candidate attachment
            // entities tracked after completion.

            if (attachment is not null)
            {
                _context.Entry(attachment).State =
                    EntityState.Detached;
            }
        }
    }

    private async Task<ResearchProject?> LockOwnedProjectAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        // Interpolated values are parameterized by EF.
        // Reuse the configuration writer's lock policy.

        var projects =
            await _context.ResearchProjects
                .FromSqlInterpolated(
                    $"""
                    SELECT *
                    FROM research_projects
                    WHERE id = {projectId}
                      AND owner_user_id = {ownerUserId}
                      AND deleted_at_utc IS NULL
                    FOR NO KEY UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(cancellationToken);

        return projects.SingleOrDefault();
    }

    private void EnsureMutationContext()
    {
        if (_context.Database.CurrentTransaction is not null ||
            System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException(
                "Dataset attachment mutations require their own transaction.");
        }

        if (_context.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException(
                "Dataset attachment mutations require a context without pending changes.");
        }
    }

    private static void ValidateOwner(Guid ownerUserId)
    {
        if (ownerUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "A non-empty owner identifier is required.",
                nameof(ownerUserId));
        }
    }

    private DateTime GetUtcTimestamp(DateTime minimum)
    {
        var now =
            _timeProvider.GetUtcNow().UtcDateTime;

        // Align timestamps with PostgreSQL's
        // microsecond precision.

        var timestamp =
            new DateTime(
                now.Ticks - now.Ticks % 10,
                DateTimeKind.Utc);

        return timestamp < minimum
            ? minimum
            : timestamp;
    }
}
