using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class RunConfigurationRules
{
    public const int MaxConfigurationsPerProject = 50;

    public const int MaxNameLength = 80;

    public static string ValidateName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            throw new ArgumentException(
                "A run configuration name is required.",
                nameof(rawName));
        }

        WorkspacePathRules.GetUtf8ByteCount(rawName);

        var name = rawName.Trim()
            .Normalize(NormalizationForm.FormC);

        if (name.Length is < 1 or > MaxNameLength)
        {
            throw new ArgumentException(
                $"Configuration names must contain 1 to {MaxNameLength} characters.",
                nameof(rawName));
        }

        if (name.Any(char.IsControl))
        {
            throw new ArgumentException(
                "Configuration names cannot contain control characters.",
                nameof(rawName));
        }

        return name;
    }

    public static string NormalizeName(string? rawName)
    {
        return ValidateName(rawName)
            .ToLowerInvariant()
            .Normalize(NormalizationForm.FormC);
    }

    public static ResearchExecutionMode ValidateMode(
        ResearchExecutionMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(mode),
                "Unsupported execution mode.");
        }

        return mode;
    }

    public static string? ValidateProfileId(
        string? profileId)
    {
        // Null represents an omitted profile selector.
        // The execution coordinator resolves the approved
        // default profile at admission time.

        if (profileId is null)
        {
            return null;
        }

        return WorkspacePathRules.ValidateIdentifier(
            profileId);
    }

    public static string ValidateEntryPoint(
        string entryPointFileId,
        WorkspaceSnapshot workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        WorkspacePathRules.ValidateIdentifier(
            entryPointFileId);

        if (!IsValidEntryPoint(
                entryPointFileId,
                workspace))
        {
            throw new ArgumentException(
                "Select an existing Python script.",
                nameof(entryPointFileId));
        }

        return entryPointFileId;
    }

    public static bool IsValidEntryPoint(
        string entryPointFileId,
        WorkspaceSnapshot workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        WorkspacePathRules.ValidateIdentifier(
            entryPointFileId);

        return workspace.ContainsNode(entryPointFileId) &&
            workspace.GetNode(entryPointFileId)
                .IsPythonFile;
    }
}