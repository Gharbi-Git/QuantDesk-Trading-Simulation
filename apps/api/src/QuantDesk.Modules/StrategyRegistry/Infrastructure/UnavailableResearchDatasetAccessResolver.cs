
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure;

/// <summary>
/// Fail-closed dataset access resolver.
///
/// Used when no trusted market data authorization
/// implementation is available.
///
/// This implementation must never authorize
/// a dataset reference.
/// </summary>
public sealed class UnavailableResearchDatasetAccessResolver
    : IResearchDatasetAccessResolver
{
    public Task<ResearchDatasetAccessResolution?>
        ResolveAuthorizedAsync(
            Guid ownerUserId,
            Guid projectId,
            string datasetId,
            string datasetVersion,
            DatasetFormat format,
            CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult<
            ResearchDatasetAccessResolution?>(null);
    }
}
