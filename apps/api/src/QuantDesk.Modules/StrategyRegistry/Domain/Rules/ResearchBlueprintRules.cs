
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class ResearchBlueprintRules
{
    public const string InitialVersion = "1.0";

    public static bool IsPersistedTemplate(
        ResearchProjectTemplate template)
    {
        return template is
            ResearchProjectTemplate.Blank or
            ResearchProjectTemplate.Momentum or
            ResearchProjectTemplate.Options or
            ResearchProjectTemplate.Exploratory or
            ResearchProjectTemplate.Modular or
            ResearchProjectTemplate.Experiment or
            ResearchProjectTemplate.Pipeline;
    }

    public static bool IsSelectable(
        ResearchProjectTemplate template)
    {
        return template is
            ResearchProjectTemplate.Blank or
            ResearchProjectTemplate.Exploratory or
            ResearchProjectTemplate.Modular or
            ResearchProjectTemplate.Experiment or
            ResearchProjectTemplate.Pipeline;
    }

    public static bool IsRetired(
        ResearchProjectTemplate template)
    {
        return template is
            ResearchProjectTemplate.Momentum or
            ResearchProjectTemplate.Options;
    }

    public static bool IsSupportedVersion(
        ResearchProjectTemplate template,
        string? version)
    {
        return IsSelectable(template) &&
               string.Equals(
                   version,
                   InitialVersion,
                   StringComparison.Ordinal);
    }

    public static string GetIdentifier(
        ResearchProjectTemplate template)
    {
        return template switch
        {
            ResearchProjectTemplate.Blank =>
                "blank",

            ResearchProjectTemplate.Momentum =>
                "momentum",

            ResearchProjectTemplate.Options =>
                "options",

            ResearchProjectTemplate.Exploratory =>
                "exploratory",

            ResearchProjectTemplate.Modular =>
                "modular",

            ResearchProjectTemplate.Experiment =>
                "experiment",

            ResearchProjectTemplate.Pipeline =>
                "pipeline",

            _ => throw new ArgumentOutOfRangeException(
                nameof(template),
                template,
                "Unknown research blueprint identity.")
        };
    }

    public static bool TryParsePersistedIdentifier(
        string? identifier,
        out ResearchProjectTemplate template)
    {
        template = identifier switch
        {
            "blank" =>
                ResearchProjectTemplate.Blank,

            "momentum" =>
                ResearchProjectTemplate.Momentum,

            "options" =>
                ResearchProjectTemplate.Options,

            "exploratory" =>
                ResearchProjectTemplate.Exploratory,

            "modular" =>
                ResearchProjectTemplate.Modular,

            "experiment" =>
                ResearchProjectTemplate.Experiment,

            "pipeline" =>
                ResearchProjectTemplate.Pipeline,

            _ => default
        };

        return IsPersistedTemplate(template);
    }

    public static bool TryParseSelectableIdentifier(
        string? identifier,
        out ResearchProjectTemplate template)
    {
        if (TryParsePersistedIdentifier(
                identifier,
                out template) &&
            IsSelectable(template))
        {
            return true;
        }

        template = default;

        return false;
    }

    public static void ValidateSelection(
        ResearchProjectTemplate template,
        string? version)
    {
        if (!IsPersistedTemplate(template))
        {
            throw new ArgumentOutOfRangeException(
                nameof(template),
                template,
                "Unknown research blueprint identity.");
        }

        if (!IsSelectable(template))
        {
            throw new ArgumentException(
                "The research blueprint is retired.",
                nameof(template));
        }

        if (!IsSupportedVersion(template, version))
        {
            throw new ArgumentException(
                "The requested research blueprint version is unsupported.",
                nameof(version));
        }
    }
}
