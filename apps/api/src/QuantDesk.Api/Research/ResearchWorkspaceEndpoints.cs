
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Api.Research;

public static class ResearchWorkspaceEndpoints
{
    private const int MaxSaveRequestBytes =
        64 * 1024 * 1024;

    private const int ReadBufferBytes =
        64 * 1024;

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

        if (context.Request.ContentLength
            is > MaxSaveRequestBytes)
        {
            return RequestTooLarge();
        }

        // Configure a request-specific server limit
        // before reading the JSON body.

        var sizeFeature =
            context.Features.Get<
                IHttpMaxRequestBodySizeFeature>();

        if (sizeFeature is { IsReadOnly: false })
        {
            sizeFeature.MaxRequestBodySize =
                MaxSaveRequestBytes;
        }

        SaveResearchWorkspaceBody? body;

        try
        {
            // Independently enforce the HTTP payload
            // limit even when the hosting server does
            // not provide a request-size feature.

            using var payload =
                new MemoryStream();

            var buffer =
                new byte[ReadBufferBytes];

            while (true)
            {
                var bytesRead =
                    await context.Request.Body.ReadAsync(
                        buffer.AsMemory(),
                        ct);

                if (bytesRead == 0)
                {
                    break;
                }

                if (payload.Length + bytesRead >
                    MaxSaveRequestBytes)
                {
                    return RequestTooLarge();
                }

                await payload.WriteAsync(
                    buffer.AsMemory(0, bytesRead),
                    ct);
            }

            body =
                ResearchWorkspaceSaveRequestMapper
                    .Deserialize(
                        payload.GetBuffer()
                            .AsSpan(
                                0,
                                checked((int)payload.Length)));
        }
        catch (JsonException)
        {
            return InvalidWorkspace();
        }
        catch (BadHttpRequestException exception)
            when (exception.StatusCode ==
                  StatusCodes.Status413PayloadTooLarge)
        {
            return RequestTooLarge();
        }

        if (!ResearchWorkspaceSaveRequestMapper.TryMap(
                body,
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
