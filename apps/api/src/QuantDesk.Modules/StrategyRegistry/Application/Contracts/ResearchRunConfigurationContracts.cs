
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public sealed record CreateResearchRunConfigurationRequest(
    string? Name,
    string? EntryPointFileId,
    ResearchExecutionMode Mode,
    Guid ExpectedRevisionId,
    string? EnvironmentProfileId = null,
    string? ResourceProfileId = null,
    string? ParametersJson = null,
    string? WorkingDirectory = null)
{
    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Name)
        && !string.IsNullOrWhiteSpace(EntryPointFileId)
        && Enum.IsDefined(Mode)
        && ExpectedRevisionId != Guid.Empty;
}

public sealed record UpdateResearchRunConfigurationRequest(
    string? Name,
    string? EntryPointFileId,
    ResearchExecutionMode Mode,
    Guid ExpectedRevisionId,
    long ExpectedVersion,
    string? EnvironmentProfileId = null,
    string? ResourceProfileId = null,
    string? ParametersJson = null,
    string? WorkingDirectory = null)
{
    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Name)
        && !string.IsNullOrWhiteSpace(EntryPointFileId)
        && Enum.IsDefined(Mode)
        && ExpectedRevisionId != Guid.Empty
        && ExpectedVersion >= 0;
}

public sealed record DeleteResearchRunConfigurationRequest(
    long ExpectedVersion)
{
    public bool IsValid =>
        ExpectedVersion >= 0;
}

// Immutable application representation of a
// persisted run configuration.

public sealed record ResearchRunConfigurationSnapshot(
    Guid Id,
    Guid ProjectId,
    string Name,
    string EntryPointFileId,
    ResearchExecutionMode Mode,
    string? EnvironmentProfileId,
    string? ResourceProfileId,
    string ParametersJson,
    long Version,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string WorkingDirectory = "")
{
    public static ResearchRunConfigurationSnapshot
        FromConfiguration(
            RunConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(
            configuration);

        return new ResearchRunConfigurationSnapshot(
            configuration.Id,
            configuration.ProjectId,
            configuration.Name,
            configuration.EntryPointFileId,
            configuration.Mode,
            configuration.EnvironmentProfileId,
            configuration.ResourceProfileId,
            configuration.ParametersJson,
            configuration.Version,
            configuration.CreatedAtUtc,
            configuration.UpdatedAtUtc,
            configuration.WorkingDirectory);
    }
}

// Entry-point availability is calculated against
// a workspace rather than persisted independently.

public enum ResearchRunConfigurationEntryPointStatus
{
    Available = 1,

    Missing = 2,

    NotPythonFile = 3,

    NoSavedWorkspace = 4
}

public sealed record ResearchRunConfigurationEntryPoint(
    ResearchRunConfigurationEntryPointStatus Status,
    string? Path)
{
    public bool IsAvailable =>
        Status ==
        ResearchRunConfigurationEntryPointStatus.Available;

    public static ResearchRunConfigurationEntryPoint Resolve(
        string entryPointFileId,
        WorkspaceSnapshot? workspace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            entryPointFileId);

        if (workspace is null)
        {
            return new ResearchRunConfigurationEntryPoint(
                ResearchRunConfigurationEntryPointStatus
                    .NoSavedWorkspace,
                null);
        }

        if (!workspace.ContainsNode(entryPointFileId))
        {
            return new ResearchRunConfigurationEntryPoint(
                ResearchRunConfigurationEntryPointStatus
                    .Missing,
                null);
        }

        var node =
            workspace.GetNode(entryPointFileId);

        var path =
            workspace.GetPath(entryPointFileId);

        if (!node.IsPythonFile)
        {
            return new ResearchRunConfigurationEntryPoint(
                ResearchRunConfigurationEntryPointStatus
                    .NotPythonFile,
                path);
        }

        return new ResearchRunConfigurationEntryPoint(
            ResearchRunConfigurationEntryPointStatus
                .Available,
            path);
    }
}

// Read operations provide configuration metadata
// together with resolved entry-point availability.

public sealed record ResearchRunConfigurationView(
    ResearchRunConfigurationSnapshot Configuration,
    ResearchRunConfigurationEntryPoint EntryPoint,
    Guid? WorkspaceRevisionId);

// A project can contain at most 50 configurations.
//
// The complete collection is returned without
// introducing unnecessary pagination.

public sealed record ResearchRunConfigurationList(
    Guid ProjectId,
    Guid? CurrentRevisionId,
    long CurrentRevisionNumber,
    IReadOnlyList<ResearchRunConfigurationView> Items);
