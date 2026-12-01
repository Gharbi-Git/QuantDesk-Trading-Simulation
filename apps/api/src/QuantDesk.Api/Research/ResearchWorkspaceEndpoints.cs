
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

namespace QuantDesk.Api.Research;

public static class ResearchWorkspaceEndpoints
{
    public static IEndpointRouteBuilder MapResearchWorkspaceEndpoints(
        this IEndpointRouteBuilder app)
    {
        var group = app
            .MapGroup(
                "/api/research/projects/{projectId:guid}/workspace")
            .RequireAuthorization("PlayerOnly");

        group.AddEndpointFilter(
            async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl =
                    "no-store";

                return await next(context);
            });

        group.MapGet("", LoadAsync);

        return app;
    }

    private static async Task<IResult> LoadAsync(
        Guid projectId,
        HttpContext context,
        IResearchWorkspaceService service,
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

        var workspace =
            await service.LoadOwnedAsync(
                ownerUserId,
                projectId,
                ct);

        if (workspace is null)
        {
            return ProjectNotFound();
        }

        return Results.Ok(
            ResearchWorkspaceResponse.FromSnapshot(
                workspace));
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
