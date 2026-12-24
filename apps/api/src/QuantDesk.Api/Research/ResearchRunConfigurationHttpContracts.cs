
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Api.Research;

// -------------------------------------------------------
// Incoming HTTP request contracts
// -------------------------------------------------------

public sealed record CreateResearchRunConfigurationBody(
    string? Name,
    string? EntryPointFileId,
    string? Mode,
    Guid? ExpectedRevisionId,
    string? EnvironmentProfileId = null,
    string? ResourceProfileId = null,
    JsonElement? Parameters = null,
    string? WorkingDirectory = null);

public sealed record UpdateResearchRunConfigurationBody(
    string? Name,
    string? EntryPointFileId,
    string? Mode,
    Guid? ExpectedRevisionId,
    long? ExpectedVersion,
    string? EnvironmentProfileId = null,
    string? ResourceProfileId = null,
    JsonElement? Parameters = null,
    string? WorkingDirectory = null);

// -------------------------------------------------------
// Outgoing HTTP response contracts
// -------------------------------------------------------

public sealed record ResearchRunConfigurationResponse(
    Guid Id,
    Guid ProjectId,
    string Name,
    string EntryPointFileId,
    string Mode,
    string? EnvironmentProfileId,
    string? ResourceProfileId,
    JsonElement Parameters,
    long Version,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string WorkingDirectory = "")
{
    public static ResearchRunConfigurationResponse FromSnapshot(
        ResearchRunConfigurationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // ParametersJson is already validated by
        // the existing domain representation.

        using var document =
            JsonDocument.Parse(snapshot.ParametersJson);

        if (document.RootElement.ValueKind !=
            JsonValueKind.Object)
        {
            throw new InvalidDataException(
                "Persisted configuration parameters must be a JSON object.");
        }

        return new ResearchRunConfigurationResponse(
            snapshot.Id,
            snapshot.ProjectId,
            snapshot.Name,
            snapshot.EntryPointFileId,
            ResearchRunConfigurationWire.ModeToWire(
                snapshot.Mode),
            snapshot.EnvironmentProfileId,
            snapshot.ResourceProfileId,

            // Clone the element so it remains usable
            // after the JsonDocument is disposed.
            document.RootElement.Clone(),

            snapshot.Version,
            snapshot.CreatedAtUtc,
            snapshot.UpdatedAtUtc,
            snapshot.WorkingDirectory);
    }
}

public sealed record ResearchRunConfigurationEntryPointResponse(
    string Status,
    string? Path,
    bool IsAvailable)
{
    public static ResearchRunConfigurationEntryPointResponse
        FromEntryPoint(
            ResearchRunConfigurationEntryPoint entryPoint)
    {
        ArgumentNullException.ThrowIfNull(entryPoint);

        return new ResearchRunConfigurationEntryPointResponse(
            ResearchRunConfigurationWire.StatusToWire(
                entryPoint.Status),
            entryPoint.Path,
            entryPoint.IsAvailable);
    }
}

public sealed record ResearchRunConfigurationViewResponse(
    ResearchRunConfigurationResponse Configuration,
    ResearchRunConfigurationEntryPointResponse EntryPoint,
    Guid? WorkspaceRevisionId)
{
    public static ResearchRunConfigurationViewResponse FromView(
        ResearchRunConfigurationView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        return new ResearchRunConfigurationViewResponse(
            ResearchRunConfigurationResponse.FromSnapshot(
                view.Configuration),

            ResearchRunConfigurationEntryPointResponse
                .FromEntryPoint(view.EntryPoint),

            view.WorkspaceRevisionId);
    }
}

public sealed record ResearchRunConfigurationListResponse(
    Guid ProjectId,
    Guid? CurrentRevisionId,
    long CurrentRevisionNumber,
    IReadOnlyList<ResearchRunConfigurationViewResponse> Items)
{
    public static ResearchRunConfigurationListResponse FromList(
        ResearchRunConfigurationList list)
    {
        ArgumentNullException.ThrowIfNull(list);

        var items =
            list.Items
                .Select(
                    ResearchRunConfigurationViewResponse.FromView)
                .ToArray();

        return new ResearchRunConfigurationListResponse(
            list.ProjectId,
            list.CurrentRevisionId,
            list.CurrentRevisionNumber,
            Array.AsReadOnly(items));
    }
}

// -------------------------------------------------------
// Explicit stable wire representations
// -------------------------------------------------------

public static class ResearchRunConfigurationWire
{
    public static string ModeToWire(
        ResearchExecutionMode mode)
    {
        return mode switch
        {
            ResearchExecutionMode.Script =>
                "script",

            ResearchExecutionMode.Research =>
                "research",

            ResearchExecutionMode.Model =>
                "model",

            ResearchExecutionMode.Backtest =>
                "backtest",

            ResearchExecutionMode.Simulation =>
                "simulation",

            _ => throw new ArgumentOutOfRangeException(
                nameof(mode),
                mode,
                "Unsupported execution mode.")
        };
    }

