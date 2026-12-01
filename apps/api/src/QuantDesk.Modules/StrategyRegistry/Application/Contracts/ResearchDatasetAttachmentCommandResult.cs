
namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public enum ResearchDatasetAttachmentCommandStatus
{
    Success = 1,

    InvalidInput = 2,

    ProjectNotFound = 3,

    AttachmentNotFound = 4,

    AliasConflict = 5,

    LimitExceeded = 6,

    DatasetUnavailable = 7
}

public sealed class ResearchDatasetAttachmentCommandResult
{
    private ResearchDatasetAttachmentCommandResult(
        ResearchDatasetAttachmentCommandStatus status,
        ResearchDatasetAttachmentSnapshot? attachment)
    {
        Status = status;

        Attachment = attachment;
    }

    public ResearchDatasetAttachmentCommandStatus Status
    {
        get;
    }

    public ResearchDatasetAttachmentSnapshot? Attachment
    {
        get;
    }

    public bool IsSuccess =>
        Status ==
        ResearchDatasetAttachmentCommandStatus.Success;

    public static ResearchDatasetAttachmentCommandResult Success(
        ResearchDatasetAttachmentSnapshot attachment)
    {
        ArgumentNullException.ThrowIfNull(
            attachment);

        return new ResearchDatasetAttachmentCommandResult(
            ResearchDatasetAttachmentCommandStatus.Success,
            attachment);
    }

    public static ResearchDatasetAttachmentCommandResult Failure(
        ResearchDatasetAttachmentCommandStatus status)
    {
        if (!Enum.IsDefined(status) ||
            status ==
                ResearchDatasetAttachmentCommandStatus.Success)
        {
            throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "A valid failure status is required.");
        }

        return new ResearchDatasetAttachmentCommandResult(
            status,
            null);
    }

    public static ResearchDatasetAttachmentCommandResult
        InvalidInput()
    {
        return Failure(
            ResearchDatasetAttachmentCommandStatus.InvalidInput);
    }

    public static ResearchDatasetAttachmentCommandResult
        ProjectNotFound()
    {
        return Failure(
            ResearchDatasetAttachmentCommandStatus.ProjectNotFound);
    }

    public static ResearchDatasetAttachmentCommandResult
        AttachmentNotFound()
    {
        return Failure(
            ResearchDatasetAttachmentCommandStatus.AttachmentNotFound);
    }

    public static ResearchDatasetAttachmentCommandResult
        AliasConflict()
    {
        return Failure(
            ResearchDatasetAttachmentCommandStatus.AliasConflict);
    }

    public static ResearchDatasetAttachmentCommandResult
        LimitExceeded()
    {
        return Failure(
            ResearchDatasetAttachmentCommandStatus.LimitExceeded);
    }

    public static ResearchDatasetAttachmentCommandResult
        DatasetUnavailable()
    {
        return Failure(
            ResearchDatasetAttachmentCommandStatus.DatasetUnavailable);
    }
}
