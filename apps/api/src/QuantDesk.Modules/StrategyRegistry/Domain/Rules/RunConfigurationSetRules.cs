using QuantDesk.Modules.StrategyRegistry.Domain.Entities;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class RunConfigurationSetRules
{
    public static IReadOnlyList<RunConfiguration> Validate(
        Guid projectId,
        IEnumerable<RunConfiguration> configurations)
    {
        if (projectId == Guid.Empty)
        {
            throw new ArgumentException(
                "A valid project identifier is required.",
                nameof(projectId));
        }

        ArgumentNullException.ThrowIfNull(configurations);

        var validated = new List<RunConfiguration>();

        var identifiers = new HashSet<Guid>();

        var normalizedNames = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var configuration in configurations)
        {
            if (configuration is null)
            {
                throw new ArgumentException(
                    "Run configurations cannot be null.",
                    nameof(configurations));
            }

            if (validated.Count >=
                RunConfigurationRules.MaxConfigurationsPerProject)
            {
                throw new ArgumentException(
                    "The project exceeds its maximum run configuration count.",
                    nameof(configurations));
            }

            if (configuration.ProjectId != projectId)
            {
                throw new ArgumentException(
                    "A run configuration belongs to another project.",
                    nameof(configurations));
            }

            if (configuration.Id == Guid.Empty)
            {
                throw new ArgumentException(
                    "A run configuration has an invalid identifier.",
                    nameof(configurations));
            }

            var expectedName =
                RunConfigurationRules.ValidateName(
                    configuration.Name);

            var expectedNormalizedName =
                RunConfigurationRules.NormalizeName(
                    configuration.Name);

            if (!string.Equals(
                    configuration.Name,
                    expectedName,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    configuration.NormalizedName,
                    expectedNormalizedName,
                    StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "A run configuration has inconsistent name metadata.",
                    nameof(configurations));
            }

            WorkspacePathRules.ValidateIdentifier(
                configuration.EntryPointFileId);

            RunConfigurationRules.ValidateMode(
                configuration.Mode);

            RunConfigurationRules.ValidateProfileId(
                configuration.EnvironmentProfileId);

            RunConfigurationRules.ValidateProfileId(
                configuration.ResourceProfileId);

            if (configuration.ParametersJson is null)
            {
                throw new ArgumentException(
                    "A run configuration has missing parameter metadata.",
                    nameof(configurations));
            }

            ExecutionParameterRules.Validate(
                configuration.ParametersJson);

            if (configuration.Version < 0 ||
                configuration.CreatedAtUtc.Kind != DateTimeKind.Utc ||
                configuration.UpdatedAtUtc.Kind != DateTimeKind.Utc ||
                configuration.UpdatedAtUtc <
                    configuration.CreatedAtUtc)
            {
                throw new ArgumentException(
                    "A run configuration has invalid lifecycle metadata.",
                    nameof(configurations));
            }

            if (!identifiers.Add(configuration.Id))
            {
                throw new ArgumentException(
                    "Duplicate run configuration identifier.",
                    nameof(configurations));
            }

            if (!normalizedNames.Add(
                    configuration.NormalizedName))
            {
                throw new ArgumentException(
                    $"Duplicate run configuration name: {configuration.Name}.",
                    nameof(configurations));
            }

            validated.Add(configuration);
        }

        return validated.AsReadOnly();
    }
}