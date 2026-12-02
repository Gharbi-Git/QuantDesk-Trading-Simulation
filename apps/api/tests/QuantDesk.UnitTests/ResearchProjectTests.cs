using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchProjectTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static ResearchProject CreateProject(
        string name = "Options Research")
    {
        return ResearchProject.Create(
            Guid.NewGuid(),
            name,
            ResearchProjectTemplate.Options,
            Now);
    }

    [Fact]
    public void CreateInitializesProjectCorrectly()
    {
        var ownerId = Guid.NewGuid();

        var project = ResearchProject.Create(
            ownerId,
            "  Options Research  ",
            ResearchProjectTemplate.Options,
            Now);

        Assert.NotEqual(Guid.Empty, project.Id);
        Assert.Equal(ownerId, project.OwnerUserId);
        Assert.Equal("Options Research", project.Name);
        Assert.Equal("options research", project.NormalizedName);
        Assert.Equal(ResearchProjectTemplate.Options, project.Template);
        Assert.Equal(0L, project.Version);
        Assert.Equal(Now, project.CreatedAtUtc);
        Assert.Equal(Now, project.UpdatedAtUtc);
        Assert.Null(project.CurrentRevisionId);
        Assert.Null(project.DeletedAtUtc);
        Assert.False(project.IsDeleted);
    }

    [Fact]
    public void ProjectsHaveIndependentIdentities()
    {
        var first = CreateProject();
        var second = CreateProject();

        Assert.NotEqual(first.Id, second.Id);
    }

    [Theory]
    [InlineData(ResearchProjectTemplate.Blank)]
    [InlineData(ResearchProjectTemplate.Momentum)]
    [InlineData(ResearchProjectTemplate.Options)]
    public void CreateSupportsKnownTemplates(
        ResearchProjectTemplate template)
    {
        var project = ResearchProject.Create(
            Guid.NewGuid(),
            "Research",
            template,
            Now);

        Assert.Equal(template, project.Template);
    }

    [Fact]
    public void CreateRejectsEmptyOwner()
    {
        Assert.Throws<ArgumentException>(() =>
            ResearchProject.Create(
                Guid.Empty,
                "Research",
                ResearchProjectTemplate.Blank,
                Now));
    }

    [Fact]
    public void CreateRejectsUnknownTemplate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ResearchProject.Create(
                Guid.NewGuid(),
                "Research",
                (ResearchProjectTemplate)999,
                Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Invalid/Name")]
    [InlineData("Invalid\\Name")]
    [InlineData("Invalid:Name")]
    [InlineData("Invalid*Name")]
    [InlineData("Invalid?Name")]
    [InlineData("Invalid|Name")]
    [InlineData("Invalid\"Name")]
    [InlineData("Invalid<Name")]
    [InlineData("Invalid>Name")]
    [InlineData("Invalid\nName")]
    public void CreateRejectsInvalidNames(string name)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateProject(name));
    }

    [Fact]
    public void NameAcceptsMaximumLength()
    {
        var name = new string('a', 80);

        var project = CreateProject(name);

        Assert.Equal(80, project.Name.Length);
    }

    [Fact]
    public void NameRejectsExcessiveLength()
    {
        var name = new string('a', 81);

        Assert.Throws<ArgumentException>(() =>
            CreateProject(name));
    }

    [Fact]
    public void NamesNormalizeCaseAndWhitespace()
    {
        Assert.Equal(
            ResearchProjectNameRules.Normalize(" Research "),
            ResearchProjectNameRules.Normalize("RESEARCH"));
    }

    [Fact]
    public void NamesNormalizeEquivalentUnicodeRepresentations()
    {
        var composed = "Caf\u00E9";
        var decomposed = "Cafe\u0301";

        Assert.Equal(
            ResearchProjectNameRules.Normalize(composed),
            ResearchProjectNameRules.Normalize(decomposed));
    }

    [Fact]
    public void RenameUpdatesNameVersionAndTimestamp()
    {
        var project = CreateProject();
        var id = project.Id;
        var ownerId = project.OwnerUserId;
        var updatedAt = Now.AddMinutes(1);

        project.Rename("Monte Carlo Research", updatedAt);

        Assert.Equal(id, project.Id);
        Assert.Equal(ownerId, project.OwnerUserId);
        Assert.Equal("Monte Carlo Research", project.Name);
        Assert.Equal("monte carlo research", project.NormalizedName);
        Assert.Equal(1L, project.Version);
        Assert.Equal(updatedAt, project.UpdatedAtUtc);
        Assert.Equal(Now, project.CreatedAtUtc);
        Assert.Equal(
            ResearchProjectTemplate.Options,
            project.Template);
    }

    [Fact]
    public void RenamingToSameNameIsNoOp()
    {
        var project = CreateProject("Research");

        project.Rename("  Research  ", Now.AddMinutes(1));

        Assert.Equal(0L, project.Version);
        Assert.Equal(Now, project.UpdatedAtUtc);
    }

    [Fact]
    public void CaseOnlyRenamePreservesNormalizedName()
    {
        var project = CreateProject("Research");

        project.Rename("RESEARCH", Now.AddMinutes(1));

        Assert.Equal("RESEARCH", project.Name);
        Assert.Equal("research", project.NormalizedName);
        Assert.Equal(1L, project.Version);
    }

    [Fact]
    public void InvalidRenameDoesNotModifyProject()
    {
        var project = CreateProject();

        Assert.Throws<ArgumentException>(() =>
            project.Rename("Invalid/Name", Now.AddMinutes(1)));

        Assert.Equal("Options Research", project.Name);
        Assert.Equal(0L, project.Version);
        Assert.Equal(Now, project.UpdatedAtUtc);
    }

    [Fact]
    public void DeletionUpdatesLifecycleAndVersion()
    {
        var project = CreateProject();
        var deletedAt = Now.AddMinutes(1);

        project.MarkDeleted(deletedAt);

        Assert.True(project.IsDeleted);
        Assert.Equal(deletedAt, project.DeletedAtUtc);
        Assert.Equal(deletedAt, project.UpdatedAtUtc);
        Assert.Equal(1L, project.Version);
    }

    [Fact]
    public void RepeatedDeletionIsIdempotent()
    {
        var project = CreateProject();
        var firstDeletion = Now.AddMinutes(1);

        project.MarkDeleted(firstDeletion);
        project.MarkDeleted(Now.AddMinutes(2));

        Assert.Equal(firstDeletion, project.DeletedAtUtc);
        Assert.Equal(firstDeletion, project.UpdatedAtUtc);
        Assert.Equal(1L, project.Version);
    }

    [Fact]
    public void DeletedProjectCannotBeRenamed()
    {
        var project = CreateProject();

        project.MarkDeleted(Now.AddMinutes(1));

        Assert.Throws<InvalidOperationException>(() =>
            project.Rename("New Name", Now.AddMinutes(2)));

        Assert.Equal(1L, project.Version);
    }

    [Fact]
    public void CreateRejectsNonUtcTimestamp()
    {
        var timestamp = DateTime.SpecifyKind(
            Now,
            DateTimeKind.Unspecified);

        Assert.Throws<ArgumentException>(() =>
            ResearchProject.Create(
                Guid.NewGuid(),
                "Research",
                ResearchProjectTemplate.Blank,
                timestamp));
    }

    [Fact]
    public void MutationRejectsNonUtcTimestamp()
    {
        var project = CreateProject();

        var timestamp = DateTime.SpecifyKind(
            Now.AddMinutes(1),
            DateTimeKind.Unspecified);

        Assert.Throws<ArgumentException>(() =>
            project.Rename("New Name", timestamp));

        Assert.Equal(0L, project.Version);
    }

    [Fact]
    public void MutationCannotPrecedeLastUpdate()
    {
        var project = CreateProject();

        project.Rename("First Rename", Now.AddMinutes(2));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            project.Rename("Second Rename", Now.AddMinutes(1)));

        Assert.Equal("First Rename", project.Name);
        Assert.Equal(1L, project.Version);
    }
}