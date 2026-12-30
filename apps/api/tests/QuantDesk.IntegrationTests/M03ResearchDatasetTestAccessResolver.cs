
using System.Collections.Concurrent;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.IntegrationTests;

/// <summary>
/// Test-only exact-scope dataset authorization.
///
/// No dataset is authorized unless explicitly
/// permitted by the integration test.
/// </summary>
internal sealed class M03ResearchDatasetTestAccessResolver
    : IResearchDatasetAccessResolver
{
    private readonly ConcurrentDictionary<
        ResearchDatasetAccessResolution,
        byte> _allowed = new();

    private int _calls;

    public int Calls =>
        Volatile.Read(ref _calls);

    public void Allow(
        Guid ownerUserId,
        Guid projectId,
        string datasetId,
        string datasetVersion,
        DatasetFormat format)
    {
        var resolution =
            new ResearchDatasetAccessResolution(
                ownerUserId,
                projectId,
                datasetId,
                datasetVersion,
                format);

        if (!resolution.Matches(
                ownerUserId,
                projectId,
                datasetId,
                datasetVersion,
                format))
        {
            throw new ArgumentException(
                "Invalid test dataset authorization scope.");
        }

        _allowed.TryAdd(
            resolution,
            0);
    }

    public bool Revoke(
        Guid ownerUserId,
        Guid projectId,
        string datasetId,
        string datasetVersion,
        DatasetFormat format)
    {
        var resolution =
            new ResearchDatasetAccessResolution(
                ownerUserId,
                projectId,
                datasetId,
                datasetVersion,
                format);

        return _allowed.TryRemove(
            resolution,
            out _);
    }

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

        Interlocked.Increment(ref _calls);

        var request =
            new ResearchDatasetAccessResolution(
                ownerUserId,
                projectId,
                datasetId,
                datasetVersion,
                format);

        return Task.FromResult<
            ResearchDatasetAccessResolution?>(
                _allowed.ContainsKey(request)
                    ? request
                    : null);
    }
}
