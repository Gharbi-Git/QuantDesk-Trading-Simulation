using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

public interface IResearchBlueprintProjectCreationService
{
    Task<ResearchProjectCommandResult> CreateOwnedAsync(
        Guid ownerUserId,
        CreateResearchBlueprintProjectRequest? request,
        CancellationToken cancellationToken = default);
}