
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

public sealed record ResearchBlueprintSelection
{
    public ResearchProjectTemplate Template { get; }

    public string Version { get; }

    public string Identifier =>
        ResearchBlueprintRules.GetIdentifier(Template);

    private ResearchBlueprintSelection(
        ResearchProjectTemplate template,
        string version)
    {
        Template = template;

        Version = version;
    }

    public static ResearchBlueprintSelection Create(
        ResearchProjectTemplate template,
        string version)
    {
        ResearchBlueprintRules.ValidateSelection(
            template,
            version);

        return new ResearchBlueprintSelection(
            template,
            version);
    }

    public static ResearchBlueprintSelection Create(
        string identifier,
        string version)
    {
        if (!ResearchBlueprintRules
                .TryParseSelectableIdentifier(
                    identifier,
                    out var template))
        {
            throw new ArgumentException(
                "Unknown or retired research blueprint.",
                nameof(identifier));
        }

        return Create(
            template,
            version);
    }
}
