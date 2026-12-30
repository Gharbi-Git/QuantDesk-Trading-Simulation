using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

public interface IResearchBlueprintCatalog
{
    IReadOnlyList<ResearchBlueprintDefinition> ListActive();

    ResearchBlueprintDefinition? Find(
        string? identifier,
        string? version);
}