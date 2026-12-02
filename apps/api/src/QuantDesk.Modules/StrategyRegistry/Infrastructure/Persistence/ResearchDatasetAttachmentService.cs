
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchDatasetAttachmentService
    : IResearchDatasetAttachmentService
{
    private readonly ResearchDatasetAttachmentReader _reader;

    private readonly ResearchDatasetAttachmentWriter _writer;

    public ResearchDatasetAttachmentService(
        ResearchDatasetAttachmentReader reader,
        ResearchDatasetAttachmentWriter writer)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);

        _reader = reader;
        _writer = writer;
    }

    public Task<ResearchDatasetAttachmentList?> ListOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        return _reader.ListOwnedAsync(
            ownerUserId,
            projectId,
            cancellationToken);
    }

    public Task<ResearchDatasetAttachmentSnapshot?> GetOwnedAsync(
        Guid ownerUserId,
        Guid projectId,
        Guid attachmentId,
        CancellationToken cancellationToken = default)
    {
        return _reader.GetOwnedAsync(
            ownerUserId,
            projectId,
            attachmentId,
            cancellationToken);
    }

    public Task<ResearchDatasetAttachmentCommandResult>
        CreateOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            CreateResearchDatasetAttachmentRequest? request,
            CancellationToken cancellationToken = default)
    {
        return _writer.CreateOwnedAsync(
            ownerUserId,
            projectId,
            request,
            cancellationToken);
    }

    public Task<ResearchDatasetAttachmentCommandResult>
        DeleteOwnedAsync(
            Guid ownerUserId,
            Guid projectId,
            Guid attachmentId,
            CancellationToken cancellationToken = default)
    {
        return _writer.DeleteOwnedAsync(
            ownerUserId,
            projectId,
            attachmentId,
            cancellationToken);
    }
}
