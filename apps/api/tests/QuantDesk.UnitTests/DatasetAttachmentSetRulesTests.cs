using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class DatasetAttachmentSetRulesTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static ResearchProject CreateProject()
    {
        return ResearchProject.Create(
            Guid.NewGuid(),
            "Dataset Research",
            ResearchProjectTemplate.Blank,
            Now);
    }

    private static DatasetAttachment CreateAttachment(
        ResearchProject project,
        string alias,
        string datasetId = "dataset-001",
        string version = "version-001",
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
    public void EmptyAttachmentCollectionIsAllowed()
    {
        var project = CreateProject();

        var result = DatasetAttachmentSetRules.Validate(
            project.Id,
            Array.Empty<DatasetAttachment>());

        Assert.Empty(result);
    }

    [Fact]
    public void UniqueAliasesAreAccepted()
    {
        var project = CreateProject();

        var attachments = new[]
        {
            CreateAttachment(
                project,
                "equity_prices"),

            CreateAttachment(
                project,
                "interest_rates")
        };

        var result = DatasetAttachmentSetRules.Validate(
            project.Id,
            attachments);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void DuplicateAliasesAreRejected()
    {
        var project = CreateProject();

        var attachments = new[]
        {
            CreateAttachment(
                project,
                "prices",
                datasetId: "dataset-001"),

            CreateAttachment(
                project,
                "prices",
                datasetId: "dataset-002")
        };

        Assert.Throws<ArgumentException>(() =>
            DatasetAttachmentSetRules.Validate(
                project.Id,
                attachments));
    }

    [Fact]
    public void DifferentFormatsCannotShareAlias()
    {
        var project = CreateProject();

        var attachments = new[]
        {
            CreateAttachment(
                project,
                "prices",
                format: DatasetFormat.Csv),

            CreateAttachment(
                project,
                "prices",
                format: DatasetFormat.Parquet)
        };

        Assert.Throws<ArgumentException>(() =>
            DatasetAttachmentSetRules.Validate(
                project.Id,
                attachments));
    }

    [Fact]
    public void SameDatasetCanUseDifferentAliases()
    {
        var project = CreateProject();

        var attachments = new[]
        {
            CreateAttachment(
                project,
                "prices_a"),

            CreateAttachment(
                project,
                "prices_b")
        };

        var result = DatasetAttachmentSetRules.Validate(
            project.Id,
            attachments);

        Assert.Equal(2, result.Count);

        Assert.Equal(
            result[0].DatasetId,
            result[1].DatasetId);
    }

    [Fact]
    public void DifferentVersionsCanUseDifferentAliases()
    {
        var project = CreateProject();

        var attachments = new[]
        {
            CreateAttachment(
                project,
                "old_prices",
                version: "version-001"),

            CreateAttachment(
                project,
                "new_prices",
                version: "version-002")
        };

        var result = DatasetAttachmentSetRules.Validate(
            project.Id,
            attachments);

        Assert.Equal(2, result.Count);

        Assert.NotEqual(
            result[0].DatasetVersion,
            result[1].DatasetVersion);
    }

    [Fact]
    public void DuplicateAttachmentIdentityIsRejected()
    {
        var project = CreateProject();

        var attachment = CreateAttachment(
            project,
            "prices");

        Assert.Throws<ArgumentException>(() =>
            DatasetAttachmentSetRules.Validate(
                project.Id,
                new[] { attachment, attachment }));
    }

    [Fact]
    public void CrossProjectAttachmentsAreRejected()
    {
        var firstProject = CreateProject();

        var secondProject = CreateProject();

        var attachments = new[]
        {
            CreateAttachment(
                firstProject,
                "prices"),

            CreateAttachment(
                secondProject,
                "benchmark")
        };

        Assert.Throws<ArgumentException>(() =>
            DatasetAttachmentSetRules.Validate(
                firstProject.Id,
                attachments));
    }

    [Fact]
    public void AliasCanBeReusedAcrossProjects()
    {
        var firstProject = CreateProject();

        var secondProject = CreateProject();

        var first = CreateAttachment(
            firstProject,
            "prices");

        var second = CreateAttachment(
            secondProject,
            "prices");

        Assert.Single(
            DatasetAttachmentSetRules.Validate(
                firstProject.Id,
                new[] { first }));

        Assert.Single(
            DatasetAttachmentSetRules.Validate(
                secondProject.Id,
                new[] { second }));
    }

    [Fact]
    public void MaximumAttachmentCountIsAccepted()
    {
        var project = CreateProject();

        var attachments = Enumerable.Range(
                0,
                DatasetAttachmentRules.MaxAttachmentsPerProject)
            .Select(index =>
                CreateAttachment(
                    project,
                    $"dataset_{index}"));

        var result = DatasetAttachmentSetRules.Validate(
            project.Id,
            attachments);

        Assert.Equal(
            32,
            result.Count);
    }

    [Fact]
    public void ExcessiveAttachmentCountIsRejected()
    {
        var project = CreateProject();

        var attachments = Enumerable.Range(
                0,
                DatasetAttachmentRules.MaxAttachmentsPerProject + 1)
            .Select(index =>
                CreateAttachment(
                    project,
                    $"dataset_{index}"));

        Assert.Throws<ArgumentException>(() =>
            DatasetAttachmentSetRules.Validate(
                project.Id,
                attachments));
    }

    [Fact]
    public void NullAttachmentIsRejected()
    {
        var project = CreateProject();

        Assert.Throws<ArgumentException>(() =>
            DatasetAttachmentSetRules.Validate(
                project.Id,
                new DatasetAttachment[] { null! }));
    }

    [Fact]
    public void NullCollectionIsRejected()
    {
        var project = CreateProject();

        Assert.Throws<ArgumentNullException>(() =>
            DatasetAttachmentSetRules.Validate(
                project.Id,
                null!));
    }

    [Fact]
    public void EmptyProjectIdentifierIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            DatasetAttachmentSetRules.Validate(
                Guid.Empty,
                Array.Empty<DatasetAttachment>()));
    }

    [Fact]
    public void ValidatedCollectionIsIndependentOfInput()
    {
        var project = CreateProject();

        var input = new List<DatasetAttachment>
        {
            CreateAttachment(
                project,
                "prices")
        };

        var result = DatasetAttachmentSetRules.Validate(
            project.Id,
            input);

        input.Clear();

        Assert.Single(result);
    }

    [Fact]
    public void ValidatedCollectionCannotBeModified()
    {
        var project = CreateProject();

        var result = DatasetAttachmentSetRules.Validate(
            project.Id,
            new[]
            {
                CreateAttachment(
                    project,
                    "prices")
            });

        var collection =
            Assert.IsAssignableFrom<IList<DatasetAttachment>>(
                result);

        Assert.Throws<NotSupportedException>(() =>
            collection.Add(
                CreateAttachment(
                    project,
                    "benchmark")));
    }
}