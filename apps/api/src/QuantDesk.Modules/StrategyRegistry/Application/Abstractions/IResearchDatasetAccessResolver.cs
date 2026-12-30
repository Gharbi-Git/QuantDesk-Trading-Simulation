
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

public interface IResearchDatasetAccessResolver
{
    /// <summary>
    /// Resolves and authorizes access to an exact,
    /// immutable dataset version and representation.
    ///
    /// Returns null when the dataset, version or
    /// requested format is unavailable or inaccessible
    /// to the requesting owner and project.
    ///
    /// Must not silently substitute a different
    /// dataset identity, version or format.
    ///
    /// Infrastructure failures must propagate.
    ///
    /// Successful resolution does not grant
    /// permanent authorization for later downloads
    /// or execution submissions.
    /// </summary>
    Task<ResearchDatasetAccessResolution?>
        ResolveAuthorizedAsync(
            Guid ownerUserId,
            Guid projectId,
            string datasetId,
            string datasetVersion,
            DatasetFormat format,
            CancellationToken cancellationToken = default);
}
