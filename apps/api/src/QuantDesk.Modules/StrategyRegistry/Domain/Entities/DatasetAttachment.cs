using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Entities;

public sealed class DatasetAttachment
{
    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public string DatasetId { get; private set; } =
        string.Empty;

    public string DatasetVersion { get; private set; } =
        string.Empty;

    public string Alias { get; private set; } =
        string.Empty;

    public DatasetFormat Format { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    private DatasetAttachment() { }

    /// <summary>
    /// Creates an immutable dataset reference belonging
    /// to a research project.
    ///
    /// This factory does not verify dataset existence,
    /// availability, licensing or access authorization.
    ///
    /// Those checks are responsibilities of the
    /// application layer and M01 Market Data services.
    /// </summary>
    public static DatasetAttachment Create(
        ResearchProject project,
        string datasetId,
        string datasetVersion,
        string alias,
        DatasetFormat format,
        DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(project);

        if (project.Id == Guid.Empty)
        {
            throw new ArgumentException(
                "A valid project identifier is required.",
                nameof(project));
        }

        if (project.IsDeleted)
        {
            throw new InvalidOperationException(
                "A deleted project cannot attach datasets.");
        }

        if (utcNow.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException(
                "The timestamp must be UTC.",
                nameof(utcNow));
        }

        if (utcNow < project.CreatedAtUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(utcNow),
                "A dataset attachment cannot precede its project.");
        }

        var validatedDatasetId =
            DatasetAttachmentRules.ValidateDatasetId(
                datasetId);

        var validatedVersion =
            DatasetAttachmentRules.ValidateDatasetVersion(
                datasetVersion);

        var validatedAlias =
            DatasetAttachmentRules.ValidateAlias(alias);

        var validatedFormat =
            DatasetAttachmentRules.ValidateFormat(format);

        return new DatasetAttachment
        {
            Id = Guid.NewGuid(),

            ProjectId = project.Id,

            DatasetId = validatedDatasetId,

            DatasetVersion = validatedVersion,

            Alias = validatedAlias,

            Format = validatedFormat,

            CreatedAtUtc = utcNow
        };
    }

    public string GetLogicalFileName()
    {
        return DatasetAttachmentRules.GetLogicalFileName(
            Alias,
            Format);
    }

    public string GetWireFormat()
    {
        return DatasetAttachmentRules.GetWireFormat(
            Format);
    }

    public bool BelongsToProject(Guid projectId)
    {
        return projectId != Guid.Empty &&
            ProjectId == projectId;
    }
}