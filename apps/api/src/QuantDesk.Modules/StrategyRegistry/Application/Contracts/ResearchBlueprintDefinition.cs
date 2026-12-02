
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public enum ResearchBlueprintComplexity
{
    Unrestricted = 1,
    Lightweight = 2,
    Intermediate = 3,
    Advanced = 4
}

public sealed record ResearchBlueprintNodeDefinition(
    string Path,
    WorkspaceNodeKind Kind,
    string Description);

public sealed class ResearchBlueprintDefinition
{
    public ResearchBlueprintSelection Selection { get; }

    public string Identifier => Selection.Identifier;

    public string Version => Selection.Version;

    public string DisplayName { get; }

    public string Description { get; }

    public ResearchBlueprintComplexity Complexity { get; }

    public IReadOnlyList<string> RecommendedApplications { get; }

    public IReadOnlyList<string> Methodology { get; }

    public IReadOnlyList<ResearchBlueprintNodeDefinition> Nodes { get; }

    public string? SuggestedEntryPoint { get; }

    internal ResearchBlueprintDefinition(
        ResearchBlueprintSelection selection,
        string displayName,
        string description,
        ResearchBlueprintComplexity complexity,
        IEnumerable<string> recommendedApplications,
        IEnumerable<string> methodology,
        IEnumerable<ResearchBlueprintNodeDefinition> nodes,
        string? suggestedEntryPoint)
    {
        ArgumentNullException.ThrowIfNull(selection);

        Selection = selection;
        DisplayName = displayName;
        Description = description;
        Complexity = complexity;

        RecommendedApplications =
            Array.AsReadOnly(
                recommendedApplications.ToArray());

        Methodology =
            Array.AsReadOnly(
                methodology.ToArray());

        Nodes =
            Array.AsReadOnly(
                nodes.ToArray());

        SuggestedEntryPoint = suggestedEntryPoint;
    }
}
