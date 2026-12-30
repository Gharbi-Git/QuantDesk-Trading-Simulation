
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchBlueprintDomainTests
{
    [Theory]
    [InlineData(
        ResearchProjectTemplate.Blank,
        1,
        "blank",
        true)]

    [InlineData(
        ResearchProjectTemplate.Momentum,
        2,
        "momentum",
        false)]

    [InlineData(
        ResearchProjectTemplate.Options,
        3,
        "options",
        false)]

    [InlineData(
        ResearchProjectTemplate.Exploratory,
        4,
        "exploratory",
        true)]

    [InlineData(
        ResearchProjectTemplate.Modular,
        5,
        "modular",
        true)]

    [InlineData(
        ResearchProjectTemplate.Experiment,
        6,
        "experiment",
        true)]

    [InlineData(
        ResearchProjectTemplate.Pipeline,
        7,
        "pipeline",
        true)]
    public void PersistedIdentitiesRemainStable(
        ResearchProjectTemplate template,
        int numericValue,
        string identifier,
        bool selectable)
    {
        Assert.Equal(
            numericValue,
            (int)template);

        Assert.True(
            ResearchBlueprintRules
                .IsPersistedTemplate(template));

        Assert.Equal(
            identifier,
            ResearchBlueprintRules
                .GetIdentifier(template));

        Assert.Equal(
            selectable,
            ResearchBlueprintRules
                .IsSelectable(template));

        Assert.Equal(
            !selectable,
            ResearchBlueprintRules
                .IsRetired(template));

        Assert.True(
            ResearchBlueprintRules
                .TryParsePersistedIdentifier(
                    identifier,
                    out var persisted));

        Assert.Equal(
            template,
            persisted);

        var parsed =
            ResearchBlueprintRules
                .TryParseSelectableIdentifier(
                    identifier,
                    out var selected);

        Assert.Equal(
            selectable,
            parsed);

        Assert.Equal(
            selectable
                ? template
                : default,
            selected);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(8)]
    public void UnknownEnumValuesAreRejected(
        int numericValue)
    {
        var template =
            (ResearchProjectTemplate)numericValue;

        Assert.False(
            ResearchBlueprintRules
                .IsPersistedTemplate(template));

        Assert.False(
            ResearchBlueprintRules
                .IsSelectable(template));

        Assert.False(
            ResearchBlueprintRules
                .IsRetired(template));

        Assert.False(
            ResearchBlueprintRules
                .IsSupportedVersion(
                    template,
                    "1.0"));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => ResearchBlueprintRules
                .GetIdentifier(template));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => ResearchBlueprintSelection.Create(
                template,
                "1.0"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("MODULAR")]
    [InlineData("Modular")]
    [InlineData(" modular")]
    [InlineData("modular ")]
    [InlineData("4")]
    public void InvalidWireIdentifiersAreRejected(
        string? identifier)
    {
        Assert.False(
            ResearchBlueprintRules
                .TryParsePersistedIdentifier(
                    identifier,
                    out var persisted));

        Assert.Equal(
            default(ResearchProjectTemplate),
            persisted);

        Assert.False(
            ResearchBlueprintRules
                .TryParseSelectableIdentifier(
                    identifier,
                    out var selected));

        Assert.Equal(
            default(ResearchProjectTemplate),
            selected);

        Assert.Throws<ArgumentException>(
            () => ResearchBlueprintSelection.Create(
                identifier!,
                "1.0"));
    }

    [Theory]
    [InlineData(
        ResearchProjectTemplate.Blank,
        "blank")]

    [InlineData(
        ResearchProjectTemplate.Exploratory,
        "exploratory")]

    [InlineData(
        ResearchProjectTemplate.Modular,
        "modular")]

    [InlineData(
        ResearchProjectTemplate.Experiment,
        "experiment")]

    [InlineData(
        ResearchProjectTemplate.Pipeline,
        "pipeline")]
    public void ActiveBlueprintsSupportInitialVersion(
        ResearchProjectTemplate template,
        string identifier)
    {
        Assert.True(
            ResearchBlueprintRules
                .IsSupportedVersion(
                    template,
                    "1.0"));

        var fromTemplate =
            ResearchBlueprintSelection.Create(
                template,
                "1.0");

        var fromIdentifier =
            ResearchBlueprintSelection.Create(
                identifier,
                "1.0");

        Assert.Equal(
            template,
            fromTemplate.Template);

        Assert.Equal(
            identifier,
            fromTemplate.Identifier);

        Assert.Equal(
            "1.0",
            fromTemplate.Version);

        Assert.Equal(
            fromTemplate,
            fromIdentifier);
    }

    [Theory]
    [InlineData(
        ResearchProjectTemplate.Momentum,
        "momentum")]

    [InlineData(
        ResearchProjectTemplate.Options,
        "options")]
    public void RetiredBlueprintsCannotBeSelected(
        ResearchProjectTemplate template,
        string identifier)
    {
        Assert.True(
            ResearchBlueprintRules
                .IsPersistedTemplate(template));

        Assert.True(
            ResearchBlueprintRules
                .IsRetired(template));

        Assert.False(
            ResearchBlueprintRules
                .IsSupportedVersion(
                    template,
                    "1.0"));

        Assert.Throws<ArgumentException>(
            () => ResearchBlueprintSelection.Create(
                template,
                "1.0"));

        Assert.Throws<ArgumentException>(
            () => ResearchBlueprintSelection.Create(
                identifier,
                "1.0"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1.00")]
    [InlineData("2.0")]
    [InlineData(" 1.0")]
    [InlineData("1.0 ")]
    public void UnsupportedVersionsAreRejected(
        string? version)
    {
        Assert.False(
            ResearchBlueprintRules
                .IsSupportedVersion(
                    ResearchProjectTemplate.Modular,
                    version));

        Assert.Throws<ArgumentException>(
            () => ResearchBlueprintSelection.Create(
                ResearchProjectTemplate.Modular,
                version!));

        Assert.Throws<ArgumentException>(
            () => ResearchBlueprintSelection.Create(
                "modular",
                version!));
    }

    [Fact]
    public void BlueprintSelectionHasValueEquality()
    {
        var first =
            ResearchBlueprintSelection.Create(
                "modular",
                "1.0");

        var second =
            ResearchBlueprintSelection.Create(
                ResearchProjectTemplate.Modular,
                "1.0");

        var different =
            ResearchBlueprintSelection.Create(
                "experiment",
                "1.0");

        Assert.NotSame(
            first,
            second);

        Assert.Equal(
            first,
            second);

        Assert.Equal(
            first.GetHashCode(),
            second.GetHashCode());

        Assert.NotEqual(
            first,
            different);
    }
}
