
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchRunConfigurationApplicationContractsTests
{
    private static readonly DateTime Timestamp =
        new(
            2026,
            12,
            1,
            12,
            0,
            0,
            DateTimeKind.Utc);

    private static WorkspaceSnapshot CreateWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFolder(
                    "source-folder",
                    null,
                    "src"),

                WorkspaceNode.CreateFile(
                    "research-main",
                    "source-folder",
                    "main.PY",
                    "print('research')\n"),

                WorkspaceNode.CreateFile(
                    "notes-file",
                    "source-folder",
                    "notes.txt",
                    "Research notes")
            });
    }

    private static RunConfiguration CreateConfiguration()
    {
        var project =
            ResearchProject.Create(
                Guid.NewGuid(),
                "Quantitative Research",
                ResearchProjectTemplate.Blank,
                Timestamp);

        return RunConfiguration.Create(
            project,
            CreateWorkspace(),
            "Volatility Research",
            "research-main",
            Timestamp,
            ResearchExecutionMode.Research,
            "python-default",
            "cpu-small",
            "{\"seed\":42}");
    }

    // ---------------------------------------------------
    // Request validation
    // ---------------------------------------------------

    [Theory]
    [InlineData("Research", "main", 1, false, true)]
    [InlineData(null, "main", 1, false, false)]
    [InlineData(" ", "main", 1, false, false)]
    [InlineData("Research", null, 1, false, false)]
    [InlineData("Research", " ", 1, false, false)]
    [InlineData("Research", "main", 0, false, false)]
    [InlineData("Research", "main", 999, false, false)]
    [InlineData("Research", "main", 1, true, false)]
    public void CreateRequestValidatesRequiredFields(
        string? name,
        string? entryPointFileId,
        int mode,
        bool emptyRevision,
        bool expectedValid)
    {
        var request =
            new CreateResearchRunConfigurationRequest(
                name,
                entryPointFileId,
                (ResearchExecutionMode)mode,
                emptyRevision
                    ? Guid.Empty
                    : Guid.NewGuid());

        Assert.Equal(
            expectedValid,
            request.IsValid);
    }

    [Theory]
    [InlineData(0L, false, true)]
    [InlineData(2L, false, true)]
    [InlineData(-1L, false, false)]
    [InlineData(0L, true, false)]
    public void UpdateRequestRequiresValidConcurrencyIdentifiers(
        long expectedVersion,
        bool emptyRevision,
        bool expectedValid)
    {
        var request =
            new UpdateResearchRunConfigurationRequest(
                "Research",
                "research-main",
                ResearchExecutionMode.Research,
                emptyRevision
                    ? Guid.Empty
                    : Guid.NewGuid(),
                expectedVersion);

        Assert.Equal(
            expectedValid,
            request.IsValid);
    }

    [Theory]
    [InlineData(-1L, false)]
    [InlineData(0L, true)]
    [InlineData(4L, true)]
    public void DeleteRequestRequiresNonNegativeVersion(
        long expectedVersion,
        bool expectedValid)
    {
        var request =
            new DeleteResearchRunConfigurationRequest(
                expectedVersion);

        Assert.Equal(
            expectedValid,
            request.IsValid);
    }

    // ---------------------------------------------------
    // Immutable metadata mapping
    // ---------------------------------------------------

    [Fact]
    public void SnapshotPreservesConfigurationMetadata()
    {
        var configuration =
            CreateConfiguration();

        var snapshot =
            ResearchRunConfigurationSnapshot
                .FromConfiguration(configuration);

        Assert.Equal(
            configuration.Id,
            snapshot.Id);

        Assert.Equal(
            configuration.ProjectId,
            snapshot.ProjectId);

        Assert.Equal(
            "Volatility Research",
            snapshot.Name);

        Assert.Equal(
            "research-main",
            snapshot.EntryPointFileId);

        Assert.Equal(
            ResearchExecutionMode.Research,
            snapshot.Mode);

        Assert.Equal(
            "python-default",
            snapshot.EnvironmentProfileId);

        Assert.Equal(
            "cpu-small",
            snapshot.ResourceProfileId);

        Assert.Equal(
            "{\"seed\":42}",
            snapshot.ParametersJson);

        Assert.Equal(
            configuration.Version,
            snapshot.Version);

        Assert.Equal(
            Timestamp,
            snapshot.CreatedAtUtc);

        Assert.Equal(
            Timestamp,
            snapshot.UpdatedAtUtc);
    }

    // ---------------------------------------------------
    // Entry-point availability
    // ---------------------------------------------------

    [Theory]
    [InlineData(
        "research-main",
        false,
        ResearchRunConfigurationEntryPointStatus.Available,
        "src/main.PY")]

    [InlineData(
        "missing-file",
        false,
        ResearchRunConfigurationEntryPointStatus.Missing,
        null)]

    [InlineData(
        "source-folder",
        false,
        ResearchRunConfigurationEntryPointStatus.NotPythonFile,
        "src")]

    [InlineData(
        "notes-file",
        false,
        ResearchRunConfigurationEntryPointStatus.NotPythonFile,
        "src/notes.txt")]

    [InlineData(
        "research-main",
        true,
        ResearchRunConfigurationEntryPointStatus.NoSavedWorkspace,
        null)]
    public void EntryPointResolutionReportsActualAvailability(
        string fileId,
        bool noSavedWorkspace,
        ResearchRunConfigurationEntryPointStatus expectedStatus,
        string? expectedPath)
    {
        var workspace =
            noSavedWorkspace
                ? null
                : CreateWorkspace();

        var entryPoint =
            ResearchRunConfigurationEntryPoint.Resolve(
                fileId,
                workspace);

        Assert.Equal(
            expectedStatus,
            entryPoint.Status);

        Assert.Equal(
            expectedPath,
            entryPoint.Path);

        Assert.Equal(
            expectedStatus ==
                ResearchRunConfigurationEntryPointStatus.Available,
            entryPoint.IsAvailable);
    }

    [Fact]
    public void EntryPointFollowsStableIdentifierAcrossPathChanges()
    {
        var renamedWorkspace =
            WorkspaceSnapshot.Create(
                new[]
                {
                    WorkspaceNode.CreateFolder(
                        "models-folder",
                        null,
                        "models"),

                    WorkspaceNode.CreateFile(
                        "research-main",
                        "models-folder",
                        "volatility.py",
                        "print('research')\n")
                });

        var entryPoint =
            ResearchRunConfigurationEntryPoint.Resolve(
                "research-main",
                renamedWorkspace);

        Assert.True(
            entryPoint.IsAvailable);

        Assert.Equal(
            "models/volatility.py",
            entryPoint.Path);
    }

    [Fact]
    public void ReplacementFileDoesNotRepairOldIdentifier()
    {
        var replacementWorkspace =
            WorkspaceSnapshot.Create(
                new[]
                {
                    WorkspaceNode.CreateFolder(
                        "source-folder",
                        null,
                        "src"),

                    WorkspaceNode.CreateFile(
                        "replacement-file",
                        "source-folder",
                        "main.PY",
                        "print('replacement')\n")
                });

        var entryPoint =
            ResearchRunConfigurationEntryPoint.Resolve(
                "research-main",
                replacementWorkspace);

        Assert.False(
            entryPoint.IsAvailable);

        Assert.Equal(
            ResearchRunConfigurationEntryPointStatus.Missing,
            entryPoint.Status);

        Assert.Null(
            entryPoint.Path);
    }

    [Fact]
    public void SavedEmptyWorkspaceReportsMissingEntryPoint()
    {
        var workspace =
            WorkspaceSnapshot.Create(
                Array.Empty<WorkspaceNode>());

        var entryPoint =
            ResearchRunConfigurationEntryPoint.Resolve(
                "research-main",
                workspace);

        Assert.Equal(
            ResearchRunConfigurationEntryPointStatus.Missing,
            entryPoint.Status);

        Assert.False(
            entryPoint.IsAvailable);
    }

    // ---------------------------------------------------
    // Command result invariants
    // ---------------------------------------------------

    [Fact]
    public void SuccessfulCommandContainsConfigurationSnapshot()
    {
        var snapshot =
            ResearchRunConfigurationSnapshot
                .FromConfiguration(
                    CreateConfiguration());

        var result =
            ResearchRunConfigurationCommandResult
                .Success(snapshot);

        Assert.True(
            result.IsSuccess);

        Assert.Equal(
            ResearchRunConfigurationCommandStatus.Success,
            result.Status);

        Assert.Equal(
            snapshot,
            result.Configuration);
    }

    [Theory]
    [InlineData(
        ResearchRunConfigurationCommandStatus.InvalidInput)]
    [InlineData(
        ResearchRunConfigurationCommandStatus.ProjectNotFound)]
    [InlineData(
        ResearchRunConfigurationCommandStatus.ConfigurationNotFound)]
    [InlineData(
        ResearchRunConfigurationCommandStatus.NameConflict)]
    [InlineData(
        ResearchRunConfigurationCommandStatus.VersionConflict)]
    [InlineData(
        ResearchRunConfigurationCommandStatus.WorkspaceRevisionConflict)]
    [InlineData(
        ResearchRunConfigurationCommandStatus.LimitExceeded)]
    [InlineData(
        ResearchRunConfigurationCommandStatus.EntryPointUnavailable)]
    public void FailedCommandDoesNotContainConfiguration(
        ResearchRunConfigurationCommandStatus status)
    {
        var result =
            ResearchRunConfigurationCommandResult
                .Failure(status);

        Assert.False(
            result.IsSuccess);

        Assert.Equal(
            status,
            result.Status);

        Assert.Null(
            result.Configuration);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(999)]
    public void FailureFactoryRejectsInvalidFailureStatus(
        int status)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () =>
                ResearchRunConfigurationCommandResult.Failure(
                    (ResearchRunConfigurationCommandStatus)status));
    }

    [Fact]
    public void SuccessFactoryRejectsNullConfiguration()
    {
        Assert.Throws<ArgumentNullException>(
            () =>
                ResearchRunConfigurationCommandResult
                    .Success(null!));
    }
}
