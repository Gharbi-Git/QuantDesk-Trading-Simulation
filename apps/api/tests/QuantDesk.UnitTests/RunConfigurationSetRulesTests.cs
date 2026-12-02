using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class RunConfigurationSetRulesTests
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
        string name)
    {
        return RunConfiguration.Create(
            project,
            CreateWorkspace(),
            name,
            "main",
            Now);
    }

    [Fact]
    public void EmptyCollectionIsAccepted()
    {
        var project = CreateProject();

        var result = RunConfigurationSetRules.Validate(
            project.Id,
            Array.Empty<RunConfiguration>());

        Assert.Empty(result);
    }

    [Fact]
    public void UniqueConfigurationNamesAreAccepted()
    {
        var project = CreateProject();

        var configurations = new[]
        {
            CreateConfiguration(project, "Pricing"),
            CreateConfiguration(project, "Calibration")
        };

        var result = RunConfigurationSetRules.Validate(
            project.Id,
            configurations);

        Assert.Equal(2, result.Count);
    }

    [Theory]
    [InlineData("Pricing", "Pricing")]
    [InlineData("Pricing", "PRICING")]
    [InlineData("Pricing", "  Pricing  ")]
    [InlineData("Caf\u00E9", "Cafe\u0301")]
    public void DuplicateNormalizedNamesAreRejected(
        string first,
        string second)
    {
        var project = CreateProject();

        var configurations = new[]
        {
            CreateConfiguration(project, first),
            CreateConfiguration(project, second)
        };

        Assert.Throws<ArgumentException>(() =>
            RunConfigurationSetRules.Validate(
                project.Id,
                configurations));
    }

    [Fact]
    public void DuplicateConfigurationIdentityIsRejected()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project, "Pricing");

        Assert.Throws<ArgumentException>(() =>
            RunConfigurationSetRules.Validate(
                project.Id,
                new[] { configuration, configuration }));
    }

    [Fact]
    public void CrossProjectConfigurationIsRejected()
    {
        var firstProject = CreateProject();

        var secondProject = CreateProject();

        var configurations = new[]
        {
            CreateConfiguration(firstProject, "Pricing"),
            CreateConfiguration(secondProject, "Calibration")
        };

        Assert.Throws<ArgumentException>(() =>
            RunConfigurationSetRules.Validate(
                firstProject.Id,
                configurations));
    }

    [Fact]
    public void SameNameIsAllowedInDifferentProjects()
    {
        var firstProject = CreateProject();

        var secondProject = CreateProject();

        var first = CreateConfiguration(
            firstProject,
            "Main");

        var second = CreateConfiguration(
            secondProject,
            "Main");

        Assert.Single(
            RunConfigurationSetRules.Validate(
                firstProject.Id,
                new[] { first }));

        Assert.Single(
            RunConfigurationSetRules.Validate(
                secondProject.Id,
                new[] { second }));
    }

    [Fact]
    public void MultipleConfigurationsCanUseSameScript()
    {
        var project = CreateProject();

        var configurations = new[]
        {
            CreateConfiguration(project, "Standard"),
            CreateConfiguration(project, "Research")
        };

        var result = RunConfigurationSetRules.Validate(
            project.Id,
            configurations);

        Assert.Equal(2, result.Count);

        Assert.Equal(
            result[0].EntryPointFileId,
            result[1].EntryPointFileId);
    }

    [Fact]
    public void MaximumConfigurationCountIsAccepted()
    {
        var project = CreateProject();

        var configurations = Enumerable.Range(
                0,
                RunConfigurationRules.MaxConfigurationsPerProject)
            .Select(index =>
                CreateConfiguration(
                    project,
                    $"Configuration {index}"));

        var result = RunConfigurationSetRules.Validate(
            project.Id,
            configurations);

        Assert.Equal(50, result.Count);
    }

    [Fact]
    public void ExcessiveConfigurationCountIsRejected()
    {
        var project = CreateProject();

        var configurations = Enumerable.Range(
                0,
                RunConfigurationRules.MaxConfigurationsPerProject + 1)
            .Select(index =>
                CreateConfiguration(
                    project,
                    $"Configuration {index}"));

        Assert.Throws<ArgumentException>(() =>
            RunConfigurationSetRules.Validate(
                project.Id,
                configurations));
    }

    [Fact]
    public void ExistingBrokenEntryPointIsPermitted()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project, "Main");

        var emptyWorkspace = WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());

        Assert.False(
            configuration.HasValidEntryPoint(
                emptyWorkspace));

        var result = RunConfigurationSetRules.Validate(
            project.Id,
            new[] { configuration });

        Assert.Single(result);
    }

    [Fact]
    public void NullConfigurationIsRejected()
    {
        var project = CreateProject();

        Assert.Throws<ArgumentException>(() =>
            RunConfigurationSetRules.Validate(
                project.Id,
                new RunConfiguration[] { null! }));
    }

    [Fact]
    public void NullCollectionIsRejected()
    {
        var project = CreateProject();

        Assert.Throws<ArgumentNullException>(() =>
            RunConfigurationSetRules.Validate(
                project.Id,
                null!));
    }

    [Fact]
    public void EmptyProjectIdentifierIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            RunConfigurationSetRules.Validate(
                Guid.Empty,
                Array.Empty<RunConfiguration>()));
    }

    [Fact]
    public void ValidatedCollectionDoesNotDependOnInputList()
    {
        var project = CreateProject();

        var input = new List<RunConfiguration>
        {
            CreateConfiguration(project, "Main")
        };

        var result = RunConfigurationSetRules.Validate(
            project.Id,
            input);

        input.Clear();

        Assert.Single(result);
    }

    [Fact]
    public void ValidatedCollectionCannotBeModified()
    {
        var project = CreateProject();

        var result = RunConfigurationSetRules.Validate(
            project.Id,
            new[]
            {
                CreateConfiguration(project, "Main")
            });

        var collection =
            Assert.IsAssignableFrom<IList<RunConfiguration>>(
                result);

        Assert.Throws<NotSupportedException>(() =>
            collection.Add(
                CreateConfiguration(project, "Second")));
    }
}