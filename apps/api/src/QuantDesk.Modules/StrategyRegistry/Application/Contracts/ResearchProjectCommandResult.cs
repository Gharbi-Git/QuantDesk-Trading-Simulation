namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public enum ResearchProjectCommandStatus
{
    Success = 1,

    InvalidInput = 2,

    NotFound = 3,

    NameConflict = 4,

    VersionConflict = 5
}

/// <summary>
/// Expected business outcomes for project commands.
/// Infrastructure failures are not represented
/// as ordinary business results.
/// </summary>
public sealed class ResearchProjectCommandResult
{
    private ResearchProjectCommandResult(
        ResearchProjectCommandStatus status,
        ResearchProjectSnapshot? project)
    {
        Status = status;

        Project = project;
    }

    public ResearchProjectCommandStatus Status { get; }

    public ResearchProjectSnapshot? Project { get; }

    public bool IsSuccess =>
        Status == ResearchProjectCommandStatus.Success;

    public static ResearchProjectCommandResult Success(
        ResearchProjectSnapshot project)
    {
        ArgumentNullException.ThrowIfNull(project);

        return new ResearchProjectCommandResult(
            ResearchProjectCommandStatus.Success,
            project);
    }

    public static ResearchProjectCommandResult InvalidInput()
    {
        return Failure(
            ResearchProjectCommandStatus.InvalidInput);
    }

    public static ResearchProjectCommandResult NotFound()
    {
        return Failure(
            ResearchProjectCommandStatus.NotFound);
    }

    public static ResearchProjectCommandResult NameConflict()
    {
        return Failure(
            ResearchProjectCommandStatus.NameConflict);
    }

    public static ResearchProjectCommandResult VersionConflict()
    {
        return Failure(
            ResearchProjectCommandStatus.VersionConflict);
    }

    private static ResearchProjectCommandResult Failure(
        ResearchProjectCommandStatus status)
    {
        return new ResearchProjectCommandResult(
            status,
            null);
    }
}