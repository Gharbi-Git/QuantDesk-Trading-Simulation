
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

// A trusted dataset resolver returns this metadata
// only after authorizing the requested access.
//
// This resolution is scoped to the requesting
// owner, research project, exact immutable dataset
// version and requested representation.
//
// It is not a bearer token, persistent entitlement,
// download URL or execution authorization.

public sealed record ResearchDatasetAccessResolution(
    Guid OwnerUserId,
    Guid ProjectId,
    string DatasetId,
    string DatasetVersion,
    DatasetFormat Format)
{
    public bool Matches(
        Guid ownerUserId,
        Guid projectId,
        string datasetId,
        string datasetVersion,
        DatasetFormat format)
    {
        return ownerUserId != Guid.Empty

            && projectId != Guid.Empty

            && !string.IsNullOrWhiteSpace(datasetId)

            && !string.IsNullOrWhiteSpace(datasetVersion)

            && Enum.IsDefined(format)

            && OwnerUserId == ownerUserId

            && ProjectId == projectId

            && string.Equals(
                DatasetId,
                datasetId,
                StringComparison.Ordinal)

            && string.Equals(
                DatasetVersion,
                datasetVersion,
                StringComparison.Ordinal)

            && Format == format;
    }
}
