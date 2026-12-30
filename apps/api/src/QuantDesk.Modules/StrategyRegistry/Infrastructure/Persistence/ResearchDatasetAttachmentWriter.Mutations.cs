
using System.Data;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed partial class ResearchDatasetAttachmentWriter
{
    public async Task<ResearchDatasetAttachmentCommandResult>
        DeleteOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid attachmentId,
            CancellationToken cancellationToken = default)
    {
        ValidateOwner(ownerUserId);

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty ||
            attachmentId == Guid.Empty)
        {
            return ResearchDatasetAttachmentCommandResult
                .InvalidInput();
        }

        EnsureMutationContext();

        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

        DatasetAttachment? attachment = null;

        try
        {
            // Use the same project-first locking policy
            // as attachment creation.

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

            // Read committed attachment state only after
            // acquiring the parent project lock.
            //
            // Never trust a potentially stale tracked copy.

            attachment =
                await _context.DatasetAttachments
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        candidate =>
                            candidate.ProjectId == projectId &&
                            candidate.Id == attachmentId,
                        cancellationToken);

            if (attachment is null)
            {
                return ResearchDatasetAttachmentCommandResult
                    .AttachmentNotFound();
            }

            // Capture the immutable metadata before
            // removing the attachment record.

            var snapshot =
                ResearchDatasetAttachmentSnapshot
                    .FromAttachment(attachment);

            // The mutation context has already been
            // checked for unrelated pending changes.
            //
            // Detach any previously tracked copy of
            // the selected attachment.

            var trackedCopies =
                _context.ChangeTracker
                    .Entries<DatasetAttachment>()
                    .Where(entry =>
                        entry.Entity.Id == attachmentId)
                    .ToArray();

            foreach (var entry in trackedCopies)
            {
                entry.State = EntityState.Detached;
            }

            // No dataset access resolution is required.
            //
            // Removing a reference must work even
            // when the dataset provider is unavailable.

            _context.DatasetAttachments.Remove(
                attachment);

            await _context.SaveChangesAsync(
                cancellationToken);

            await transaction.CommitAsync(
                cancellationToken);

            return ResearchDatasetAttachmentCommandResult
                .Success(snapshot);
        }
        finally
        {
            // Uncommitted mutations are rolled back
            // through transaction disposal.

            if (attachment is not null)
            {
                _context.Entry(attachment).State =
                    EntityState.Detached;
            }
        }
    }
}
