using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

public interface IResearchWorkspaceService
{
    Task<ResearchWorkspaceSnapshot?> LoadOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<ResearchWorkspaceSaveResult> SaveOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        SaveResearchWorkspaceRequest request,
        CancellationToken cancellationToken = default);
}