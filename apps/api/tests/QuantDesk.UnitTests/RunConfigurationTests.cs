using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class RunConfigurationTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static ResearchProject CreateProject()
    {
        return ResearchProject.Create(
            Guid.NewGuid(),
            "Options Research",
            ResearchProjectTemplate.Options,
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
                    "print(1)"),

                WorkspaceNode.CreateFile(
                    "pricing",
                    null,
                    "pricing.py",
                    "print(2)"),

                WorkspaceNode.CreateFile(
                    "readme",
                    null,
                    "README.md",
                    "Research"),

                WorkspaceNode.CreateFolder(
                    "models",
                    null,
                    "models")
            });
    }

    private static WorkspaceSnapshot EmptyWorkspace()
    {
        return WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());
    }

    private static RunConfiguration CreateConfiguration(
        ResearchProject project,
        string name = "Pricing Model")
    {
        return RunConfiguration.Create(
            project,
            CreateWorkspace(),
            name,
            "main",
            Now);
    }

    [Fact]
    public void NativeWorkingDirectoryIsPersistableAndValidated()
    {
        var project = CreateProject();
        var workspace = CreateWorkspace();
        var configuration = RunConfiguration.Create(project, workspace, "Native run",
            "main", Now, workingDirectory: "models");
        Assert.Equal("models", configuration.WorkingDirectory);
        Assert.Throws<ArgumentException>(() => RunConfiguration.Create(project, workspace,
            "Invalid run", "main", Now, workingDirectory: "../models"));
        Assert.Throws<ArgumentException>(() => RunConfiguration.Create(project, workspace,
            "Invalid run", "main", Now, workingDirectory: "main.py"));
        configuration.Update(project, workspace, configuration.Name, configuration.EntryPointFileId,
            configuration.Mode, null, null, Now, workingDirectory: "");
        Assert.Equal("", configuration.WorkingDirectory);
        Assert.Equal(1, configuration.Version);
    }

    [Fact]
    public void CreateInitializesConfiguration()
    {
        var project = CreateProject();

        var configuration = RunConfiguration.Create(
            project,
            CreateWorkspace(),
            "  Pricing Model  ",
            "main",
            Now);

        Assert.NotEqual(
            Guid.Empty,
            configuration.Id);

        Assert.Equal(
            project.Id,
            configuration.ProjectId);

        Assert.Equal(
            "Pricing Model",
            configuration.Name);

        Assert.Equal(
            "pricing model",
            configuration.NormalizedName);

        Assert.Equal(
            "main",
            configuration.EntryPointFileId);

        Assert.Equal(
            ResearchExecutionMode.Script,
            configuration.Mode);

        Assert.Null(
            configuration.EnvironmentProfileId);

        Assert.Null(
            configuration.ResourceProfileId);

        Assert.Equal(
            0L,
            configuration.Version);

        Assert.Equal(
            Now,
            configuration.CreatedAtUtc);

        Assert.Equal(
            Now,
            configuration.UpdatedAtUtc);
    }

    [Fact]
    public void ConfigurationsHaveIndependentIdentities()
    {
        var project = CreateProject();

        var first = CreateConfiguration(project);

        var second = CreateConfiguration(project);

        Assert.NotEqual(first.Id, second.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Invalid\nName")]
    [InlineData("Invalid\tName")]
    [InlineData("Invalid\u0000Name")]
    public void InvalidNamesAreRejected(
        string name)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateConfiguration(
                CreateProject(),
                name));
    }

    [Fact]
    public void MaximumNameLengthIsAccepted()
    {
        var configuration = CreateConfiguration(
            CreateProject(),
            new string('a', 80));

        Assert.Equal(
            80,
            configuration.Name.Length);
    }

    [Fact]
    public void ExcessiveNameLengthIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            CreateConfiguration(
                CreateProject(),
                new string('a', 81)));
    }

    [Fact]
    public void DisplayNamesAreNotFilesystemPaths()
    {
        var configuration = CreateConfiguration(
            CreateProject(),
            "Pricing / Calibration: V2");

        Assert.Equal(
            "Pricing / Calibration: V2",
            configuration.Name);
    }

    [Fact]
    public void NamesNormalizeCaseAndUnicode()
    {
        Assert.Equal(
            RunConfigurationRules.NormalizeName(
                "  Caf\u00E9  "),
            RunConfigurationRules.NormalizeName(
                "CAFE\u0301"));
    }

    [Fact]
    public void ConfigurationLimitIsFifty()
    {
        Assert.Equal(
            50,
            RunConfigurationRules.MaxConfigurationsPerProject);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("readme")]
    [InlineData("models")]
    [InlineData("")]
    [InlineData("invalid/path")]
    public void InvalidEntryPointsAreRejected(
        string entryPoint)
    {
        Assert.Throws<ArgumentException>(() =>
            RunConfiguration.Create(
                CreateProject(),
                CreateWorkspace(),
                "Research",
                entryPoint,
                Now));
    }

    [Fact]
    public void UppercasePythonExtensionIsAccepted()
    {
        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "MAIN.PY",
                    "print(1)")
            });

        var configuration = RunConfiguration.Create(
            CreateProject(),
            workspace,
            "Research",
            "main",
            Now);

        Assert.Equal(
            "MAIN.PY",
            configuration.ResolveEntryPointPath(
                workspace));
    }

    [Theory]
    [InlineData(ResearchExecutionMode.Script)]
    [InlineData(ResearchExecutionMode.Research)]
    [InlineData(ResearchExecutionMode.Model)]
    [InlineData(ResearchExecutionMode.Backtest)]
    [InlineData(ResearchExecutionMode.Simulation)]
    public void KnownExecutionModesCanBeRepresented(
        ResearchExecutionMode mode)
    {
        var configuration = RunConfiguration.Create(
            CreateProject(),
            CreateWorkspace(),
            "Research",
            "main",
            Now,
            mode);

        Assert.Equal(
            mode,
            configuration.Mode);
    }

    [Fact]
    public void UnknownExecutionModeIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RunConfiguration.Create(
                CreateProject(),
                CreateWorkspace(),
                "Research",
                "main",
                Now,
                (ResearchExecutionMode)999));
    }

    [Fact]
    public void ExplicitProfilesArePreserved()
    {
        var configuration = RunConfiguration.Create(
            CreateProject(),
            CreateWorkspace(),
            "Research",
            "main",
            Now,
            ResearchExecutionMode.Script,
            "python-default",
            "research");

        Assert.Equal(
            "python-default",
            configuration.EnvironmentProfileId);

        Assert.Equal(
            "research",
            configuration.ResourceProfileId);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("../profile")]
    [InlineData("profile/path")]
    [InlineData("profile\nname")]
    public void InvalidEnvironmentProfilesAreRejected(
        string profileId)
    {
        Assert.Throws<ArgumentException>(() =>
            RunConfiguration.Create(
                CreateProject(),
                CreateWorkspace(),
                "Research",
                "main",
                Now,
                environmentProfileId: profileId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("../profile")]
    [InlineData("resource/profile")]
    public void InvalidResourceProfilesAreRejected(
        string profileId)
    {
        Assert.Throws<ArgumentException>(() =>
            RunConfiguration.Create(
                CreateProject(),
                CreateWorkspace(),
                "Research",
                "main",
                Now,
                resourceProfileId: profileId));
    }

    [Fact]
    public void UpdatePreservesIdentityAndAdvancesVersion()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        var originalId = configuration.Id;

        var updatedAt = Now.AddMinutes(1);

        configuration.Update(
            project,
            CreateWorkspace(),
            "Monte Carlo",
            "pricing",
            ResearchExecutionMode.Simulation,
            "python-default",
            "research",
            updatedAt);

        Assert.Equal(
            originalId,
            configuration.Id);

        Assert.Equal(
            project.Id,
            configuration.ProjectId);

        Assert.Equal(
            "Monte Carlo",
            configuration.Name);

        Assert.Equal(
            "monte carlo",
            configuration.NormalizedName);

        Assert.Equal(
            "pricing",
            configuration.EntryPointFileId);

        Assert.Equal(
            ResearchExecutionMode.Simulation,
            configuration.Mode);

        Assert.Equal(
            "python-default",
            configuration.EnvironmentProfileId);

        Assert.Equal(
            "research",
            configuration.ResourceProfileId);

        Assert.Equal(
            1L,
            configuration.Version);

        Assert.Equal(
            Now,
            configuration.CreatedAtUtc);

        Assert.Equal(
            updatedAt,
            configuration.UpdatedAtUtc);
    }

    [Fact]
    public void IdenticalUpdateDoesNotAdvanceVersion()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        configuration.Update(
            project,
            CreateWorkspace(),
            "  Pricing Model  ",
            "main",
            ResearchExecutionMode.Script,
            null,
            null,
            Now.AddMinutes(1));

        Assert.Equal(
            0L,
            configuration.Version);

        Assert.Equal(
            Now,
            configuration.UpdatedAtUtc);
    }

    [Fact]
    public void CaseOnlyRenameAdvancesVersion()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        configuration.Update(
            project,
            CreateWorkspace(),
            "PRICING MODEL",
            "main",
            ResearchExecutionMode.Script,
            null,
            null,
            Now.AddMinutes(1));

        Assert.Equal(
            "PRICING MODEL",
            configuration.Name);

        Assert.Equal(
            "pricing model",
            configuration.NormalizedName);

        Assert.Equal(
            1L,
            configuration.Version);
    }

    [Fact]
    public void InvalidUpdateLeavesConfigurationUnchanged()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        Assert.Throws<ArgumentException>(() =>
            configuration.Update(
                project,
                CreateWorkspace(),
                "Changed Name",
                "missing",
                ResearchExecutionMode.Model,
                "python-default",
                "research",
                Now.AddMinutes(1)));

        Assert.Equal(
            "Pricing Model",
            configuration.Name);

        Assert.Equal(
            "main",
            configuration.EntryPointFileId);

        Assert.Equal(
            ResearchExecutionMode.Script,
            configuration.Mode);

        Assert.Null(
            configuration.EnvironmentProfileId);

        Assert.Equal(
            0L,
            configuration.Version);
    }

    [Fact]
    public void RenamingPythonFilePreservesConfiguration()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "renamed.py",
                    "print(1)")
            });

        Assert.True(
            configuration.HasValidEntryPoint(
                workspace));

        Assert.Equal(
            "renamed.py",
            configuration.ResolveEntryPointPath(
                workspace));

        Assert.Equal(
            "main",
            configuration.EntryPointFileId);

        Assert.Equal(
            0L,
            configuration.Version);
    }

    [Fact]
    public void MovingPythonFilePreservesConfiguration()
    {
        var configuration =
            CreateConfiguration(
                CreateProject());

        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFolder(
                    "models",
                    null,
                    "models"),

                WorkspaceNode.CreateFile(
                    "main",
                    "models",
                    "main.py",
                    "print(1)")
            });

        Assert.True(
            configuration.HasValidEntryPoint(
                workspace));

        Assert.Equal(
            "models/main.py",
            configuration.ResolveEntryPointPath(
                workspace));
    }

    [Fact]
    public void DeletedFileMakesConfigurationInvalid()
    {
        var configuration =
            CreateConfiguration(
                CreateProject());

        var workspace = EmptyWorkspace();

        Assert.False(
            configuration.HasValidEntryPoint(
                workspace));

        Assert.Equal(
            "main",
            configuration.EntryPointFileId);

        Assert.Throws<KeyNotFoundException>(() =>
            configuration.ResolveEntryPointPath(
                workspace));
    }

    [Fact]
    public void NonPythonRenameMakesConfigurationInvalid()
    {
        var configuration =
            CreateConfiguration(
                CreateProject());

        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.txt",
                    "print(1)")
            });

        Assert.False(
            configuration.HasValidEntryPoint(
                workspace));

        Assert.Throws<InvalidOperationException>(() =>
            configuration.ResolveEntryPointPath(
                workspace));
    }

    [Fact]
    public void ExistingBrokenReferenceCanBeRetained()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        var workspace = EmptyWorkspace();

        configuration.Update(
            project,
            workspace,
            "Renamed Configuration",
            "main",
            ResearchExecutionMode.Script,
            null,
            null,
            Now.AddMinutes(1));

        Assert.Equal(
            "Renamed Configuration",
            configuration.Name);

        Assert.Equal(
            "main",
            configuration.EntryPointFileId);

        Assert.False(
            configuration.HasValidEntryPoint(
                workspace));

        Assert.Equal(
            1L,
            configuration.Version);
    }

    [Fact]
    public void BrokenReferenceCanBeRepaired()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "replacement",
                    null,
                    "replacement.py",
                    "print(2)")
            });

        configuration.Update(
            project,
            workspace,
            configuration.Name,
            "replacement",
            ResearchExecutionMode.Script,
            null,
            null,
            Now.AddMinutes(1));

        Assert.True(
            configuration.HasValidEntryPoint(
                workspace));

        Assert.Equal(
            "replacement",
            configuration.EntryPointFileId);

        Assert.Equal(
            "replacement.py",
            configuration.ResolveEntryPointPath(
                workspace));

        Assert.Equal(
            1L,
            configuration.Version);
    }

    [Fact]
    public void NewBrokenReferenceCannotBeIntroduced()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        Assert.Throws<ArgumentException>(() =>
            configuration.Update(
                project,
                EmptyWorkspace(),
                configuration.Name,
                "another-missing-file",
                ResearchExecutionMode.Script,
                null,
                null,
                Now.AddMinutes(1)));

        Assert.Equal(
            "main",
            configuration.EntryPointFileId);
    }

    [Fact]
    public void CrossProjectUpdateIsRejected()
    {
        var firstProject = CreateProject();

        var secondProject = CreateProject();

        var configuration =
            CreateConfiguration(firstProject);

        Assert.Throws<ArgumentException>(() =>
            configuration.Update(
                secondProject,
                CreateWorkspace(),
                "Changed",
                "main",
                ResearchExecutionMode.Script,
                null,
                null,
                Now.AddMinutes(1)));

        Assert.Equal(
            firstProject.Id,
            configuration.ProjectId);

        Assert.Equal(
            0L,
            configuration.Version);
    }

    [Fact]
    public void DeletedProjectCannotCreateConfigurations()
    {
        var project = CreateProject();

        project.MarkDeleted(
            Now.AddMinutes(1));

        Assert.Throws<InvalidOperationException>(() =>
            RunConfiguration.Create(
                project,
                CreateWorkspace(),
                "Research",
                "main",
                Now.AddMinutes(2)));
    }

    [Fact]
    public void DeletedProjectCannotUpdateConfigurations()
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
                "Changed",
                "main",
                ResearchExecutionMode.Script,
                null,
                null,
                Now.AddMinutes(2)));
    }

    [Fact]
    public void ExplicitProfilesCanBeResetToDefaults()
    {
        var project = CreateProject();

        var configuration = RunConfiguration.Create(
            project,
            CreateWorkspace(),
            "Research",
            "main",
            Now,
            environmentProfileId: "python-default",
            resourceProfileId: "research");

        configuration.Update(
            project,
            CreateWorkspace(),
            configuration.Name,
            "main",
            ResearchExecutionMode.Script,
            null,
            null,
            Now.AddMinutes(1));

        Assert.Null(
            configuration.EnvironmentProfileId);

        Assert.Null(
            configuration.ResourceProfileId);

        Assert.Equal(
            1L,
            configuration.Version);
    }

    [Fact]
    public void CreateRejectsNonUtcTimestamp()
    {
        var invalidTime = DateTime.SpecifyKind(
            Now,
            DateTimeKind.Unspecified);

        Assert.Throws<ArgumentException>(() =>
            RunConfiguration.Create(
                CreateProject(),
                CreateWorkspace(),
                "Research",
                "main",
                invalidTime));
    }

    [Fact]
    public void ConfigurationCannotPrecedeProject()
    {
        var project = CreateProject();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RunConfiguration.Create(
                project,
                CreateWorkspace(),
                "Research",
                "main",
                Now.AddMinutes(-1)));
    }

    [Fact]
    public void UpdateCannotPrecedeLastMutation()
    {
        var project = CreateProject();

        var configuration =
            CreateConfiguration(project);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            configuration.Update(
                project,
                CreateWorkspace(),
                "Changed",
                "main",
                ResearchExecutionMode.Script,
                null,
                null,
                Now.AddMinutes(-1)));

        Assert.Equal(
            0L,
            configuration.Version);
    }

    [Fact]
    public void ConfigurationPropertiesHaveNoPublicSetters()
    {
        Assert.All(
            typeof(RunConfiguration).GetProperties(),
            property => Assert.False(
                property.SetMethod?.IsPublic ?? false));
    }
}