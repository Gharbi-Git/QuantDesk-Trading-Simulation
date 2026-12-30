
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

namespace QuantDesk.UnitTests;

public sealed class ResearchBlueprintProvenanceTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(ResearchProjectTemplate.Blank)]
    [InlineData(ResearchProjectTemplate.Momentum)]
    [InlineData(ResearchProjectTemplate.Options)]
    public void LegacyCreationPreservesUnknownProvenance(
        ResearchProjectTemplate template)
    {
        var project = ResearchProject.Create(
            Guid.NewGuid(),
            "Legacy Research",
            template,
            Now);

        Assert.Equal(template, project.Template);

        Assert.Null(project.BlueprintVersion);

        Assert.Null(
            ResearchProjectSnapshot
                .FromProject(project)
                .BlueprintVersion);
    }

    [Theory]
    [InlineData("blank", ResearchProjectTemplate.Blank)]
    [InlineData("exploratory", ResearchProjectTemplate.Exploratory)]
    [InlineData("modular", ResearchProjectTemplate.Modular)]
    [InlineData("experiment", ResearchProjectTemplate.Experiment)]
    [InlineData("pipeline", ResearchProjectTemplate.Pipeline)]
    public void VersionedCreationPreservesBlueprintIdentity(
        string identifier,
        ResearchProjectTemplate expectedTemplate)
    {
        var selection =
            ResearchBlueprintSelection.Create(
                identifier,
                "1.0");

        var project = ResearchProject.Create(
            Guid.NewGuid(),
            "Versioned Research",
            selection,
            Now);

        Assert.Equal(
            expectedTemplate,
            project.Template);

        Assert.Equal(
            "1.0",
            project.BlueprintVersion);

        Assert.Equal(
            0L,
            project.Version);

        Assert.Null(
            project.CurrentRevisionId);

        var snapshot =
            ResearchProjectSnapshot.FromProject(project);

        Assert.Equal(
            expectedTemplate,
            snapshot.Template);

        Assert.Equal(
            "1.0",
            snapshot.BlueprintVersion);
    }

    [Theory]
    [InlineData(ResearchProjectTemplate.Exploratory)]
    [InlineData(ResearchProjectTemplate.Modular)]
    [InlineData(ResearchProjectTemplate.Experiment)]
    [InlineData(ResearchProjectTemplate.Pipeline)]
    public void NewBlueprintRequiresVersionedSelection(
        ResearchProjectTemplate template)
    {
        Assert.Throws<ArgumentException>(
            () => ResearchProject.Create(
                Guid.NewGuid(),
                "Invalid Research",
                template,
                Now));
    }

    [Fact]
    public void BlueprintProvenanceSurvivesProjectLifecycle()
    {
        var selection =
            ResearchBlueprintSelection.Create(
                "modular",
                "1.0");

        var project = ResearchProject.Create(
            Guid.NewGuid(),
            "Initial Research",
            selection,
            Now);

        project.Rename(
            "Renamed Research",
            Now.AddMinutes(1));

        var workspace =
            WorkspaceSnapshot.Create(
                new[]
                {
                    WorkspaceNode.CreateFile(
                        "main",
                        null,
                        "main.py",
                        "print('Research')\n")
                });

        var archive =
            new ZipSourceArchiveWriter().Create(
                project.Id,
                workspace,
                Now.AddMinutes(2));

        project.CreateNextRevision(
            null,
            archive,
            Now.AddMinutes(2));

        project.MarkDeleted(
            Now.AddMinutes(3));

        Assert.Equal(
            ResearchProjectTemplate.Modular,
            project.Template);

        Assert.Equal(
            "1.0",
            project.BlueprintVersion);

        Assert.Equal(
            1L,
            project.CurrentRevisionNumber);

        Assert.Equal(
            3L,
            project.Version);

        Assert.Equal(
            "1.0",
            ResearchProjectSnapshot
                .FromProject(project)
                .BlueprintVersion);
    }

    [Fact]
    public void VersionedCreationRejectsNullSelection()
    {
        Assert.Throws<ArgumentNullException>(
            () => ResearchProject.Create(
                Guid.NewGuid(),
                "Research",
                (ResearchBlueprintSelection)null!,
                Now));
    }
}
