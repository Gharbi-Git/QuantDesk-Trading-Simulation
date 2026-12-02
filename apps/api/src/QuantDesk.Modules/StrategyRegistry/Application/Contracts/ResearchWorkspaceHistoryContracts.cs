
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public sealed record ResearchWorkspaceHistoryPage(
    Guid ProjectId,
    Guid? CurrentRevisionId,
    long CurrentRevisionNumber,
    IReadOnlyList<ResearchWorkspaceRevisionSnapshot> Items,
    int Limit,
    long? NextBeforeRevisionNumber)
{
    public bool HasMore =>
        NextBeforeRevisionNumber.HasValue;
}

public sealed record HistoricalResearchWorkspaceSnapshot(
    ResearchWorkspaceRevisionSnapshot Revision,
    WorkspaceSnapshot Workspace);

public static class ResearchWorkspaceHistoryPagination
{
    public const int DefaultLimit = 50;

    public const int MaximumLimit = 100;

    public static bool IsValid(
        long? beforeRevisionNumber,
        int limit)
    {
        return limit >= 1 &&
               limit <= MaximumLimit &&
               (beforeRevisionNumber is null ||
                beforeRevisionNumber.Value > 0);
    }
}
