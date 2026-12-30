
using System.Data;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchDatasetAttachmentReader
{
    private readonly QuantDeskDbContext _context;

    public ResearchDatasetAttachmentReader(
        QuantDeskDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    public Task<ResearchDatasetAttachmentList?> ListOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        return ReadOwnedAsync(
            ownerUserId,
            projectId,
            attachmentId: null,
            cancellationToken);
    }

    public async Task<ResearchDatasetAttachmentSnapshot?>
        GetOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid attachmentId,
            CancellationToken cancellationToken = default)
    {
        var result =
            await ReadOwnedAsync(
                ownerUserId,
                projectId,
                attachmentId,
                cancellationToken);

        return result?.Items.SingleOrDefault();
    }

    private async Task<ResearchDatasetAttachmentList?>
        ReadOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid? attachmentId,
            CancellationToken cancellationToken)
    {
        if (ownerUserId == Guid.Empty)
        {
            throw new ArgumentException(
                "A non-empty owner identifier is required.",
                nameof(ownerUserId));
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (projectId == Guid.Empty ||
            attachmentId == Guid.Empty)
        {
            return null;
        }

        // The reader owns its transaction.
        //
        // Project ownership and attachment metadata
        // must be evaluated against one consistent
        // database snapshot.

        if (_context.Database.CurrentTransaction is not null ||
            System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException(
                "The dataset attachment reader requires its own transaction.");
        }

        await using var transaction =
            await _context.Database.BeginTransactionAsync(
                IsolationLevel.RepeatableRead,
                cancellationToken);

        // Establish ownership before querying
        // any attachment metadata.

        var ownsActiveProject =
            await _context.ResearchProjects
                .AsNoTracking()
                .AnyAsync(
                    project =>
                        project.Id == projectId &&
                        project.OwnerUserId == ownerUserId &&
                        project.DeletedAtUtc == null,
                    cancellationToken);

        if (!ownsActiveProject)
        {
            await transaction.CommitAsync(
                cancellationToken);

            return null;
        }

        var query =
            _context.DatasetAttachments
                .AsNoTracking()
                .Where(attachment =>
                    attachment.ProjectId == projectId);

        // Detail requests retrieve only the
        // selected attachment.

        if (attachmentId.HasValue)
        {
            var requestedId =
                attachmentId.Value;

            query =
                query.Where(attachment =>
                    attachment.Id == requestedId);
        }

        var attachments =
            await query
                .OrderBy(attachment =>
                    attachment.Alias)
                .ThenBy(attachment =>
                    attachment.Id)
                .ToArrayAsync(cancellationToken);

        var items =
            attachments
                .Select(
                    ResearchDatasetAttachmentSnapshot
                        .FromAttachment)
                .ToArray();

        var result =
            new ResearchDatasetAttachmentList(
                projectId,
                Array.AsReadOnly(items));

        await transaction.CommitAsync(
            cancellationToken);

        return result;
    }
}
