using System.Text.Json.Serialization;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Api.Research;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateResearchProjectBody(
    string? Name,
    string? Template);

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
    DateTime UpdatedAtUtc)
{
    public static ResearchProjectResponse FromSnapshot(
        ResearchProjectSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return new ResearchProjectResponse(
            snapshot.Id,
            snapshot.Name,
            ResearchProjectTemplateWire.ToWire(
                snapshot.Template),
            snapshot.CurrentRevisionId,
            snapshot.CurrentRevisionNumber,
            snapshot.Version,
            snapshot.CreatedAtUtc,
            snapshot.UpdatedAtUtc);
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
    public static bool TryParse(
        string? value,
        out ResearchProjectTemplate template)
    {
        switch (value)
        {
            case "blank":
                template = ResearchProjectTemplate.Blank;
                return true;

            case "momentum":
                template = ResearchProjectTemplate.Momentum;
                return true;

            case "options":
                template = ResearchProjectTemplate.Options;
                return true;

            default:
                template = default;
                return false;
        }
    }

    public static string ToWire(
        ResearchProjectTemplate template)
    {
        return template switch
        {
            ResearchProjectTemplate.Blank => "blank",

            ResearchProjectTemplate.Momentum => "momentum",

            ResearchProjectTemplate.Options => "options",

            _ => throw new ArgumentOutOfRangeException(
                nameof(template))
        };
    }
}