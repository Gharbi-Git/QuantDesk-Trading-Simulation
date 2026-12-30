using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class DatasetAttachmentTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static ResearchProject CreateProject()
    {
        return ResearchProject.Create(
            Guid.NewGuid(),
            "Market Data Research",
            ResearchProjectTemplate.Blank,
            Now);
    }

    private static DatasetAttachment CreateAttachment(
        ResearchProject project,
        string datasetId = "dataset-001",
        string version = "version-003",
        string alias = "equity_prices",
        DatasetFormat format = DatasetFormat.Csv)
    {
        return DatasetAttachment.Create(
            project,
            datasetId,
            version,
            alias,
            format,
            Now);
    }

    [Fact]
    public void CreateInitializesAttachmentCorrectly()
    {
        var project = CreateProject();

        var attachment = CreateAttachment(project);

        Assert.NotEqual(Guid.Empty, attachment.Id);

        Assert.Equal(
            project.Id,
            attachment.ProjectId);

        Assert.Equal(
            "dataset-001",
            attachment.DatasetId);

        Assert.Equal(
            "version-003",
            attachment.DatasetVersion);

        Assert.Equal(
            "equity_prices",
            attachment.Alias);

        Assert.Equal(
            DatasetFormat.Csv,
            attachment.Format);

        Assert.Equal(
            Now,
            attachment.CreatedAtUtc);
    }

    [Fact]
    public void AttachmentsHaveIndependentIdentities()
    {
        var project = CreateProject();

        var first = CreateAttachment(project);

        var second = CreateAttachment(project);

        Assert.NotEqual(first.Id, second.Id);
    }

    [Theory]
    [InlineData("dataset-001")]
    [InlineData("market:equities:aapl")]
    [InlineData("dataset_123")]
    [InlineData("dataset.v2")]
    [InlineData("AAPL")]
    public void ValidDatasetIdentifiersArePreserved(
        string datasetId)
    {
        var attachment = CreateAttachment(
            CreateProject(),
            datasetId: datasetId);

        Assert.Equal(
            datasetId,
            attachment.DatasetId);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("dataset/001")]
    [InlineData("dataset\\001")]
    [InlineData("https://example.com/data.csv")]
    [InlineData("../dataset")]
    [InlineData("dataset\n001")]
    [InlineData("donn\u00E9es")]
    public void InvalidDatasetIdentifiersAreRejected(
        string datasetId)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateAttachment(
                CreateProject(),
                datasetId: datasetId));
    }

    [Fact]
    public void DatasetIdentifierLengthIsBounded()
    {
        var valid = new string('a', 128);

        var invalid = new string('a', 129);

        var attachment = CreateAttachment(
            CreateProject(),
            datasetId: valid);

        Assert.Equal(
            valid,
            attachment.DatasetId);

        Assert.Throws<ArgumentException>(() =>
            CreateAttachment(
                CreateProject(),
                datasetId: invalid));
    }

    [Theory]
    [InlineData("v1")]
    [InlineData("version-003")]
    [InlineData("2026-11-30")]
    [InlineData("snapshot:123")]
    public void ExplicitVersionsArePreserved(
        string version)
    {
        var attachment = CreateAttachment(
            CreateProject(),
            version: version);

        Assert.Equal(
            version,
            attachment.DatasetVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("latest")]
    [InlineData("../version")]
    [InlineData("version/003")]
    [InlineData("version\n003")]
    public void InvalidVersionsAreRejected(
        string version)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateAttachment(
                CreateProject(),
                version: version));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("aapl")]
    [InlineData("aapl_prices")]
    [InlineData("sp500_prices")]
    [InlineData("risk_free_rates_2026")]
    public void ValidAliasesArePreserved(
        string alias)
    {
        var attachment = CreateAttachment(
            CreateProject(),
            alias: alias);

        Assert.Equal(
            alias,
            attachment.Alias);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("AAPL")]
    [InlineData("aapl-prices")]
    [InlineData("aapl prices")]
    [InlineData("1prices")]
    [InlineData("_prices")]
    [InlineData("prices.csv")]
    [InlineData("../prices")]
    [InlineData("aapl/prices")]
    [InlineData("aapl\\prices")]
    [InlineData("prices\n")]
    [InlineData(" prices")]
    [InlineData("prices ")]
    [InlineData("caf\u00E9")]
    public void InvalidAliasesAreRejected(
        string alias)
    {
        Assert.Throws<ArgumentException>(() =>
            CreateAttachment(
                CreateProject(),
                alias: alias));
    }

    [Fact]
    public void MaximumAliasLengthIsAccepted()
    {
        var alias = new string('a', 64);

        var attachment = CreateAttachment(
            CreateProject(),
            alias: alias);

        Assert.Equal(
            64,
            attachment.Alias.Length);
    }

    [Fact]
    public void ExcessiveAliasLengthIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            CreateAttachment(
                CreateProject(),
                alias: new string('a', 65)));
    }

    [Theory]
    [InlineData(
        DatasetFormat.Csv,
        "csv",
        "equity_prices.csv")]
    [InlineData(
        DatasetFormat.Parquet,
        "parquet",
        "equity_prices.parquet")]
    public void SupportedFormatsProduceLogicalNames(
        DatasetFormat format,
        string wireFormat,
        string expectedFileName)
    {
        var attachment = CreateAttachment(
            CreateProject(),
            format: format);

        Assert.Equal(
            wireFormat,
            attachment.GetWireFormat());

        Assert.Equal(
            expectedFileName,
            attachment.GetLogicalFileName());
    }

    [Fact]
    public void UnknownFormatIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CreateAttachment(
                CreateProject(),
                format: (DatasetFormat)999));
    }

    [Fact]
    public void LogicalFileNameDoesNotUseDatasetId()
    {
        var attachment = CreateAttachment(
            CreateProject(),
            datasetId: "market:equities:aapl",
            alias: "prices");

        Assert.Equal(
            "prices.csv",
            attachment.GetLogicalFileName());
    }

    [Fact]
    public void LogicalFileNameRejectsUnsafeAliases()
    {
        Assert.Throws<ArgumentException>(() =>
            DatasetAttachmentRules.GetLogicalFileName(
                "../prices",
                DatasetFormat.Csv));
    }

    [Fact]
    public void NullProjectIsRejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            DatasetAttachment.Create(
                null!,
                "dataset-001",
                "version-001",
                "prices",
                DatasetFormat.Csv,
                Now));
    }

    [Fact]
    public void DeletedProjectCannotAttachDatasets()
    {
        var project = CreateProject();

        project.MarkDeleted(
            Now.AddMinutes(1));

        Assert.Throws<InvalidOperationException>(() =>
            CreateAttachment(project));
    }

    [Fact]
    public void AttachmentRejectsNonUtcTimestamp()
    {
        var invalidTime = DateTime.SpecifyKind(
            Now,
            DateTimeKind.Unspecified);

        Assert.Throws<ArgumentException>(() =>
            DatasetAttachment.Create(
                CreateProject(),
                "dataset-001",
                "version-001",
                "prices",
                DatasetFormat.Csv,
                invalidTime));
    }

    [Fact]
    public void AttachmentCannotPrecedeProject()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DatasetAttachment.Create(
                CreateProject(),
                "dataset-001",
                "version-001",
                "prices",
                DatasetFormat.Csv,
                Now.AddMinutes(-1)));
    }

    [Fact]
    public void ProjectAssociationCanBeVerified()
    {
        var project = CreateProject();

        var attachment = CreateAttachment(project);

        Assert.True(
            attachment.BelongsToProject(project.Id));

        Assert.False(
            attachment.BelongsToProject(Guid.NewGuid()));

        Assert.False(
            attachment.BelongsToProject(Guid.Empty));
    }

    [Fact]
    public void PropertiesHaveNoPublicSetters()
    {
        Assert.All(
            typeof(DatasetAttachment).GetProperties(),
            property => Assert.False(
                property.SetMethod?.IsPublic ?? false));
    }

    [Fact]
    public void ReplacementDoesNotModifyOriginalAttachment()
    {
        var project = CreateProject();

        var original = CreateAttachment(
            project,
            version: "version-003");

        var replacement = CreateAttachment(
            project,
            version: "version-004");

        Assert.NotEqual(
            original.Id,
            replacement.Id);

        Assert.Equal(
            "version-003",
            original.DatasetVersion);

        Assert.Equal(
            "version-004",
            replacement.DatasetVersion);

        Assert.Equal(
            original.Alias,
            replacement.Alias);
    }
}