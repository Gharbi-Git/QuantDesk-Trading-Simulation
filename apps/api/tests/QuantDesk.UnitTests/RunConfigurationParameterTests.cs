using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class RunConfigurationParameterTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static ResearchProject CreateProject()
    {
        return ResearchProject.Create(
            Guid.NewGuid(),
            "Quantitative Research",
            ResearchProjectTemplate.Blank,
            Now);
    }

    private static WorkspaceSnapshot CreateWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.py",
                    "print(1)")
            });
    }

    private static RunConfiguration CreateConfiguration(
        ResearchProject project,
        string? parametersJson = null)
    {
        return RunConfiguration.Create(
            project,
            CreateWorkspace(),
            "Pricing Model",
            "main",
            Now,
            parametersJson: parametersJson);
    }

    [Fact]
    public void ConfigurationDefaultsToEmptyParameters()
    {
        var configuration =
            CreateConfiguration(CreateProject());

        Assert.Equal(
            "{}",
            configuration.ParametersJson);
    }

    [Fact]
    public void ConfigurationPreservesValidatedParameters()
    {
        const string json =
            "{\"volatility\":0.25,\"seed\":42}";

        var configuration =
            CreateConfiguration(
                CreateProject(),
                json);

        Assert.Equal(
            json,
            configuration.ParametersJson);

        Assert.Equal(
            0L,
            configuration.Version);
    }

    [Fact]
    public void InvalidParametersPreventConfigurationCreation()
    {
        Assert.Throws<ArgumentException>(() =>
            CreateConfiguration(
                CreateProject(),
                "{\"price\":0.10000000000000001}"));
    }

    [Fact]
    public void UpdatingParametersAdvancesVersion()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        const string parameters =
            "{\"iterations\":100000}";

        var updatedAt = Now.AddMinutes(1);

        configuration.Update(
            project,
            CreateWorkspace(),
            configuration.Name,
            configuration.EntryPointFileId,
            configuration.Mode,
            null,
            null,
            updatedAt,
            parameters);

        Assert.Equal(
            parameters,
            configuration.ParametersJson);

        Assert.Equal(
            1L,
            configuration.Version);

        Assert.Equal(
            updatedAt,
            configuration.UpdatedAtUtc);
    }

    [Fact]
    public void IdenticalParametersDoNotAdvanceVersion()
    {
        var project = CreateProject();

        const string parameters =
            "{\"seed\":42}";

        var configuration =
            CreateConfiguration(
                project,
                parameters);

        configuration.Update(
            project,
            CreateWorkspace(),
            configuration.Name,
            configuration.EntryPointFileId,
            configuration.Mode,
            null,
            null,
            Now.AddMinutes(1),
            parameters);

        Assert.Equal(
            0L,
            configuration.Version);

        Assert.Equal(
            Now,
            configuration.UpdatedAtUtc);
    }

    [Fact]
    public void OmittedUpdateParametersPreserveExistingValues()
    {
        var project = CreateProject();

        const string parameters =
            "{\"seed\":42}";

        var configuration =
            CreateConfiguration(
                project,
                parameters);

        configuration.Update(
            project,
            CreateWorkspace(),
            "Renamed Configuration",
            configuration.EntryPointFileId,
            configuration.Mode,
            null,
            null,
            Now.AddMinutes(1));

        Assert.Equal(
            parameters,
            configuration.ParametersJson);

        Assert.Equal(
            "Renamed Configuration",
            configuration.Name);

        Assert.Equal(
            1L,
            configuration.Version);
    }

    [Fact]
    public void ExplicitEmptyObjectClearsParameters()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(
                project,
                "{\"seed\":42}");

        configuration.Update(
            project,
            CreateWorkspace(),
            configuration.Name,
            configuration.EntryPointFileId,
            configuration.Mode,
            null,
            null,
            Now.AddMinutes(1),
            "{}");

        Assert.Equal(
            "{}",
            configuration.ParametersJson);

        Assert.Equal(
            1L,
            configuration.Version);
    }

    [Fact]
    public void InvalidParameterUpdateIsAtomic()
    {
        var project = CreateProject();

        const string originalParameters =
            "{\"seed\":42}";

        var configuration =
            CreateConfiguration(
                project,
                originalParameters);

        Assert.Throws<ArgumentException>(() =>
            configuration.Update(
                project,
                CreateWorkspace(),
                "Changed Name",
                "main",
                ResearchExecutionMode.Simulation,
                "python-default",
                "research",
                Now.AddMinutes(1),
                "{\"seed\":9007199254740992}"));

        Assert.Equal(
            "Pricing Model",
            configuration.Name);

        Assert.Equal(
            ResearchExecutionMode.Script,
            configuration.Mode);

        Assert.Null(
            configuration.EnvironmentProfileId);

        Assert.Null(
            configuration.ResourceProfileId);

        Assert.Equal(
            originalParameters,
            configuration.ParametersJson);

        Assert.Equal(
            0L,
            configuration.Version);

        Assert.Equal(
            Now,
            configuration.UpdatedAtUtc);
    }

    [Fact]
    public void ParameterAndMetadataUpdateAdvancesVersionOnce()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        configuration.Update(
            project,
            CreateWorkspace(),
            "Monte Carlo Simulation",
            "main",
            ResearchExecutionMode.Simulation,
            "python-default",
            "compute",
            Now.AddMinutes(1),
            "{\"iterations\":100000}");

        Assert.Equal(
            1L,
            configuration.Version);

        Assert.Equal(
            ResearchExecutionMode.Simulation,
            configuration.Mode);

        Assert.Equal(
            "compute",
            configuration.ResourceProfileId);

        Assert.Equal(
            "{\"iterations\":100000}",
            configuration.ParametersJson);
    }

    [Fact]
    public void DeletedProjectCannotUpdateParameters()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        project.MarkDeleted(
            Now.AddMinutes(1));

        Assert.Throws<InvalidOperationException>(() =>
            configuration.Update(
                project,
                CreateWorkspace(),
                configuration.Name,
                "main",
                ResearchExecutionMode.Script,
                null,
                null,
                Now.AddMinutes(2),
                "{\"seed\":42}"));

        Assert.Equal(
            "{}",
            configuration.ParametersJson);
    }
}