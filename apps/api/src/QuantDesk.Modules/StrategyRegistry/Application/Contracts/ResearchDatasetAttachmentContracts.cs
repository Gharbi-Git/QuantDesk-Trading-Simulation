
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

// Preliminary application request validation.
//
// Detailed identifier, version, alias and format
// validation remains in the existing domain rules.

public sealed record CreateResearchDatasetAttachmentRequest(
    string? DatasetId,
    string? DatasetVersion,
    string? Alias,
    DatasetFormat Format)
{
    public bool IsValid =>
        !string.IsNullOrWhiteSpace(DatasetId)
        && !string.IsNullOrWhiteSpace(DatasetVersion)
        && !string.IsNullOrWhiteSpace(Alias)
        && Enum.IsDefined(Format);
}

// Immutable application representation of an
// existing persisted dataset attachment.
//
// This is reference metadata, not dataset content
// or proof of current dataset access authorization.

public sealed record ResearchDatasetAttachmentSnapshot(
    Guid Id,
    Guid ProjectId,
    string DatasetId,
    string DatasetVersion,
    string Alias,
    DatasetFormat Format,
    string LogicalFileName,
    DateTime CreatedAtUtc)
{
    public static ResearchDatasetAttachmentSnapshot
        FromAttachment(DatasetAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(
            attachment);

        return new ResearchDatasetAttachmentSnapshot(
            attachment.Id,
            attachment.ProjectId,
            attachment.DatasetId,
            attachment.DatasetVersion,
            attachment.Alias,
            attachment.Format,
            attachment.GetLogicalFileName(),
            attachment.CreatedAtUtc);
    }
}

// Attachment collections are bounded by the
// existing project-level domain limit.
//
// No pagination is required in V1.

public sealed record ResearchDatasetAttachmentList(
    Guid ProjectId,
    IReadOnlyList<ResearchDatasetAttachmentSnapshot> Items);
