using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

public interface IResearchWorkspaceHistoryService
{
    Task<ResearchWorkspaceHistoryPage?> ListOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        long? beforeRevisionNumber = null,
        int limit =
            ResearchWorkspaceHistoryPagination.DefaultLimit,
        CancellationToken cancellationToken = default);

    Task<HistoricalResearchWorkspaceSnapshot?>
        LoadRevisionOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid revisionId,
            CancellationToken cancellationToken = default);
}