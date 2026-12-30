namespace QuantDesk.Modules.StrategyRegistry.Application.Execution;

/// <summary>
/// Explicit local Development assignment handshake. The original single-project
/// pilot is the default. All-project dispatch requires separate opt-in and
/// observed execution, recovery and environment coordination. Neither mode
/// enables production dispatch.
/// </summary>
public sealed record ResearchAssignmentAcceptanceOptions(bool Enabled, string WorkerId, Guid ProjectId, string EnvironmentDigest,
    bool EnableObservedRuns = false, string? RuntimeImageId = null, bool EnableRecovery = false, bool EnableEnvironmentCoordination = false,
    bool EnableAllProjects = false, bool EnableNativeWorkspace = false, bool EnableMarketDatasets = false)
{
    public static ResearchAssignmentAcceptanceOptions Disabled { get; } = new(false, "", Guid.Empty, "");
    public bool Valid => Enabled && ExecutionWire.Identifier(WorkerId) && ExecutionWire.Digest(EnvironmentDigest) &&
        (!EnableMarketDatasets || EnableNativeWorkspace) &&
        (!EnableNativeWorkspace || (EnableObservedRuns && EnableRecovery && EnableEnvironmentCoordination)) &&
        (!EnableObservedRuns || ExecutionWire.Digest(RuntimeImageId)) && (!EnableEnvironmentCoordination || EnableObservedRuns) &&
        (EnableAllProjects
            ? ProjectId == Guid.Empty && EnableObservedRuns && EnableRecovery && EnableEnvironmentCoordination
            : ProjectId != Guid.Empty);

    // Project scope is dispatch authority, not public project ownership.
    // Ownership, immutable revision, attempt and lease checks remain mandatory.
    public bool AllowsProject(Guid projectId) =>
        Valid && projectId != Guid.Empty && (EnableAllProjects || projectId == ProjectId);
}

public interface IResearchAssignmentAcceptance
{
    Task<bool> ReadyAsync(string workerId, string token, CancellationToken ct);
    Task<ExecutionReply> ExchangeAsync(WorkerDeliveryRequest request, string token, CancellationToken ct);
}

/// <summary>Exact existing Rust Job shape; not a public QEC job or launch grant.</summary>
public sealed record ResearchWorkerAssignment(WorkerAttemptKey Key, string ResearcherId, string RevisionId,
    string SourceDigest, string EnvironmentDigest, string EntryId, string EntryPath, string Mode,
    string PolicyVersion, string ResourceProfileId, string Metadata, string ArchiveHex,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? WorkingDirectory = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorkerMarketDataset>? MarketDatasets = null);
