
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchWorkspaceApplicationContractTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static ResearchProject CreateProject()
    {
        return ResearchProject.Create(
            Guid.NewGuid(),
            "Workspace Research",
            ResearchProjectTemplate.Blank,
            Now);
    }

    private static WorkspaceSnapshot CreateEmptyWorkspace()
    {
        return WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());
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
                    "print('QuantDesk')\n"),

                WorkspaceNode.CreateFolder(
                    "models",
                    null,
                    "models"),

                WorkspaceNode.CreateFile(
                    "pricing",
                    "models",
                    "pricing.py",
                    "def price():\n    return 100.0\n")
            });
    }

    private static (
        ResearchProjectSnapshot Project,
        ResearchWorkspaceRevisionSnapshot Revision)
        CreateSavedState(
            WorkspaceSnapshot workspace)
    {
        var project = CreateProject();

        var archive =
            new ZipSourceArchiveWriter().Create(
                project.Id,
                workspace,
                Now);

        var revision =
            project.CreateNextRevision(
                null,
                archive,
                Now);

        return (
            ResearchProjectSnapshot.FromProject(
                project),

            ResearchWorkspaceRevisionSnapshot.FromEntities(
                revision,
                archive)
        );
    }

    [Fact]
    public void UnsavedProjectHasNoRevision()
    {
        var project =
            ResearchProjectSnapshot.FromProject(
                CreateProject());

        var state =
            ResearchWorkspaceSnapshot.Create(
                project,
                CreateEmptyWorkspace(),
                null);

        Assert.False(state.HasRevision);

        Assert.Null(state.Revision);

        Assert.Empty(state.Workspace.Nodes);

        Assert.Null(
            state.Project.CurrentRevisionId);

        Assert.Equal(
            0L,
            state.Project.CurrentRevisionNumber);
    }

    [Fact]
    public void SavedEmptyWorkspaceStillHasRevision()
    {
        var workspace =
            CreateEmptyWorkspace();

        var saved =
            CreateSavedState(workspace);

        var state =
            ResearchWorkspaceSnapshot.Create(
                saved.Project,
                workspace,
                saved.Revision);

        Assert.True(state.HasRevision);

        Assert.NotNull(state.Revision);

        Assert.Empty(state.Workspace.Nodes);

        Assert.Equal(
            1L,
            state.Revision!.RevisionNumber);

        Assert.Equal(
            1,
            state.Revision.EntryCount);
    }

    [Fact]
    public void SavedWorkspaceExposesSourceAndRevisionMetadata()
    {
        var workspace =
            CreateWorkspace();

        var saved =
            CreateSavedState(workspace);

        var state =
            ResearchWorkspaceSnapshot.Create(
                saved.Project,
                workspace,
                saved.Revision);

        Assert.True(state.HasRevision);

        Assert.Equal(
            3,
            state.Workspace.Nodes.Count);

        Assert.Equal(
            "models/pricing.py",
            state.Workspace.GetPath("pricing"));

        Assert.Equal(
            "print('QuantDesk')\n",
            state.Workspace.GetNode("main").Content);

        Assert.Equal(
            state.Project.CurrentRevisionId,
            state.Revision!.Id);

        Assert.Equal(
            state.Project.Id,
            state.Revision.ProjectId);

        Assert.Equal(
            "1.0",
            state.Revision.FormatVersion);

        Assert.StartsWith(
            "sha256:",
            state.Revision.ArchiveDigest);

        Assert.Equal(
            4,
            state.Revision.EntryCount);
    }

    [Fact]
    public void RevisionMetadataCannotUseUnrelatedArchive()
    {
        var project =
            CreateProject();

        var workspace =
            CreateWorkspace();

        var writer =
            new ZipSourceArchiveWriter();

        var firstArchive =
            writer.Create(
                project.Id,
                workspace,
                Now);

        var revision =
            project.CreateNextRevision(
                null,
                firstArchive,
                Now);

        var unrelatedArchive =
            writer.Create(
                project.Id,
                workspace,
                Now);

        Assert.NotEqual(
            firstArchive.Id,
            unrelatedArchive.Id);

        Assert.Throws<ArgumentException>(
            () =>
                ResearchWorkspaceRevisionSnapshot
                    .FromEntities(
                        revision,
                        unrelatedArchive));
    }

    [Theory]
    [InlineData("project-id")]
    [InlineData("revision-id")]
    [InlineData("revision-number")]
    public void WorkspaceRejectsInconsistentRevisionMetadata(
        string scenario)
    {
        var workspace =
            CreateWorkspace();

        var saved =
            CreateSavedState(workspace);

        var inconsistent = scenario switch
        {
            "project-id" =>
                saved.Revision with
                {
                    ProjectId = Guid.NewGuid()
                },

            "revision-id" =>
                saved.Revision with
                {
                    Id = Guid.NewGuid()
                },

            "revision-number" =>
                saved.Revision with
                {
                    RevisionNumber =
                        saved.Revision.RevisionNumber + 1
                },

            _ => throw new ArgumentOutOfRangeException(
                nameof(scenario))
        };

        Assert.Throws<ArgumentException>(
            () => ResearchWorkspaceSnapshot.Create(
                saved.Project,
                workspace,
                inconsistent));
    }

    [Fact]
    public void UnsavedProjectCannotExposeNonemptySavedWorkspace()
    {
        var project =
            ResearchProjectSnapshot.FromProject(
                CreateProject());

        Assert.Throws<ArgumentException>(
            () => ResearchWorkspaceSnapshot.Create(
                project,
                CreateWorkspace(),
                null));
    }

    [Fact]
    public void DeletedProjectCannotExposeActiveWorkspace()
    {
        var project =
            CreateProject();

        project.MarkDeleted(
            Now.AddMinutes(1));

        var snapshot =
            ResearchProjectSnapshot.FromProject(
                project);

        Assert.Throws<ArgumentException>(
            () => ResearchWorkspaceSnapshot.Create(
                snapshot,
                CreateEmptyWorkspace(),
                null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SuccessfulSaveReturnsReceipt(
        bool createdNewRevision)
    {
        var saved =
            CreateSavedState(
                CreateWorkspace());

        var receipt =
            new ResearchWorkspaceSaveReceipt(
                saved.Project,
                saved.Revision,
                createdNewRevision);

        var result =
            ResearchWorkspaceSaveResult.Success(
                receipt);

        Assert.True(result.IsSuccess);

        Assert.Equal(
            ResearchWorkspaceSaveStatus.Success,
            result.Status);

        Assert.Equal(
            receipt,
            result.Receipt);

        Assert.Equal(
            createdNewRevision,
            result.Receipt!.CreatedNewRevision);

        Assert.Equal(
            saved.Project.CurrentRevisionId,
            result.Receipt.Revision.Id);
    }

    [Theory]
    [InlineData(
        ResearchWorkspaceSaveStatus.InvalidInput)]
    [InlineData(
        ResearchWorkspaceSaveStatus.NotFound)]
    [InlineData(
        ResearchWorkspaceSaveStatus.RevisionConflict)]
    [InlineData(
        ResearchWorkspaceSaveStatus.VersionConflict)]
    [InlineData(
        ResearchWorkspaceSaveStatus.ArchiveLimitExceeded)]
    public void FailedSaveDoesNotExposeReceipt(
        ResearchWorkspaceSaveStatus expectedStatus)
    {
        var result = expectedStatus switch
        {
            ResearchWorkspaceSaveStatus.InvalidInput =>
                ResearchWorkspaceSaveResult.InvalidInput(),

            ResearchWorkspaceSaveStatus.NotFound =>
                ResearchWorkspaceSaveResult.NotFound(),

            ResearchWorkspaceSaveStatus.RevisionConflict =>
                ResearchWorkspaceSaveResult.RevisionConflict(),

            ResearchWorkspaceSaveStatus.VersionConflict =>
                ResearchWorkspaceSaveResult.VersionConflict(),

            ResearchWorkspaceSaveStatus.ArchiveLimitExceeded =>
                ResearchWorkspaceSaveResult.ArchiveLimitExceeded(),

            _ => throw new ArgumentOutOfRangeException(
                nameof(expectedStatus))
        };

        Assert.False(result.IsSuccess);

        Assert.Equal(
            expectedStatus,
            result.Status);

        Assert.Null(result.Receipt);
    }

    [Fact]
    public void SuccessfulResultRequiresReceipt()
    {
        Assert.Throws<ArgumentNullException>(
            () => ResearchWorkspaceSaveResult.Success(
                null!));
    }

    [Fact]
    public void SuccessfulResultRequiresMatchingProjectRevision()
    {
        var saved =
            CreateSavedState(
                CreateWorkspace());

        var unrelatedRevision =
            saved.Revision with
            {
                Id = Guid.NewGuid()
            };

        var receipt =
            new ResearchWorkspaceSaveReceipt(
                saved.Project,
                unrelatedRevision,
                true);

        Assert.Throws<ArgumentException>(
            () => ResearchWorkspaceSaveResult.Success(
                receipt));
    }

    [Fact]
    public void SaveRequestDistinguishesFirstSaveFromInvalidRevision()
    {
        var workspace =
            CreateWorkspace();

        var firstSave =
            new SaveResearchWorkspaceRequest(
                null,
                workspace);

        var subsequentSave =
            new SaveResearchWorkspaceRequest(
                Guid.NewGuid(),
                workspace);

        var invalidRevision =
            new SaveResearchWorkspaceRequest(
                Guid.Empty,
                workspace);

        var missingWorkspace =
            new SaveResearchWorkspaceRequest(
                null,
                null!);

        Assert.True(firstSave.IsValid);

        Assert.Null(
            firstSave.ExpectedRevisionId);

        Assert.True(
            subsequentSave.IsValid);

        Assert.NotNull(
            subsequentSave.ExpectedRevisionId);

        Assert.False(
            invalidRevision.IsValid);

        Assert.False(
            missingWorkspace.IsValid);
    }
}
