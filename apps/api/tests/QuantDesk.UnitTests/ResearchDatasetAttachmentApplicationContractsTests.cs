
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchDatasetAttachmentApplicationContractsTests
{
    private const string DatasetId =
        "equities-aapl";

    private const string DatasetVersion =
        "v2026-12-01";

    private const string Alias =
        "aapl_prices";

    private static readonly Guid OwnerId =
        Guid.Parse(
            "a38d315a-a487-47c3-9f38-4ab22a597631");

    private static readonly Guid ProjectId =
        Guid.Parse(
            "b0905dc2-fb94-4dd3-bfd1-2069bb5c09c8");

    private static readonly DateTime Timestamp =
        new(
            2026,
            12,
            1,
            12,
            0,
            0,
            DateTimeKind.Utc);

    private static DatasetAttachment CreateAttachment(
        DatasetFormat format = DatasetFormat.Csv)
    {
        var project =
            ResearchProject.Create(
                OwnerId,
                "Market Data Research",
                ResearchProjectTemplate.Blank,
                Timestamp);

        return DatasetAttachment.Create(
            project,
            DatasetId,
            DatasetVersion,
            Alias,
            format,
            Timestamp);
    }

    private static ResearchDatasetAccessResolution
        CreateResolution()
    {
        return new ResearchDatasetAccessResolution(
            OwnerId,
            ProjectId,
            DatasetId,
            DatasetVersion,
            DatasetFormat.Csv);
    }

    // ---------------------------------------------------
    // Application request validation
    // ---------------------------------------------------

    [Theory]
    [InlineData(
        "equities-aapl",
        "v2026-12-01",
        "aapl_prices",
        1,
        true)]

    [InlineData(
        "equities-aapl",
        "v2026-12-01",
        "aapl_prices",
        2,
        true)]

    [InlineData(
        null,
        "v2026-12-01",
        "aapl_prices",
        1,
        false)]

    [InlineData(
        " ",
        "v2026-12-01",
        "aapl_prices",
        1,
        false)]

    [InlineData(
        "equities-aapl",
        null,
        "aapl_prices",
        1,
        false)]

    [InlineData(
        "equities-aapl",
        " ",
        "aapl_prices",
        1,
        false)]

    [InlineData(
        "equities-aapl",
        "v2026-12-01",
        null,
        1,
        false)]

    [InlineData(
        "equities-aapl",
        "v2026-12-01",
        " ",
        1,
        false)]

    [InlineData(
        "equities-aapl",
        "v2026-12-01",
        "aapl_prices",
        0,
        false)]

    [InlineData(
        "equities-aapl",
        "v2026-12-01",
        "aapl_prices",
        999,
        false)]

    public void CreateRequestValidatesRequiredFields(
        string? datasetId,
        string? datasetVersion,
        string? alias,
        int format,
        bool expectedValid)
    {
        var request =
            new CreateResearchDatasetAttachmentRequest(
                datasetId,
                datasetVersion,
                alias,
                (DatasetFormat)format);

        Assert.Equal(
            expectedValid,
            request.IsValid);
    }

    // ---------------------------------------------------
    // Immutable attachment snapshot mapping
    // ---------------------------------------------------

    [Theory]
    [InlineData(
        DatasetFormat.Csv,
        "aapl_prices.csv")]

    [InlineData(
        DatasetFormat.Parquet,
        "aapl_prices.parquet")]

    public void SnapshotPreservesAttachmentMetadata(
        DatasetFormat format,
        string expectedFileName)
    {
        var attachment =
            CreateAttachment(format);

        var snapshot =
            ResearchDatasetAttachmentSnapshot
                .FromAttachment(attachment);

        Assert.Equal(
            attachment.Id,
            snapshot.Id);

        Assert.NotEqual(
            Guid.Empty,
            snapshot.Id);

        Assert.Equal(
            attachment.ProjectId,
            snapshot.ProjectId);

        Assert.Equal(
            DatasetId,
            snapshot.DatasetId);

        Assert.Equal(
            DatasetVersion,
            snapshot.DatasetVersion);

        Assert.Equal(
            Alias,
            snapshot.Alias);

        Assert.Equal(
            format,
            snapshot.Format);

        Assert.Equal(
            expectedFileName,
            snapshot.LogicalFileName);

        Assert.Equal(
            attachment.GetLogicalFileName(),
            snapshot.LogicalFileName);

        Assert.Equal(
            Timestamp,
            snapshot.CreatedAtUtc);

        Assert.Equal(
            DateTimeKind.Utc,
            snapshot.CreatedAtUtc.Kind);
    }

    [Fact]
    public void SnapshotFactoryRejectsNullAttachment()
    {
        Assert.Throws<ArgumentNullException>(
            () =>
                ResearchDatasetAttachmentSnapshot
                    .FromAttachment(null!));
    }

    // ---------------------------------------------------
    // Exact dataset authorization resolution
    // ---------------------------------------------------

    [Theory]
    [InlineData("none", true)]
    [InlineData("owner", false)]
    [InlineData("project", false)]
    [InlineData("dataset", false)]
    [InlineData("version", false)]
    [InlineData("format", false)]
    [InlineData("case", false)]

    public void DatasetResolutionMustMatchExactAccessRequest(
        string mutation,
        bool expectedMatch)
    {
        var original =
            CreateResolution();

        var resolution =
            mutation switch
            {
                "none" =>
                    original,

                "owner" =>
                    original with
                    {
                        OwnerUserId = Guid.NewGuid()
                    },

                "project" =>
                    original with
                    {
                        ProjectId = Guid.NewGuid()
                    },

                "dataset" =>
                    original with
                    {
                        DatasetId = "equities-msft"
                    },

                "version" =>
                    original with
                    {
                        DatasetVersion = "v2026-12-02"
                    },

                "format" =>
                    original with
                    {
                        Format = DatasetFormat.Parquet
                    },

                "case" =>
                    original with
                    {
                        DatasetId = "EQUITIES-AAPL"
                    },

                _ => throw new ArgumentOutOfRangeException(
                    nameof(mutation))
            };

        var matches =
            resolution.Matches(
                OwnerId,
                ProjectId,
                DatasetId,
                DatasetVersion,
                DatasetFormat.Csv);

        Assert.Equal(
            expectedMatch,
            matches);
    }

    [Fact]
    public void InvalidAccessScopesCannotMatchEvenWhenEqual()
    {
        var original =
            CreateResolution();

        var emptyOwner =
            original with
            {
                OwnerUserId = Guid.Empty
            };

        Assert.False(
            emptyOwner.Matches(
                Guid.Empty,
                ProjectId,
                DatasetId,
                DatasetVersion,
                DatasetFormat.Csv));

        var emptyProject =
            original with
            {
                ProjectId = Guid.Empty
            };

        Assert.False(
            emptyProject.Matches(
                OwnerId,
                Guid.Empty,
                DatasetId,
                DatasetVersion,
                DatasetFormat.Csv));

        var emptyDataset =
            original with
            {
                DatasetId = ""
            };

        Assert.False(
            emptyDataset.Matches(
                OwnerId,
                ProjectId,
                "",
                DatasetVersion,
                DatasetFormat.Csv));

        var emptyVersion =
            original with
            {
                DatasetVersion = ""
            };

        Assert.False(
            emptyVersion.Matches(
                OwnerId,
                ProjectId,
                DatasetId,
                "",
                DatasetFormat.Csv));

        var invalidFormat =
            original with
            {
                Format = (DatasetFormat)999
            };

        Assert.False(
            invalidFormat.Matches(
                OwnerId,
                ProjectId,
                DatasetId,
                DatasetVersion,
                (DatasetFormat)999));
    }

    // ---------------------------------------------------
    // Application command result invariants
    // ---------------------------------------------------

    [Fact]
    public void SuccessfulCommandContainsAttachmentSnapshot()
    {
        var snapshot =
            ResearchDatasetAttachmentSnapshot
                .FromAttachment(
                    CreateAttachment());

        var result =
            ResearchDatasetAttachmentCommandResult
                .Success(snapshot);

        Assert.True(result.IsSuccess);

        Assert.Equal(
            ResearchDatasetAttachmentCommandStatus.Success,
            result.Status);

        Assert.Equal(
            snapshot,
            result.Attachment);
    }

    [Theory]
    [InlineData(
        ResearchDatasetAttachmentCommandStatus.InvalidInput)]
    [InlineData(
        ResearchDatasetAttachmentCommandStatus.ProjectNotFound)]
    [InlineData(
        ResearchDatasetAttachmentCommandStatus.AttachmentNotFound)]
    [InlineData(
        ResearchDatasetAttachmentCommandStatus.AliasConflict)]
    [InlineData(
        ResearchDatasetAttachmentCommandStatus.LimitExceeded)]
    [InlineData(
        ResearchDatasetAttachmentCommandStatus.DatasetUnavailable)]

    public void FailedCommandDoesNotContainAttachmentMetadata(
        ResearchDatasetAttachmentCommandStatus status)
    {
        var result =
            ResearchDatasetAttachmentCommandResult
                .Failure(status);

        Assert.False(result.IsSuccess);

        Assert.Equal(
            status,
            result.Status);

        Assert.Null(
            result.Attachment);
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
                ResearchDatasetAttachmentCommandResult
                    .Failure(
                        (ResearchDatasetAttachmentCommandStatus)
                            status));
    }

    [Fact]
    public void SuccessFactoryRejectsNullAttachment()
    {
        Assert.Throws<ArgumentNullException>(
            () =>
                ResearchDatasetAttachmentCommandResult
                    .Success(null!));
    }
}
