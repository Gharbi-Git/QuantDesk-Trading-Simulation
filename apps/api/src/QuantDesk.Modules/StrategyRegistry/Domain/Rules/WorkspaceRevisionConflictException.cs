namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public sealed class WorkspaceRevisionConflictException
    : InvalidOperationException
{
    public Guid? ExpectedRevisionId { get; }

    public Guid? CurrentRevisionId { get; }

    public WorkspaceRevisionConflictException(
        Guid? expectedRevisionId,
        Guid? currentRevisionId)
        : base("The workspace revision is no longer current.")
    {
        ExpectedRevisionId = expectedRevisionId;

        CurrentRevisionId = currentRevisionId;
    }
}