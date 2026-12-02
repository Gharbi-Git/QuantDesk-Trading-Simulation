using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

/// <summary>
/// Application-level research project read model.
/// Does not expose internal ownership information,
/// source archive content or normalized names.
/// </summary>
public sealed record ResearchProjectSnapshot(
    Guid Id,
    string Name,
    ResearchProjectTemplate Template,
    Guid? CurrentRevisionId,
    long CurrentRevisionNumber,
    long Version,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? DeletedAtUtc,
    string? BlueprintVersion = null)
{
    public static ResearchProjectSnapshot FromProject(
        ResearchProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        return new ResearchProjectSnapshot(
            project.Id,
            project.Name,
            project.Template,
            project.CurrentRevisionId,
            project.CurrentRevisionNumber,
            project.Version,
            project.CreatedAtUtc,
            project.UpdatedAtUtc,
            project.DeletedAtUtc,
            project.BlueprintVersion);
    }
}