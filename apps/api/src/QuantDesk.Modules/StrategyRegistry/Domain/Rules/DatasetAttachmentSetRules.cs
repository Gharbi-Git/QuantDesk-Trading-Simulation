using QuantDesk.Modules.StrategyRegistry.Domain.Entities;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class DatasetAttachmentSetRules
{
    public static IReadOnlyList<DatasetAttachment> Validate(
        Guid projectId,
        IEnumerable<DatasetAttachment> attachments)
    {
        if (projectId == Guid.Empty)
        {
            throw new ArgumentException(
                "A valid project identifier is required.",
                nameof(projectId));
        }

        ArgumentNullException.ThrowIfNull(attachments);

        var validatedAttachments =
            new List<DatasetAttachment>();

        var aliases =
            new HashSet<string>(
                StringComparer.Ordinal);

        var attachmentIds =
            new HashSet<Guid>();

        foreach (var attachment in attachments)
        {
            if (attachment is null)
            {
                throw new ArgumentException(
                    "Dataset attachments cannot be null.",
                    nameof(attachments));
            }

            if (validatedAttachments.Count >=
                DatasetAttachmentRules.MaxAttachmentsPerProject)
            {
                throw new ArgumentException(
                    "The project exceeds its maximum dataset attachment count.",
                    nameof(attachments));
            }

            if (!attachment.BelongsToProject(projectId))
            {
                throw new ArgumentException(
                    "A dataset attachment belongs to another project.",
                    nameof(attachments));
            }

            if (attachment.Id == Guid.Empty)
            {
                throw new ArgumentException(
                    "A dataset attachment has an invalid identifier.",
                    nameof(attachments));
            }

            DatasetAttachmentRules.ValidateDatasetId(
                attachment.DatasetId);

            DatasetAttachmentRules.ValidateDatasetVersion(
                attachment.DatasetVersion);

            DatasetAttachmentRules.ValidateAlias(
                attachment.Alias);

            DatasetAttachmentRules.ValidateFormat(
                attachment.Format);

            if (!attachmentIds.Add(attachment.Id))
            {
                throw new ArgumentException(
                    "Duplicate dataset attachment identifier.",
                    nameof(attachments));
            }

            if (!aliases.Add(attachment.Alias))
            {
                throw new ArgumentException(
                    $"Duplicate dataset alias: {attachment.Alias}.",
                    nameof(attachments));
            }

            validatedAttachments.Add(attachment);
        }

        return validatedAttachments.AsReadOnly();
    }
}