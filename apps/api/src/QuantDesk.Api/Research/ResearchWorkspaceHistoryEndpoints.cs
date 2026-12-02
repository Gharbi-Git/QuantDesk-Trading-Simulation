
using System.Globalization;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Api.Research;

public static class ResearchWorkspaceHistoryEndpoints
{
    public static IEndpointRouteBuilder
        MapResearchWorkspaceHistoryEndpoints(
            this IEndpointRouteBuilder app)
    {
        var group = app
            .MapGroup(
                "/api/research/projects/{projectId:guid}/revisions")
            .RequireAuthorization("PlayerOnly");

        group.AddEndpointFilter(
            async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl =
                    "no-store";

                return await next(context);
            });

        group.MapGet("", ListAsync);

        group.MapGet("/{revisionId:guid}", GetAsync);

        return app;
    }

    private static async Task<IResult> ListAsync(
        Guid projectId,
        HttpContext context,
        IResearchWorkspaceHistoryService service,
        CancellationToken ct)
    {
        if (!TryGetOwner(context, out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (projectId == Guid.Empty)
        {
            return ProjectNotFound();
        }

        if (!TryReadPagination(
                context.Request.Query,
                out var beforeRevisionNumber,
                out var limit))
        {
            return Error(
                StatusCodes.Status400BadRequest,
                "INVALID_PAGINATION",
                "Invalid workspace revision pagination parameters.");
        }

        var history =
            await service.ListOwnedAsync(
                ownerUserId,
                projectId,
                beforeRevisionNumber,
                limit,
                ct);

        if (history is null)
        {
            return ProjectNotFound();
        }

        return Results.Ok(
            ResearchWorkspaceHistoryResponse.FromPage(
                history));
    }

    private static async Task<IResult> GetAsync(
        Guid projectId,
        Guid revisionId,
        HttpContext context,
        IResearchWorkspaceHistoryService service,
        CancellationToken ct)
    {
        if (!TryGetOwner(context, out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (projectId == Guid.Empty ||
            revisionId == Guid.Empty)
        {
            return RevisionNotFound();
        }

        var historical =
            await service.LoadRevisionOwnedAsync(
                ownerUserId,
                projectId,
                revisionId,
                ct);

        if (historical is null)
        {
            return RevisionNotFound();
        }

        return Results.Ok(
            HistoricalResearchWorkspaceResponse
                .FromSnapshot(historical));
    }

    private static bool TryReadPagination(
        IQueryCollection query,
        out long? beforeRevisionNumber,
        out int limit)
    {
        beforeRevisionNumber = null;

        limit =
            ResearchWorkspaceHistoryPagination.DefaultLimit;

        if (query.TryGetValue(
                "limit",
                out var limitValues))
        {
            if (limitValues.Count != 1 ||
                !int.TryParse(
                    limitValues[0],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out limit))
            {
                return false;
            }
        }

        if (query.TryGetValue(
                "beforeRevisionNumber",
                out var cursorValues))
        {
            if (cursorValues.Count != 1 ||
                !long.TryParse(
                    cursorValues[0],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var cursor))
            {
                return false;
            }

            beforeRevisionNumber = cursor;
        }

        return ResearchWorkspaceHistoryPagination.IsValid(
            beforeRevisionNumber,
            limit);
    }

    private static bool TryGetOwner(
        HttpContext context,
        out Guid ownerUserId)
    {
        ownerUserId = Guid.Empty;

        if (context.User.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        var claim = context.User
            .FindFirst("quantdesk_user_id")
            ?.Value;

        return Guid.TryParse(
                   claim,
                   out ownerUserId)
               && ownerUserId != Guid.Empty;
    }

    private static IResult ProjectNotFound()
    {
        return Error(
            StatusCodes.Status404NotFound,
            "PROJECT_NOT_FOUND",
            "The research project was not found.");
    }

    private static IResult RevisionNotFound()
    {
        return Error(
            StatusCodes.Status404NotFound,
            "WORKSPACE_REVISION_NOT_FOUND",
            "The requested workspace revision was not found.");
    }

    private static IResult Error(
        int statusCode,
        string code,
        string message)
    {
        return Results.Json(
            new ResearchProjectErrorResponse(
                code,
                message),
            statusCode: statusCode);
    }
}
