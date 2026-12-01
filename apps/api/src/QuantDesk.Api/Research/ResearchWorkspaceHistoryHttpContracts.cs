
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Api.Research;

public sealed record ResearchWorkspaceHistoryResponse(
    Guid ProjectId,
    Guid? CurrentRevisionId,
    long CurrentRevisionNumber,
    IReadOnlyList<ResearchWorkspaceRevisionResponse> Items,
    int Limit,
    long? NextBeforeRevisionNumber,
    bool HasMore)
{
    public static ResearchWorkspaceHistoryResponse FromPage(
        ResearchWorkspaceHistoryPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        return new ResearchWorkspaceHistoryResponse(
            page.ProjectId,
            page.CurrentRevisionId,
            page.CurrentRevisionNumber,
            page.Items
                .Select(
                    ResearchWorkspaceRevisionResponse.FromSnapshot)
                .ToArray(),
            page.Limit,
            page.NextBeforeRevisionNumber,
            page.HasMore);
    }
}

public sealed record HistoricalResearchWorkspaceResponse(
    ResearchWorkspaceRevisionResponse Revision,
    ResearchWorkspaceContentResponse Workspace)
{
    public static HistoricalResearchWorkspaceResponse FromSnapshot(
        HistoricalResearchWorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return new HistoricalResearchWorkspaceResponse(
            ResearchWorkspaceRevisionResponse.FromSnapshot(
                snapshot.Revision),

            ResearchWorkspaceContentResponse.FromSnapshot(
                snapshot.Workspace));
    }
}
