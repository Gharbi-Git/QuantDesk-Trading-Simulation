
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Api.Research;

public sealed record ResearchBlueprintNodeResponse(
    string Path,
    string Kind,
    string Description)
{
    public static ResearchBlueprintNodeResponse FromDefinition(
        ResearchBlueprintNodeDefinition definition)
    {
        var kind = definition.Kind switch
        {
            WorkspaceNodeKind.File => "file",

            WorkspaceNodeKind.Folder => "folder",

            _ => throw new ArgumentOutOfRangeException(
                nameof(definition),
                "Unsupported blueprint node kind.")
        };

        return new ResearchBlueprintNodeResponse(
            definition.Path,
            kind,
            definition.Description);
    }
}

public sealed record ResearchBlueprintResponse(
    string Identifier,
    string Version,
    string DisplayName,
    string Description,
    string Complexity,
    IReadOnlyList<string> RecommendedApplications,
    IReadOnlyList<string> Methodology,
    IReadOnlyList<ResearchBlueprintNodeResponse> Nodes,
    string? SuggestedEntryPoint)
{
    public static ResearchBlueprintResponse FromDefinition(
        ResearchBlueprintDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var complexity = definition.Complexity switch
        {
            ResearchBlueprintComplexity.Unrestricted =>
                "unrestricted",

            ResearchBlueprintComplexity.Lightweight =>
                "lightweight",

            ResearchBlueprintComplexity.Intermediate =>
                "intermediate",

            ResearchBlueprintComplexity.Advanced =>
                "advanced",

            _ => throw new ArgumentOutOfRangeException(
                nameof(definition),
                "Unsupported blueprint complexity.")
        };

        return new ResearchBlueprintResponse(
            definition.Identifier,
            definition.Version,
            definition.DisplayName,
            definition.Description,
            complexity,
            definition.RecommendedApplications.ToArray(),
            definition.Methodology.ToArray(),
            definition.Nodes
                .Select(
                    ResearchBlueprintNodeResponse.FromDefinition)
                .ToArray(),
            definition.SuggestedEntryPoint);
    }
}

public sealed record ResearchBlueprintCatalogResponse(
    IReadOnlyList<ResearchBlueprintResponse> Items);
