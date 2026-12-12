namespace QuantDesk.Modules.StrategyRegistry.Application.Execution;

/// <summary>
/// Explicit local test-only assignment handshake. Observed execution is separately
/// opt-in. Neither switch enables production dispatch.
/// </summary>
public sealed record ResearchAssignmentAcceptanceOptions(bool Enabled, string WorkerId, Guid ProjectId, string EnvironmentDigest,
    bool EnableObservedRuns = false, string? RuntimeImageId = null, bool EnableRecovery = false, bool EnableEnvironmentCoordination = false)
{
    public static ResearchAssignmentAcceptanceOptions Disabled { get; } = new(false, "", Guid.Empty, "");
    public bool Valid => Enabled && ExecutionWire.Identifier(WorkerId) && ProjectId != Guid.Empty && ExecutionWire.Digest(EnvironmentDigest) &&
        (!EnableObservedRuns || ExecutionWire.Digest(RuntimeImageId)) && (!EnableEnvironmentCoordination || EnableObservedRuns);
}

public interface IResearchAssignmentAcceptance
{
    Task<bool> ReadyAsync(string workerId, string token, CancellationToken ct);
    Task<ExecutionReply> ExchangeAsync(WorkerDeliveryRequest request, string token, CancellationToken ct);
}

/// <summary>Exact existing Rust Job shape; not a public QEC job or launch grant.</summary>
public sealed record ResearchWorkerAssignment(WorkerAttemptKey Key, string ResearcherId, string RevisionId,
    string SourceDigest, string EnvironmentDigest, string EntryId, string EntryPath, string Mode,
    string PolicyVersion, string ResourceProfileId, string Metadata, string ArchiveHex);