    public static bool TryParseMode(
        string? value,
        out ResearchExecutionMode mode)
    {
        mode = value switch
        {
            "script" =>
                ResearchExecutionMode.Script,

            "research" =>
                ResearchExecutionMode.Research,

            "model" =>
                ResearchExecutionMode.Model,

            "backtest" =>
                ResearchExecutionMode.Backtest,

            "simulation" =>
                ResearchExecutionMode.Simulation,

            _ => default
        };

        return Enum.IsDefined(mode);
    }

    public static string StatusToWire(
        ResearchRunConfigurationEntryPointStatus status)
    {
        return status switch
        {
            ResearchRunConfigurationEntryPointStatus.Available =>
                "available",

            ResearchRunConfigurationEntryPointStatus.Missing =>
                "missing",

            ResearchRunConfigurationEntryPointStatus.NotPythonFile =>
                "not-python-file",

            ResearchRunConfigurationEntryPointStatus.NoSavedWorkspace =>
                "no-saved-workspace",

            _ => throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "Unsupported entry-point status.")
        };
    }
}

// -------------------------------------------------------
// Strict JSON deserialization and request mapping
// -------------------------------------------------------

public static class ResearchRunConfigurationRequestMapper
{
    private static readonly JsonSerializerOptions StrictJson =
        new(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false,

            UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow,

            NumberHandling =
                JsonNumberHandling.Strict,

            RespectRequiredConstructorParameters = true,

            AllowDuplicateProperties = false,

            MaxDepth = 32
        };

    public static CreateResearchRunConfigurationBody?
        DeserializeCreate(ReadOnlySpan<byte> json)
    {
        return JsonSerializer.Deserialize<
            CreateResearchRunConfigurationBody>(
                json,
                StrictJson);
    }

    public static UpdateResearchRunConfigurationBody?
        DeserializeUpdate(ReadOnlySpan<byte> json)
    {
        return JsonSerializer.Deserialize<
            UpdateResearchRunConfigurationBody>(
                json,
                StrictJson);
    }

    public static bool TryMap(
        CreateResearchRunConfigurationBody? body,

        [NotNullWhen(true)]
        out CreateResearchRunConfigurationRequest? request)
    {
        request = null;

        if (body is null ||
            body.ExpectedRevisionId is not Guid revisionId ||
            !ResearchRunConfigurationWire.TryParseMode(
                body.Mode,
                out var mode) ||
            !TryReadParameters(
                body.Parameters,
                out var parametersJson))
        {
            return false;
        }

        var candidate =
            new CreateResearchRunConfigurationRequest(
                body.Name,
                body.EntryPointFileId,
                mode,
                revisionId,
                body.EnvironmentProfileId,
                body.ResourceProfileId,
                parametersJson,
                body.WorkingDirectory);

        if (!candidate.IsValid)
        {
            return false;
        }

        request = candidate;

        return true;
    }

    public static bool TryMap(
        UpdateResearchRunConfigurationBody? body,

        [NotNullWhen(true)]
        out UpdateResearchRunConfigurationRequest? request)
    {
        request = null;

        if (body is null ||
            body.ExpectedRevisionId is not Guid revisionId ||
            body.ExpectedVersion is not long expectedVersion ||
            !ResearchRunConfigurationWire.TryParseMode(
                body.Mode,
                out var mode) ||
            !TryReadParameters(
                body.Parameters,
                out var parametersJson))
        {
            return false;
        }

        var candidate =
            new UpdateResearchRunConfigurationRequest(
                body.Name,
                body.EntryPointFileId,
                mode,
                revisionId,
                expectedVersion,
                body.EnvironmentProfileId,
                body.ResourceProfileId,
                parametersJson,
                body.WorkingDirectory);

        if (!candidate.IsValid)
        {
            return false;
        }

        request = candidate;

        return true;
    }

    private static bool TryReadParameters(
        JsonElement? parameters,
        out string? parametersJson)
    {
        parametersJson = null;

        // On creation, omitted or null parameters
        // use the existing domain default.
        //
        // On update, omitted or null parameters
        // preserve the existing parameter object.

        if (!parameters.HasValue ||
            parameters.Value.ValueKind ==
                JsonValueKind.Null)
        {
            return true;
        }

        if (parameters.Value.ValueKind !=
            JsonValueKind.Object)
        {
            return false;
        }

        // Keep the original JSON representation.
        //
        // Detailed validation of nested properties,
        // numeric values, depth, Unicode and quotas
        // remains the responsibility of the domain.

        parametersJson =
            parameters.Value.GetRawText();

        return true;
    }
}
