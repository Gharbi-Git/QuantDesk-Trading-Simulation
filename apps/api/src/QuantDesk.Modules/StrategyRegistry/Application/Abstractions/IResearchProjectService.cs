using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

/// <summary>
/// Owner-scoped research project application operations.
/// The caller must supply an authenticated internal
/// QuantDesk user identifier, never an untrusted
/// client-provided ownership value.
/// </summary>
public interface IResearchProjectService
{
    Task<ResearchProjectPage> ListOwnedAsync(
        Guid ownerUserId,
        int offset = 0,
        int limit = ResearchProjectPagination.DefaultLimit,
        CancellationToken cancellationToken = default);

    Task<ResearchProjectSnapshot?> GetOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<ResearchProjectCommandResult> CreateOwnedAsync(
        Guid ownerUserId,
        CreateResearchProjectRequest request,
        CancellationToken cancellationToken = default);

    Task<ResearchProjectCommandResult> RenameOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        RenameResearchProjectRequest request,
        CancellationToken cancellationToken = default);

    Task<ResearchProjectCommandResult> DeleteOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        DeleteResearchProjectRequest request,
        CancellationToken cancellationToken = default);
}