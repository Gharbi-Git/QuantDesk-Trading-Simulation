
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Api.Research;

public static class ResearchBlueprintEndpoints
{
    public static IEndpointRouteBuilder MapResearchBlueprintEndpoints(
        this IEndpointRouteBuilder app)
    {
        var group = app
            .MapGroup("/api/research/blueprints")
            .RequireAuthorization("PlayerOnly");

        group.AddEndpointFilter(
            async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl =
                    "no-store";

                return await next(context);
            });

        group.MapGet("", ListAsync);

        group.MapGet("/{blueprintId}", GetAsync);

        return app;
    }

    private static IResult ListAsync(
        HttpContext context,
        IResearchBlueprintCatalog catalog)
    {
        if (!HasValidPlayerIdentity(context))
        {
            return Results.Unauthorized();
        }

        var definitions =
            catalog.ListActive();

        var response =
            new ResearchBlueprintCatalogResponse(
                definitions
                    .Select(
                        ResearchBlueprintResponse.FromDefinition)
                    .ToArray());

        return Results.Ok(response);
    }

    private static IResult GetAsync(
        string blueprintId,
        HttpContext context,
        IResearchBlueprintCatalog catalog)
    {
        if (!HasValidPlayerIdentity(context))
        {
            return Results.Unauthorized();
        }

        ResearchBlueprintDefinition? definition;

        if (context.Request.Query.TryGetValue(
                "version",
                out var versions))
        {
            // Explicit version requests must contain
            // exactly one nonempty version value.

            if (versions.Count != 1 ||
                string.IsNullOrWhiteSpace(versions[0]))
            {
                return Error(
                    StatusCodes.Status400BadRequest,
                    "INVALID_BLUEPRINT_VERSION",
                    "Exactly one nonempty blueprint version is required.");
            }

            definition = catalog.Find(
                blueprintId,
                versions[0]);
        }
        else
        {
            // Without an explicit version, resolve
            // the currently active blueprint definition.
            //
            // Do not compare version strings to infer
            // which version is newer.

            definition = catalog
                .ListActive()
                .FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.Identifier,
                        blueprintId,
                        StringComparison.Ordinal));
        }

        if (definition is null)
        {
            return Error(
                StatusCodes.Status404NotFound,
                "BLUEPRINT_NOT_FOUND",
                "The requested research blueprint was not found.");
        }

        return Results.Ok(
            ResearchBlueprintResponse.FromDefinition(
                definition));
    }

    private static bool HasValidPlayerIdentity(
        HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        var claim = context.User
            .FindFirst("quantdesk_user_id")
            ?.Value;

        return Guid.TryParse(
                   claim,
                   out var ownerUserId)
               && ownerUserId != Guid.Empty;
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
