
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

public interface IResearchRunConfigurationService
{
    Task<ResearchRunConfigurationList?> ListOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<ResearchRunConfigurationView?> GetOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        Guid configurationId,
        CancellationToken cancellationToken = default);

    Task<ResearchRunConfigurationCommandResult> CreateOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CreateResearchRunConfigurationRequest? request,
        CancellationToken cancellationToken = default);

    Task<ResearchRunConfigurationCommandResult> UpdateOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        Guid configurationId,
        UpdateResearchRunConfigurationRequest? request,
        CancellationToken cancellationToken = default);

    Task<ResearchRunConfigurationCommandResult> DeleteOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        Guid configurationId,
        DeleteResearchRunConfigurationRequest? request,
        CancellationToken cancellationToken = default);
}
