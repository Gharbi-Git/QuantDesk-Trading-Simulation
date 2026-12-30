
namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public enum ResearchRunConfigurationCommandStatus
{
    Success = 1,

    InvalidInput = 2,

    ProjectNotFound = 3,

    ConfigurationNotFound = 4,

    NameConflict = 5,

    VersionConflict = 6,

    WorkspaceRevisionConflict = 7,

    LimitExceeded = 8,

    EntryPointUnavailable = 9
}

public sealed class ResearchRunConfigurationCommandResult
{
    private ResearchRunConfigurationCommandResult(
        ResearchRunConfigurationCommandStatus status,
        ResearchRunConfigurationSnapshot? configuration)
    {
        Status = status;

        Configuration = configuration;
    }

    public ResearchRunConfigurationCommandStatus Status
    {
        get;
    }

    public ResearchRunConfigurationSnapshot? Configuration
    {
        get;
    }

    public bool IsSuccess =>
        Status ==
        ResearchRunConfigurationCommandStatus.Success;

    public static ResearchRunConfigurationCommandResult Success(
        ResearchRunConfigurationSnapshot configuration)
    {
        ArgumentNullException.ThrowIfNull(
            configuration);

        return new ResearchRunConfigurationCommandResult(
            ResearchRunConfigurationCommandStatus.Success,
            configuration);
    }

    public static ResearchRunConfigurationCommandResult Failure(
        ResearchRunConfigurationCommandStatus status)
    {
        if (!Enum.IsDefined(status) ||
            status ==
            ResearchRunConfigurationCommandStatus.Success)
        {
            throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "A valid failure status is required.");
        }

        return new ResearchRunConfigurationCommandResult(
            status,
            null);
    }

    public static ResearchRunConfigurationCommandResult
        InvalidInput()
    {
        return Failure(
            ResearchRunConfigurationCommandStatus.InvalidInput);
    }

    public static ResearchRunConfigurationCommandResult
        ProjectNotFound()
    {
        return Failure(
            ResearchRunConfigurationCommandStatus.ProjectNotFound);
    }

    public static ResearchRunConfigurationCommandResult
        ConfigurationNotFound()
    {
        return Failure(
            ResearchRunConfigurationCommandStatus
                .ConfigurationNotFound);
    }

    public static ResearchRunConfigurationCommandResult
        NameConflict()
    {
        return Failure(
            ResearchRunConfigurationCommandStatus.NameConflict);
    }

    public static ResearchRunConfigurationCommandResult
        VersionConflict()
    {
        return Failure(
            ResearchRunConfigurationCommandStatus.VersionConflict);
    }

    public static ResearchRunConfigurationCommandResult
        WorkspaceRevisionConflict()
    {
        return Failure(
            ResearchRunConfigurationCommandStatus
                .WorkspaceRevisionConflict);
    }

    public static ResearchRunConfigurationCommandResult
        LimitExceeded()
    {
        return Failure(
            ResearchRunConfigurationCommandStatus.LimitExceeded);
    }

    public static ResearchRunConfigurationCommandResult
        EntryPointUnavailable()
    {
        return Failure(
            ResearchRunConfigurationCommandStatus
                .EntryPointUnavailable);
    }
}
