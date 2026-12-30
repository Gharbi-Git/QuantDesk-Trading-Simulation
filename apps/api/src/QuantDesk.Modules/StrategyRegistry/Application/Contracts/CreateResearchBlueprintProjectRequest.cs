namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public sealed record CreateResearchBlueprintProjectRequest(
    string? Name,
    string? BlueprintId,
    string? BlueprintVersion);