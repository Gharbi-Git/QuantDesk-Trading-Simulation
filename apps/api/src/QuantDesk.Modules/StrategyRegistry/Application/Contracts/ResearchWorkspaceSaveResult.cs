
namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public enum ResearchWorkspaceSaveStatus
{
    Success = 1,

    InvalidInput = 2,

    NotFound = 3,

    RevisionConflict = 4,

    VersionConflict = 5,

    ArchiveLimitExceeded = 6
}

public sealed class ResearchWorkspaceSaveResult
{
    public ResearchWorkspaceSaveStatus Status { get; }

    public ResearchWorkspaceSaveReceipt? Receipt { get; }

    public bool IsSuccess =>
        Status == ResearchWorkspaceSaveStatus.Success;

    private ResearchWorkspaceSaveResult(
        ResearchWorkspaceSaveStatus status,
        ResearchWorkspaceSaveReceipt? receipt)
    {
        Status = status;

        Receipt = receipt;
    }

    public static ResearchWorkspaceSaveResult Success(
        ResearchWorkspaceSaveReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        ArgumentNullException.ThrowIfNull(
            receipt.Revision);

        ResearchWorkspaceContractRules.ValidateCurrentRevision(
            receipt.Project,
            receipt.Revision);

        return new ResearchWorkspaceSaveResult(
            ResearchWorkspaceSaveStatus.Success,
            receipt);
    }

    public static ResearchWorkspaceSaveResult InvalidInput()
    {
        return Failure(
            ResearchWorkspaceSaveStatus.InvalidInput);
    }

    public static ResearchWorkspaceSaveResult NotFound()
    {
        return Failure(
            ResearchWorkspaceSaveStatus.NotFound);
    }

    public static ResearchWorkspaceSaveResult RevisionConflict()
    {
        return Failure(
            ResearchWorkspaceSaveStatus.RevisionConflict);
    }

    public static ResearchWorkspaceSaveResult VersionConflict()
    {
        return Failure(
            ResearchWorkspaceSaveStatus.VersionConflict);
    }

    public static ResearchWorkspaceSaveResult ArchiveLimitExceeded()
    {
        return Failure(
            ResearchWorkspaceSaveStatus.ArchiveLimitExceeded);
    }

    private static ResearchWorkspaceSaveResult Failure(
        ResearchWorkspaceSaveStatus status)
    {
        return new ResearchWorkspaceSaveResult(
            status,
            null);
    }
}
