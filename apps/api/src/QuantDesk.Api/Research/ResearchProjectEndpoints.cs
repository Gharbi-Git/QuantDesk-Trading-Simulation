
using Microsoft.AspNetCore.Antiforgery;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Api.Research;

public static class ResearchProjectEndpoints
{
    public static IEndpointRouteBuilder MapResearchProjectEndpoints(
        this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/research/projects")
            .RequireAuthorization("PlayerOnly");

        // Project metadata belongs to an authenticated
        // player and must not be stored by shared caches.

        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl =
                "no-store";

            return await next(context);
        });

        group.MapGet("", ListAsync);

        group.MapPost("", CreateAsync);

        group.MapGet("/{projectId:guid}", GetAsync);

        group.MapPatch("/{projectId:guid}", RenameAsync);

        group.MapDelete("/{projectId:guid}", DeleteAsync);

        return app;
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        IResearchProjectService service,
        int? offset,
        int? limit,
        CancellationToken ct)
    {
        if (!TryGetOwner(context, out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        var requestedOffset = offset ?? 0;

        var requestedLimit =
            limit ?? ResearchProjectPagination.DefaultLimit;

        if (!ResearchProjectPagination.IsValid(
                requestedOffset,
                requestedLimit))
        {
            return Error(
                StatusCodes.Status400BadRequest,
                "INVALID_PAGINATION",
                "Invalid project pagination parameters.");
        }

        var page = await service.ListOwnedAsync(
            ownerUserId,
            requestedOffset,
            requestedLimit,
            ct);

        var response = new ResearchProjectPageResponse(
            page.Items
                .Select(ResearchProjectResponse.FromSnapshot)
                .ToArray(),
            page.Offset,
            page.Limit,
            page.HasMore);

        return Results.Ok(response);
    }

    private static async Task<IResult> GetAsync(
        Guid projectId,
        HttpContext context,
        IResearchProjectService service,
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

        var project = await service.GetOwnedAsync(
            ownerUserId,
            projectId,
            ct);

        return project is null
            ? ProjectNotFound()
            : Results.Ok(
                ResearchProjectResponse.FromSnapshot(project));
    }

    private static async Task<IResult> CreateAsync(
        CreateResearchProjectBody? body,
        HttpContext context,
        IAntiforgery antiforgery,
        IResearchBlueprintProjectCreationService service,
        CancellationToken ct)
    {
        if (!TryGetOwner(context, out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (!await ResearchRequestSecurity.HasValidCsrfTokenAsync(
    context,
    antiforgery))
        {
            return InvalidCsrf();
        }

        if (body is null)
        {
            return Error(
                StatusCodes.Status400BadRequest,
                "INVALID_INPUT",
                "A research project creation body is required.");
        }

        // Blueprint selection and version validation
        // are owned by the application creation service.
        //
        // The service atomically persists the project,
        // initial source archive and workspace revision.

        var request =
            new CreateResearchBlueprintProjectRequest(
                body.Name,
                body.Template,
                body.BlueprintVersion);

        var result = await service.CreateOwnedAsync(
            ownerUserId,
            request,
            ct);

        if (!result.IsSuccess)
        {
            return CommandFailure(result);
        }

        var response =
            ResearchProjectResponse.FromSnapshot(
                result.Project!);

        return Results.Created(
            $"/api/research/projects/{response.Id:D}",
            response);
    }

    private static async Task<IResult> RenameAsync(
        Guid projectId,
        RenameResearchProjectBody? body,
        HttpContext context,
        IAntiforgery antiforgery,
        IResearchProjectService service,
        CancellationToken ct)
    {
        if (!TryGetOwner(context, out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (!await ResearchRequestSecurity.HasValidCsrfTokenAsync(
    context,
    antiforgery))
        {
            return InvalidCsrf();
        }

        if (projectId == Guid.Empty)
        {
            return ProjectNotFound();
        }

        if (body is null ||
            string.IsNullOrWhiteSpace(body.Name) ||
            body.ExpectedVersion is null ||
            body.ExpectedVersion.Value < 0)
        {
            return Error(
                StatusCodes.Status400BadRequest,
                "INVALID_INPUT",
                "A valid name and expected version are required.");
        }

        var request = new RenameResearchProjectRequest(
            body.Name,
            body.ExpectedVersion.Value);

        var result = await service.RenameOwnedAsync(
            ownerUserId,
            projectId,
            request,
            ct);

        if (!result.IsSuccess)
        {
            return CommandFailure(result);
        }

        return Results.Ok(
            ResearchProjectResponse.FromSnapshot(
                result.Project!));
    }

    private static async Task<IResult> DeleteAsync(
        Guid projectId,
        long? expectedVersion,
        HttpContext context,
        IAntiforgery antiforgery,
        IResearchProjectService service,
        CancellationToken ct)
    {
        if (!TryGetOwner(context, out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (!await ResearchRequestSecurity.HasValidCsrfTokenAsync(
    context,
    antiforgery))
        {
            return InvalidCsrf();
        }

        if (projectId == Guid.Empty)
        {
            return ProjectNotFound();
        }

        if (expectedVersion is null ||
            expectedVersion.Value < 0)
        {
            return Error(
                StatusCodes.Status400BadRequest,
                "INVALID_INPUT",
                "An expected project version is required.");
        }

        var request = new DeleteResearchProjectRequest(
            expectedVersion.Value);

        var result = await service.DeleteOwnedAsync(
            ownerUserId,
            projectId,
            request,
            ct);

        if (!result.IsSuccess)
        {
            return CommandFailure(result);
        }

        return Results.NoContent();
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

    private static IResult CommandFailure(
        ResearchProjectCommandResult result)
    {
        return result.Status switch
        {
            ResearchProjectCommandStatus.InvalidInput =>
                Error(
                    StatusCodes.Status400BadRequest,
                    "INVALID_INPUT",
                    "The research project request is invalid."),

            ResearchProjectCommandStatus.NotFound =>
                ProjectNotFound(),

            ResearchProjectCommandStatus.NameConflict =>
                Error(
                    StatusCodes.Status409Conflict,
                    "PROJECT_NAME_CONFLICT",
                    "An active project with this name already exists."),

            ResearchProjectCommandStatus.VersionConflict =>
                Error(
                    StatusCodes.Status409Conflict,
                    "PROJECT_VERSION_CONFLICT",
                    "The project has changed. Reload it before retrying."),

            _ => throw new InvalidOperationException(
                "Unexpected research project command status.")
        };
    }

    private static IResult ProjectNotFound()
    {
        return Error(
            StatusCodes.Status404NotFound,
            "PROJECT_NOT_FOUND",
            "The research project was not found.");
    }

    private static IResult InvalidCsrf()
    {
        return Error(
            StatusCodes.Status400BadRequest,
            "INVALID_CSRF_TOKEN",
            "Invalid or missing CSRF token.");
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
