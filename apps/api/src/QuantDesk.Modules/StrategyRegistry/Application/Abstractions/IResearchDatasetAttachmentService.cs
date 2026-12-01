
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

public interface IResearchDatasetAttachmentService
{
    Task<ResearchDatasetAttachmentList?> ListOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<ResearchDatasetAttachmentSnapshot?> GetOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        Guid attachmentId,
        CancellationToken cancellationToken = default);

    Task<ResearchDatasetAttachmentCommandResult>
        CreateOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            CreateResearchDatasetAttachmentRequest? request,
            CancellationToken cancellationToken = default);

    Task<ResearchDatasetAttachmentCommandResult>
        DeleteOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid attachmentId,
            CancellationToken cancellationToken = default);
}
