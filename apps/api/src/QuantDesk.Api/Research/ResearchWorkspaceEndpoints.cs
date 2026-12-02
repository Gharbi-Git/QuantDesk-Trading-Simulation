
using Microsoft.AspNetCore.Antiforgery;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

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

        group.MapPut("", SaveAsync);

        return app;
    }

    // ---------------------------------------------------
    // Load the current workspace
    // ---------------------------------------------------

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

    // ---------------------------------------------------
    // Save a new immutable workspace revision
    // ---------------------------------------------------

    private static async Task<IResult> SaveAsync(
        Guid projectId,
        HttpContext context,
        IAntiforgery antiforgery,
        IResearchWorkspaceService service,
        CancellationToken ct)
    {
        if (!TryGetOwner(context, out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (!context.Request.HasJsonContentType())
        {
            return Error(
                StatusCodes.Status415UnsupportedMediaType,
                "UNSUPPORTED_CONTENT_TYPE",
                "A JSON workspace request is required.");
        }

        if (!await ResearchRequestSecurity.HasValidCsrfTokenAsync(
                context,
                antiforgery))
        {
            return Error(
                StatusCodes.Status400BadRequest,
                "INVALID_CSRF_TOKEN",
                "Invalid or missing CSRF token.");
        }

        if (projectId == Guid.Empty)
        {
            return ProjectNotFound();
        }

        // Use the shared bounded UTF-8 JSON reader.
        //
        // The reader preserves stricter server limits
        // and independently bounds the received body.

        var payload =
            await ResearchJsonRequestReader
                .ReadAsync<SaveResearchWorkspaceBody>(
                    context,
                    ResearchRequestLimits.WorkspaceBytes,
                    ResearchWorkspaceSaveRequestMapper.Deserialize,
                    InvalidWorkspace,
                    RequestTooLarge,
                    ct);

        if (payload.Error is not null)
        {
            return payload.Error;
        }

        if (!ResearchWorkspaceSaveRequestMapper.TryMap(
                payload.Body,
                out var request))
        {
            return InvalidWorkspace();
        }

        var result =
            await service.SaveOwnedAsync(
                ownerUserId,
                projectId,
                request!,
                ct);

        if (!result.IsSuccess)
        {
            return SaveFailure(result);
        }

        return Results.Ok(
            ResearchWorkspaceSaveResponse.FromReceipt(
                result.Receipt!));
    }

    // ---------------------------------------------------
    // Application status translation
    // ---------------------------------------------------

    private static IResult SaveFailure(
        ResearchWorkspaceSaveResult result)
    {
        return result.Status switch
        {
            ResearchWorkspaceSaveStatus.InvalidInput =>
                InvalidWorkspace(),

            ResearchWorkspaceSaveStatus.NotFound =>
                ProjectNotFound(),

            ResearchWorkspaceSaveStatus.RevisionConflict =>
                Error(
                    StatusCodes.Status409Conflict,
                    "WORKSPACE_REVISION_CONFLICT",
                    "The workspace has changed. Reload it before saving."),

            ResearchWorkspaceSaveStatus.VersionConflict =>
                Error(
                    StatusCodes.Status409Conflict,
                    "PROJECT_VERSION_CONFLICT",
                    "The project changed during the save operation."),

            ResearchWorkspaceSaveStatus.ArchiveLimitExceeded =>
                Error(
                    StatusCodes.Status413PayloadTooLarge,
                    "WORKSPACE_ARCHIVE_LIMIT_EXCEEDED",
                    "The workspace exceeds the permitted archive limits."),

            _ => throw new InvalidOperationException(
                "Unexpected workspace save result.")
        };
    }

    // ---------------------------------------------------
    // Authenticated owner resolution
    // ---------------------------------------------------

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

    // ---------------------------------------------------
    // Standardized HTTP errors
    // ---------------------------------------------------

    private static IResult InvalidWorkspace()
    {
        return Error(
            StatusCodes.Status400BadRequest,
            "INVALID_WORKSPACE",
            "The workspace save request is invalid.");
    }

    private static IResult RequestTooLarge()
    {
        return Error(
            StatusCodes.Status413PayloadTooLarge,
            "WORKSPACE_REQUEST_TOO_LARGE",
            "The workspace request exceeds the HTTP payload limit.");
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
