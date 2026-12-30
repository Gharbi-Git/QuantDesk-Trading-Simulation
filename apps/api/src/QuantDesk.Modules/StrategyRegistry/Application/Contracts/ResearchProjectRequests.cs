using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Contracts;

public sealed record CreateResearchProjectRequest(
    string Name,
    ResearchProjectTemplate Template);

public sealed record RenameResearchProjectRequest(
    string Name,
    long ExpectedVersion);

public sealed record DeleteResearchProjectRequest(
    long ExpectedVersion);

public sealed record ResearchProjectPage(
    IReadOnlyList<ResearchProjectSnapshot> Items,
    int Offset,
    int Limit,
    bool HasMore);

public static class ResearchProjectPagination
{
    public const int DefaultLimit = 50;

    public const int MaximumLimit = 100;

    public static bool IsValid(
        int offset,
        int limit)
    {
        return offset >= 0
            && limit >= 1
            && limit <= MaximumLimit;
    }
}