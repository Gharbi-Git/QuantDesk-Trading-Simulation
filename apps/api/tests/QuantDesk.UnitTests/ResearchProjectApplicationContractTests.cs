
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchProjectApplicationContractTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static ResearchProject CreateProject()
    {
        return ResearchProject.Create(
            Guid.NewGuid(),
            "Options Research",
            ResearchProjectTemplate.Options,
            Now);
    }

    [Fact]
    public void SnapshotContainsProjectMetadata()
    {
        var project = CreateProject();

        var snapshot =
            ResearchProjectSnapshot.FromProject(project);

        Assert.Equal(
            project.Id,
            snapshot.Id);

        Assert.Equal(
            "Options Research",
            snapshot.Name);

        Assert.Equal(
            ResearchProjectTemplate.Options,
            snapshot.Template);

        Assert.Null(snapshot.CurrentRevisionId);

        Assert.Equal(
            0L,
            snapshot.CurrentRevisionNumber);

        Assert.Equal(
            0L,
            snapshot.Version);

        Assert.Equal(
            Now,
            snapshot.CreatedAtUtc);

        Assert.Equal(
            Now,
            snapshot.UpdatedAtUtc);

        Assert.Null(snapshot.DeletedAtUtc);
    }

    [Fact]
    public void SnapshotIsIndependentOfSubsequentDomainChanges()
    {
        var project = CreateProject();

        var original =
            ResearchProjectSnapshot.FromProject(project);

        project.Rename(
            "Renamed Research",
            Now.AddMinutes(1));

        var updated =
            ResearchProjectSnapshot.FromProject(project);

        Assert.Equal(
            "Options Research",
            original.Name);

        Assert.Equal(
            0L,
            original.Version);

        Assert.Equal(
            "Renamed Research",
            updated.Name);

        Assert.Equal(
            1L,
            updated.Version);

        Assert.Equal(
            Now.AddMinutes(1),
            updated.UpdatedAtUtc);
    }

    [Fact]
    public void SnapshotPreservesSoftDeletionMetadata()
    {
        var project = CreateProject();

        var deletedAt =
            Now.AddMinutes(1);

        project.MarkDeleted(deletedAt);

        var snapshot =
            ResearchProjectSnapshot.FromProject(project);

        Assert.Equal(
            deletedAt,
            snapshot.DeletedAtUtc);

        Assert.Equal(
            1L,
            snapshot.Version);

        Assert.Equal(
            deletedAt,
            snapshot.UpdatedAtUtc);
    }

    [Fact]
    public void SnapshotDoesNotExposeInternalOwnership()
    {
        var properties =
            typeof(ResearchProjectSnapshot)
                .GetProperties();

        Assert.DoesNotContain(
            properties,
            property =>
                property.Name == "OwnerUserId");

        Assert.DoesNotContain(
            properties,
            property =>
                property.Name == "NormalizedName");
    }

    [Fact]
    public void NullProjectCannotProduceSnapshot()
    {
        Assert.Throws<ArgumentNullException>(
            () =>
                ResearchProjectSnapshot.FromProject(null!));
    }

    [Fact]
    public void SuccessfulCommandContainsProjectSnapshot()
    {
        var snapshot =
            ResearchProjectSnapshot.FromProject(
                CreateProject());

        var result =
            ResearchProjectCommandResult.Success(
                snapshot);

        Assert.True(result.IsSuccess);

        Assert.Equal(
            ResearchProjectCommandStatus.Success,
            result.Status);

        Assert.Same(
            snapshot,
            result.Project);
    }

    [Fact]
    public void SuccessfulCommandRequiresSnapshot()
    {
        Assert.Throws<ArgumentNullException>(
            () =>
                ResearchProjectCommandResult.Success(
                    null!));
    }

    [Theory]
    [InlineData(
        ResearchProjectCommandStatus.InvalidInput)]
    [InlineData(
        ResearchProjectCommandStatus.NotFound)]
    [InlineData(
        ResearchProjectCommandStatus.NameConflict)]
    [InlineData(
        ResearchProjectCommandStatus.VersionConflict)]
    public void FailureResultsNeverExposeProjectMetadata(
        ResearchProjectCommandStatus status)
    {
        var result = status switch
        {
            ResearchProjectCommandStatus.InvalidInput =>
                ResearchProjectCommandResult.InvalidInput(),

            ResearchProjectCommandStatus.NotFound =>
                ResearchProjectCommandResult.NotFound(),

            ResearchProjectCommandStatus.NameConflict =>
                ResearchProjectCommandResult.NameConflict(),

            ResearchProjectCommandStatus.VersionConflict =>
                ResearchProjectCommandResult.VersionConflict(),

            _ => throw new ArgumentOutOfRangeException(
                nameof(status))
        };

        Assert.False(result.IsSuccess);

        Assert.Equal(
            status,
            result.Status);

        Assert.Null(result.Project);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 50)]
    [InlineData(0, 100)]
    [InlineData(50, 50)]
    [InlineData(1000, 100)]
    public void ValidPaginationIsAccepted(
        int offset,
        int limit)
    {
        Assert.True(
            ResearchProjectPagination.IsValid(
                offset,
                limit));
    }

    [Theory]
    [InlineData(-1, 50)]
    [InlineData(0, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 101)]
    [InlineData(0, int.MaxValue)]
    public void InvalidPaginationIsRejected(
        int offset,
        int limit)
    {
        Assert.False(
            ResearchProjectPagination.IsValid(
                offset,
                limit));
    }

    [Fact]
    public void DefaultPaginationIsBoundedAndValid()
    {
        Assert.Equal(
            50,
            ResearchProjectPagination.DefaultLimit);

        Assert.Equal(
            100,
            ResearchProjectPagination.MaximumLimit);

        Assert.True(
            ResearchProjectPagination.IsValid(
                0,
                ResearchProjectPagination.DefaultLimit));
    }

    [Fact]
    public void CreateRequestDoesNotAcceptOwnerIdentifier()
    {
        var properties =
            typeof(CreateResearchProjectRequest)
                .GetProperties();

        Assert.DoesNotContain(
            properties,
            property =>
                property.Name == "OwnerUserId");

        Assert.DoesNotContain(
            properties,
            property =>
                property.Name == "UserId");
    }

    [Fact]
    public void RenameRequestCarriesExpectedVersion()
    {
        var request =
            new RenameResearchProjectRequest(
                "New Research",
                7);

        Assert.Equal(
            "New Research",
            request.Name);

        Assert.Equal(
            7L,
            request.ExpectedVersion);
    }

    [Fact]
    public void DeleteRequestCarriesExpectedVersion()
    {
        var request =
            new DeleteResearchProjectRequest(12);

        Assert.Equal(
            12L,
            request.ExpectedVersion);
    }
}
