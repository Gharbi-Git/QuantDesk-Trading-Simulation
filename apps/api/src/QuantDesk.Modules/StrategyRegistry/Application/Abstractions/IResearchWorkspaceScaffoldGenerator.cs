using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

public interface IResearchWorkspaceScaffoldGenerator
{
    WorkspaceSnapshot Generate(
        ResearchBlueprintSelection selection);
}