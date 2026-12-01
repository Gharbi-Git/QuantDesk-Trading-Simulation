using System.Text.Json.Serialization;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Api.Research;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateResearchProjectBody(
    string? Name,
    string? Template,
    string? BlueprintVersion = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RenameResearchProjectBody(
    string? Name,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)]
    long? ExpectedVersion);


public sealed record ResearchProjectResponse(
    Guid Id,
    string Name,
    string Template,
    Guid? CurrentRevisionId,
    long CurrentRevisionNumber,
    long Version,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string? BlueprintVersion = null)
{
    public static ResearchProjectResponse FromSnapshot(
        ResearchProjectSnapshot snapshot)
    {
        return new ResearchProjectResponse(
            snapshot.Id,
            snapshot.Name,
            ResearchProjectTemplateWire.ToWire(
                snapshot.Template),
            snapshot.CurrentRevisionId,
            snapshot.CurrentRevisionNumber,
            snapshot.Version,
            snapshot.CreatedAtUtc,
            snapshot.UpdatedAtUtc,
            snapshot.BlueprintVersion);
    }
}


public sealed record ResearchProjectPageResponse(
    IReadOnlyList<ResearchProjectResponse> Items,
    int Offset,
    int Limit,
    bool HasMore);

public sealed record ResearchProjectErrorResponse(
    string Code,
    string Error);

public static class ResearchProjectTemplateWire
{
    public static string ToWire(
        ResearchProjectTemplate template)
    {
        return ResearchBlueprintRules.GetIdentifier(
            template);
    }

    public static bool TryParse(
        string? value,
        out ResearchProjectTemplate template)
    {
        return ResearchBlueprintRules
            .TryParseSelectableIdentifier(
                value,
                out template);
    }
}