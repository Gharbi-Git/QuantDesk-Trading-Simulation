using System.IO.Compression;
using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class WorkspaceRevisionTests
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

    private static SourceArchive CreateArchive(
        Guid projectId,
        DateTime utcNow,
        string content = "print(1)")
    {
        var bytes = Encoding.UTF8.GetBytes(content);

        using var stream = new MemoryStream();

        using (var zip = new ZipArchive(
                   stream,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            var entry = zip.CreateEntry(
                "source/main.py",
                CompressionLevel.NoCompression);

            using var entryStream = entry.Open();

            entryStream.Write(bytes);
        }

        return SourceArchive.CreateFromValidatedArchive(
            projectId,
            stream.ToArray(),
            bytes.LongLength,
            1,
            utcNow);
    }

    [Fact]
    public void NewProjectHasNoRevision()
    {
        var project = CreateProject();

        Assert.False(project.HasRevision);

        Assert.Null(project.CurrentRevisionId);

        Assert.Equal(
            0L,
            project.CurrentRevisionNumber);

        Assert.Equal(0L, project.Version);
    }

    [Fact]
    public void FirstSaveCreatesRevisionOne()
    {
        var project = CreateProject();

        var timestamp = Now.AddMinutes(1);

        var archive = CreateArchive(
            project.Id,
            timestamp);

        var revision = project.CreateNextRevision(
            null,
            archive,
            timestamp);

        Assert.NotEqual(
            Guid.Empty,
            revision.Id);

        Assert.Equal(
            project.Id,
            revision.ProjectId);

        Assert.Equal(
            archive.Id,
            revision.SourceArchiveId);

        Assert.Equal(
            1L,
            revision.RevisionNumber);

        Assert.Equal(
            timestamp,
            revision.CreatedAtUtc);

        Assert.True(project.HasRevision);

        Assert.Equal(
            revision.Id,
            project.CurrentRevisionId);

        Assert.Equal(
            1L,
            project.CurrentRevisionNumber);

        Assert.Equal(
            1L,
            project.Version);

        Assert.Equal(
            timestamp,
            project.UpdatedAtUtc);
    }

    [Fact]
    public void SubsequentSaveCreatesNextRevision()
    {
        var project = CreateProject();

        var firstTime = Now.AddMinutes(1);

        var firstArchive = CreateArchive(
            project.Id,
            firstTime);

        var first = project.CreateNextRevision(
            null,
            firstArchive,
            firstTime);

        var secondTime = Now.AddMinutes(2);

        var secondArchive = CreateArchive(
            project.Id,
            secondTime,
            "print(2)");

        var second = project.CreateNextRevision(
            first.Id,
            secondArchive,
            secondTime);

        Assert.NotEqual(
            first.Id,
            second.Id);

        Assert.Equal(
            1L,
            first.RevisionNumber);

        Assert.Equal(
            2L,
            second.RevisionNumber);

        Assert.Equal(
            second.Id,
            project.CurrentRevisionId);

        Assert.Equal(
            2L,
            project.CurrentRevisionNumber);

        Assert.Equal(
            2L,
            project.Version);

        Assert.Equal(
            secondArchive.Id,
            second.SourceArchiveId);
    }

    [Fact]
    public void HistoricalRevisionRemainsUnchanged()
    {
        var project = CreateProject();

        var firstTime = Now.AddMinutes(1);

        var firstArchive = CreateArchive(
            project.Id,
            firstTime);

        var first = project.CreateNextRevision(
            null,
            firstArchive,
            firstTime);

        var originalId = first.Id;

        var originalDigest = firstArchive.Digest;

        var originalContent =
            firstArchive.GetVerifiedContent();

        var secondTime = Now.AddMinutes(2);

        var secondArchive = CreateArchive(
            project.Id,
            secondTime,
            "print(2)");

        project.CreateNextRevision(
            first.Id,
            secondArchive,
            secondTime);

        Assert.Equal(
            originalId,
            first.Id);

        Assert.Equal(
            1L,
            first.RevisionNumber);

        Assert.Equal(
            firstArchive.Id,
            first.SourceArchiveId);

        Assert.Equal(
            firstTime,
            first.CreatedAtUtc);

        Assert.Equal(
            originalDigest,
            firstArchive.Digest);

        Assert.Equal(
            originalContent,
            firstArchive.GetVerifiedContent());
    }

    [Fact]
    public void StaleRevisionIsRejected()
    {
        var project = CreateProject();

        var firstTime = Now.AddMinutes(1);

        var first = project.CreateNextRevision(
            null,
            CreateArchive(
                project.Id,
                firstTime),
            firstTime);

        var secondTime = Now.AddMinutes(2);

        var second = project.CreateNextRevision(
            first.Id,
            CreateArchive(
                project.Id,
                secondTime),
            secondTime);

        var thirdTime = Now.AddMinutes(3);

        var staleArchive = CreateArchive(
            project.Id,
            thirdTime);

        var exception =
            Assert.Throws<WorkspaceRevisionConflictException>(
                () => project.CreateNextRevision(
                    first.Id,
                    staleArchive,
                    thirdTime));

        Assert.Equal(
            first.Id,
            exception.ExpectedRevisionId);

        Assert.Equal(
            second.Id,
            exception.CurrentRevisionId);

        Assert.Equal(
            second.Id,
            project.CurrentRevisionId);

        Assert.Equal(
            2L,
            project.CurrentRevisionNumber);

        Assert.Equal(
            2L,
            project.Version);

        Assert.Equal(
            secondTime,
            project.UpdatedAtUtc);
    }

    [Fact]
    public void NullExpectedRevisionIsRejectedAfterFirstSave()
    {
        var project = CreateProject();

        var timestamp = Now.AddMinutes(1);

        var first = project.CreateNextRevision(
            null,
            CreateArchive(
                project.Id,
                timestamp),
            timestamp);

        var exception =
            Assert.Throws<WorkspaceRevisionConflictException>(
                () => project.CreateNextRevision(
                    null,
                    CreateArchive(
                        project.Id,
                        timestamp),
                    timestamp));

        Assert.Null(
            exception.ExpectedRevisionId);

        Assert.Equal(
            first.Id,
            exception.CurrentRevisionId);
    }

    [Fact]
    public void UnknownExpectedRevisionIsRejected()
    {
        var project = CreateProject();

        var timestamp = Now.AddMinutes(1);

        Assert.Throws<WorkspaceRevisionConflictException>(
            () => project.CreateNextRevision(
                Guid.NewGuid(),
                CreateArchive(
                    project.Id,
                    timestamp),
                timestamp));

        Assert.False(project.HasRevision);

        Assert.Equal(
            0L,
            project.Version);
    }

    [Fact]
    public void EmptyExpectedRevisionIsRejected()
    {
        var project = CreateProject();

        var timestamp = Now.AddMinutes(1);

        Assert.Throws<ArgumentException>(() =>
            project.CreateNextRevision(
                Guid.Empty,
                CreateArchive(
                    project.Id,
                    timestamp),
                timestamp));

        Assert.False(project.HasRevision);
    }

    [Fact]
    public void ArchiveFromAnotherProjectIsRejected()
    {
        var firstProject = CreateProject();

        var secondProject = CreateProject();

        var timestamp = Now.AddMinutes(1);

        var archive = CreateArchive(
            secondProject.Id,
            timestamp);

        Assert.Throws<ArgumentException>(() =>
            firstProject.CreateNextRevision(
                null,
                archive,
                timestamp));

        Assert.False(
            firstProject.HasRevision);

        Assert.Equal(
            0L,
            firstProject.CurrentRevisionNumber);

        Assert.Equal(
            0L,
            firstProject.Version);
    }

    [Fact]
    public void NullArchiveIsRejected()
    {
        var project = CreateProject();

        Assert.Throws<ArgumentNullException>(() =>
            project.CreateNextRevision(
                null,
                null!,
                Now.AddMinutes(1)));

        Assert.False(project.HasRevision);
    }

    [Fact]
    public void DeletedProjectCannotCreateRevision()
    {
        var project = CreateProject();

        project.MarkDeleted(
            Now.AddMinutes(1));

        var timestamp = Now.AddMinutes(2);

        var archive = CreateArchive(
            project.Id,
            timestamp);

        Assert.Throws<InvalidOperationException>(() =>
            project.CreateNextRevision(
                null,
                archive,
                timestamp));

        Assert.False(
            project.HasRevision);

        Assert.Equal(
            1L,
            project.Version);
    }

    [Fact]
    public void RevisionTimestampMustBeUtc()
    {
        var project = CreateProject();

        var archive = CreateArchive(
            project.Id,
            Now);

        var invalidTimestamp =
            DateTime.SpecifyKind(
                Now.AddMinutes(1),
                DateTimeKind.Unspecified);

        Assert.Throws<ArgumentException>(() =>
            project.CreateNextRevision(
                null,
                archive,
                invalidTimestamp));

        Assert.False(project.HasRevision);
    }

    [Fact]
    public void RevisionCannotPrecedeLastProjectUpdate()
    {
        var project = CreateProject();

        project.Rename(
            "Updated Research",
            Now.AddMinutes(2));

        var timestamp = Now.AddMinutes(1);

        var archive = CreateArchive(
            project.Id,
            timestamp);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            project.CreateNextRevision(
                null,
                archive,
                timestamp));

        Assert.False(project.HasRevision);

        Assert.Equal(
            1L,
            project.Version);
    }

    [Fact]
    public void RevisionCannotPrecedeArchive()
    {
        var project = CreateProject();

        var archive = CreateArchive(
            project.Id,
            Now.AddMinutes(2));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            project.CreateNextRevision(
                null,
                archive,
                Now.AddMinutes(1)));

        Assert.False(project.HasRevision);

        Assert.Equal(
            0L,
            project.Version);
    }

    [Fact]
    public void ArchiveCannotPrecedeProjectCreation()
    {
        var project = CreateProject();

        var archive = CreateArchive(
            project.Id,
            Now.AddMinutes(-1));

        Assert.Throws<ArgumentException>(() =>
            project.CreateNextRevision(
                null,
                archive,
                Now.AddMinutes(1)));

        Assert.False(project.HasRevision);
    }

    [Fact]
    public void RenameDoesNotCreateNewRevision()
    {
        var project = CreateProject();

        var timestamp = Now.AddMinutes(1);

        var revision = project.CreateNextRevision(
            null,
            CreateArchive(
                project.Id,
                timestamp),
            timestamp);

        project.Rename(
            "Monte Carlo Research",
            Now.AddMinutes(2));

        Assert.Equal(
            revision.Id,
            project.CurrentRevisionId);

        Assert.Equal(
            1L,
            project.CurrentRevisionNumber);

        Assert.Equal(
            2L,
            project.Version);
    }

    [Fact]
    public void SaveAfterRenameAdvancesIndependentCounters()
    {
        var project = CreateProject();

        var firstTime = Now.AddMinutes(1);

        var first = project.CreateNextRevision(
            null,
            CreateArchive(
                project.Id,
                firstTime),
            firstTime);

        project.Rename(
            "Renamed Research",
            Now.AddMinutes(2));

        var secondTime = Now.AddMinutes(3);

        var second = project.CreateNextRevision(
            first.Id,
            CreateArchive(
                project.Id,
                secondTime),
            secondTime);

        Assert.Equal(
            2L,
            second.RevisionNumber);

        Assert.Equal(
            2L,
            project.CurrentRevisionNumber);

        Assert.Equal(
            3L,
            project.Version);
    }

    [Fact]
    public void DeletionPreservesCurrentRevisionReference()
    {
        var project = CreateProject();

        var timestamp = Now.AddMinutes(1);

        var revision = project.CreateNextRevision(
            null,
            CreateArchive(
                project.Id,
                timestamp),
            timestamp);

        project.MarkDeleted(
            Now.AddMinutes(2));

        Assert.True(
            project.IsDeleted);

        Assert.Equal(
            revision.Id,
            project.CurrentRevisionId);

        Assert.Equal(
            1L,
            project.CurrentRevisionNumber);

        Assert.Equal(
            2L,
            project.Version);
    }

    [Fact]
    public void RevisionPropertiesHaveNoPublicSetters()
    {
        Assert.All(
            typeof(WorkspaceRevision).GetProperties(),
            property => Assert.False(
                property.SetMethod?.IsPublic ?? false));
    }
}