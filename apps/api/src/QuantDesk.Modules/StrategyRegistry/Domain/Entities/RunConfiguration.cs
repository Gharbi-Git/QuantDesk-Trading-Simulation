
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Entities;

public sealed class RunConfiguration
{
    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public string Name { get; private set; } =
        string.Empty;

    public string NormalizedName { get; private set; } =
        string.Empty;

    public string EntryPointFileId { get; private set; } =
        string.Empty;

    public ResearchExecutionMode Mode { get; private set; }

    public string? EnvironmentProfileId { get; private set; }

    public string? ResourceProfileId { get; private set; }

    public string ParametersJson { get; private set; } =
        ExecutionParameterRules.EmptyParameters;

    public string WorkingDirectory { get; private set; } = string.Empty;

    public long Version { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    private RunConfiguration() { }

    public static RunConfiguration Create(
        ResearchProject project,
        WorkspaceSnapshot workspace,
        string name,
        string entryPointFileId,
        DateTime utcNow,
        ResearchExecutionMode mode =
            ResearchExecutionMode.Script,
        string? environmentProfileId = null,
        string? resourceProfileId = null,
        string? parametersJson = null,
        string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(project);

        ArgumentNullException.ThrowIfNull(workspace);

        EnsureProjectIsActive(project);

        EnsureUtc(utcNow);

        if (utcNow < project.CreatedAtUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(utcNow),
                "A run configuration cannot precede its project.");
        }

        var validatedName =
            RunConfigurationRules.ValidateName(name);

        var validatedEntryPoint =
            RunConfigurationRules.ValidateEntryPoint(
                entryPointFileId,
                workspace);

        var validatedMode =
            RunConfigurationRules.ValidateMode(mode);

        var validatedEnvironment =
            RunConfigurationRules.ValidateProfileId(
                environmentProfileId);

        var validatedResources =
            RunConfigurationRules.ValidateProfileId(
                resourceProfileId);

        var validatedParameters =
            ExecutionParameterRules.Validate(parametersJson);

        return new RunConfiguration
        {
            Id = Guid.NewGuid(),

            ProjectId = project.Id,

            Name = validatedName,

            NormalizedName =
                RunConfigurationRules.NormalizeName(
                    validatedName),

            EntryPointFileId = validatedEntryPoint,

            Mode = validatedMode,

            EnvironmentProfileId = validatedEnvironment,

            ResourceProfileId = validatedResources,

            ParametersJson = validatedParameters,

            WorkingDirectory = ValidateDirectory(workspace, workingDirectory ?? ""),

            Version = 0,

            CreatedAtUtc = utcNow,

            UpdatedAtUtc = utcNow
        };
    }

    public void Update(
        ResearchProject project,
        WorkspaceSnapshot workspace,
        string name,
        string entryPointFileId,
        ResearchExecutionMode mode,
        string? environmentProfileId,
        string? resourceProfileId,
        DateTime utcNow,
        string? parametersJson = null,
        string? workingDirectory = null)
    {
        EnsureOwningProject(project);

        ArgumentNullException.ThrowIfNull(workspace);

        EnsureValidMutationTime(utcNow);

        var validatedName =
            RunConfigurationRules.ValidateName(name);

        var normalizedName =
            RunConfigurationRules.NormalizeName(
                validatedName);

        var validatedEntryPoint =
            WorkspacePathRules.ValidateIdentifier(
                entryPointFileId);

        // Existing broken references may be retained.
        //
        // A changed entry point must reference a
        // currently existing Python file.

        if (!string.Equals(
                EntryPointFileId,
                validatedEntryPoint,
                StringComparison.Ordinal))
        {
            RunConfigurationRules.ValidateEntryPoint(
                validatedEntryPoint,
                workspace);
        }

        var validatedMode =
            RunConfigurationRules.ValidateMode(mode);

        var validatedEnvironment =
            RunConfigurationRules.ValidateProfileId(
                environmentProfileId);

        var validatedResources =
            RunConfigurationRules.ValidateProfileId(
                resourceProfileId);

        // An omitted parameter document preserves
        // the existing configuration parameters.
        //
        // An explicit empty JSON object clears them.

        var validatedParameters = parametersJson is null
            ? ParametersJson
            : ExecutionParameterRules.Validate(parametersJson);

        var validatedDirectory = workingDirectory is null || workingDirectory == WorkingDirectory
            ? WorkingDirectory
            : ValidateDirectory(workspace, workingDirectory);

        // Identical updates do not advance the
        // optimistic concurrency version.

        if (Name == validatedName &&
            EntryPointFileId == validatedEntryPoint &&
            Mode == validatedMode &&
            EnvironmentProfileId == validatedEnvironment &&
            ResourceProfileId == validatedResources &&
            ParametersJson == validatedParameters &&
            WorkingDirectory == validatedDirectory)
        {
            return;
        }

        // Validate everything before modifying
        // any existing configuration state.

        var nextVersion = checked(Version + 1);

        Name = validatedName;

        NormalizedName = normalizedName;

        EntryPointFileId = validatedEntryPoint;

        Mode = validatedMode;

        EnvironmentProfileId = validatedEnvironment;

        ResourceProfileId = validatedResources;

        ParametersJson = validatedParameters;

        WorkingDirectory = validatedDirectory;

        UpdatedAtUtc = utcNow;

        Version = nextVersion;
    }

    private static string ValidateDirectory(WorkspaceSnapshot workspace, string value)
    {
        if (value.Length == 0) return value;
        WorkspacePathRules.ValidateRelativePath(value);
        if (!workspace.Nodes.Any(node => node.IsFolder && workspace.GetPath(node.Id) == value))
            throw new ArgumentException("Working directory must be an existing project folder.", nameof(value));
        return value;
    }

    public bool HasValidEntryPoint(
        WorkspaceSnapshot workspace)
    {
        return RunConfigurationRules.IsValidEntryPoint(
            EntryPointFileId,
            workspace);
    }

    public string ResolveEntryPointPath(
        WorkspaceSnapshot workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        return workspace.ResolvePythonEntryPoint(
            EntryPointFileId);
    }

    private void EnsureOwningProject(
        ResearchProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        if (project.Id != ProjectId)
        {
            throw new ArgumentException(
                "The configuration belongs to another project.",
                nameof(project));
        }

        EnsureProjectIsActive(project);
    }

    private static void EnsureProjectIsActive(
        ResearchProject project)
    {
        if (project.Id == Guid.Empty)
        {
            throw new ArgumentException(
                "A valid project identifier is required.",
                nameof(project));
        }

        if (project.IsDeleted)
        {
            throw new InvalidOperationException(
                "A deleted project cannot modify run configurations.");
        }
    }

    private void EnsureValidMutationTime(
        DateTime utcNow)
    {
        EnsureUtc(utcNow);

        if (utcNow < UpdatedAtUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(utcNow),
                "Mutation time cannot precede the last update.");
        }
    }

    private static void EnsureUtc(
        DateTime value)
    {
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException(
                "The timestamp must be UTC.",
                nameof(value));
        }
    }
}
