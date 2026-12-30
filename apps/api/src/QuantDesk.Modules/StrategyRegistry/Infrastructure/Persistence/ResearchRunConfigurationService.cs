
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchRunConfigurationService
    : IResearchRunConfigurationService
{
    private readonly ResearchRunConfigurationReader _reader;

    private readonly ResearchRunConfigurationWriter _writer;

    public ResearchRunConfigurationService(
        ResearchRunConfigurationReader reader,
        ResearchRunConfigurationWriter writer)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);

        _reader = reader;
        _writer = writer;
    }

    public Task<ResearchRunConfigurationList?> ListOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        return _reader.ListOwnedAsync(
            ownerUserId,
            projectId,
            cancellationToken);
    }

    public Task<ResearchRunConfigurationView?> GetOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        Guid configurationId,
        CancellationToken cancellationToken = default)
    {
        return _reader.GetOwnedAsync(
            ownerUserId,
            projectId,
            configurationId,
            cancellationToken);
    }

    public Task<ResearchRunConfigurationCommandResult>
        CreateOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            CreateResearchRunConfigurationRequest? request,
            CancellationToken cancellationToken = default)
    {
        return _writer.CreateOwnedAsync(
            ownerUserId,
            projectId,
            request,
            cancellationToken);
    }

    public Task<ResearchRunConfigurationCommandResult>
        UpdateOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid configurationId,
            UpdateResearchRunConfigurationRequest? request,
            CancellationToken cancellationToken = default)
    {
        return _writer.UpdateOwnedAsync(
            ownerUserId,
            projectId,
            configurationId,
            request,
            cancellationToken);
    }

    public Task<ResearchRunConfigurationCommandResult>
        DeleteOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid configurationId,
            DeleteResearchRunConfigurationRequest? request,
            CancellationToken cancellationToken = default)
    {
        return _writer.DeleteOwnedAsync(
            ownerUserId,
            projectId,
            configurationId,
            request,
            cancellationToken);
    }
}
