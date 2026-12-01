
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Api.Research;

public static class ResearchDatasetAttachmentEndpoints
{
    private const int MaximumRequestBodyBytes =
    ResearchRequestLimits.DatasetAttachmentBytes;

    public static IEndpointRouteBuilder
        MapResearchDatasetAttachmentEndpoints(
            this IEndpointRouteBuilder app)
    {
        var group =
            app.MapGroup(
                    "/api/research/projects/{projectId:guid}/dataset-attachments")
                .RequireAuthorization("PlayerOnly");

        group.AddEndpointFilter(
            async (context, next) =>
            {
                context.HttpContext.Response.Headers
                    .CacheControl = "no-store";

                return await next(context);
            });

        group.MapGet("", ListAsync);

        group.MapGet(
            "/{attachmentId:guid}",
            GetAsync);

        group.MapPost("", CreateAsync);

        group.MapDelete(
            "/{attachmentId:guid}",
            DeleteAsync);

        return app;
    }

    // ---------------------------------------------------
    // List dataset attachments
    // ---------------------------------------------------

    private static async Task<IResult> ListAsync(
        Guid projectId,
        HttpContext context,

        [FromServices]
        IResearchDatasetAttachmentService service,

        CancellationToken cancellationToken)
    {
        if (!TryGetOwner(
                context,
                out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (projectId == Guid.Empty)
        {
            return ProjectNotFound();
        }

        var result =
            await service.ListOwnedAsync(
                ownerUserId,
                projectId,
                cancellationToken);

        if (result is null)
        {
            return ProjectNotFound();
        }

        return Results.Ok(
            ResearchDatasetAttachmentListResponse
                .FromList(result));
    }

    // ---------------------------------------------------
    // Retrieve one attachment
    // ---------------------------------------------------

    private static async Task<IResult> GetAsync(
        Guid projectId,
        Guid attachmentId,
        HttpContext context,

        [FromServices]
        IResearchDatasetAttachmentService service,

        CancellationToken cancellationToken)
    {
        if (!TryGetOwner(
                context,
                out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (projectId == Guid.Empty ||
            attachmentId == Guid.Empty)
        {
            return AttachmentNotFound();
        }

        var result =
            await service.GetOwnedAsync(
                ownerUserId,
                projectId,
                attachmentId,
                cancellationToken);

        if (result is null)
        {
            // Detail reads do not reveal whether
            // an inaccessible parent project exists.

            return AttachmentNotFound();
        }

        return Results.Ok(
            ResearchDatasetAttachmentResponse
                .FromSnapshot(result));
    }

    // ---------------------------------------------------
    // Attach an authorized dataset
    // ---------------------------------------------------

    private static async Task<IResult> CreateAsync(
        Guid projectId,
        HttpContext context,

        [FromServices]
        IAntiforgery antiforgery,

        [FromServices]
        IResearchDatasetAttachmentService service,

        CancellationToken cancellationToken)
    {
        if (!TryGetOwner(
                context,
                out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (!context.Request.HasJsonContentType())
        {
            return Error(
                StatusCodes.Status415UnsupportedMediaType,
                "UNSUPPORTED_CONTENT_TYPE",
                "The request must use a JSON content type.");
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

        var payload =
            await ReadBodyAsync(
                context,
                cancellationToken);

        if (payload.Error is not null)
        {
            return payload.Error;
        }

        if (!ResearchDatasetAttachmentRequestMapper
                .TryMap(
                    payload.Body,
                    out var request))
        {
            return InvalidInput();
        }

        var result =
            await service.CreateOwnedAsync(
                ownerUserId,
                projectId,
                request,
                cancellationToken);

        if (!result.IsSuccess)
        {
            return CommandFailure(result.Status);
        }

        var attachment =
            ResearchDatasetAttachmentResponse
                .FromSnapshot(result.Attachment!);

        var location =
            $"/api/research/projects/{projectId:D}"
            + $"/dataset-attachments/{attachment.Id:D}";

        return Results.Created(
            location,
            attachment);
    }

    // ---------------------------------------------------
    // Remove an attachment reference
    // ---------------------------------------------------

    private static async Task<IResult> DeleteAsync(
        Guid projectId,
        Guid attachmentId,
        HttpContext context,

        [FromServices]
        IAntiforgery antiforgery,

        [FromServices]
        IResearchDatasetAttachmentService service,

        CancellationToken cancellationToken)
    {
        if (!TryGetOwner(
                context,
                out var ownerUserId))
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

        if (attachmentId == Guid.Empty)
        {
            return AttachmentNotFound();
        }

        // Attachments are immutable.
        //
        // No expectedVersion or expectedRevisionId
        // is required for deletion.

        var result =
            await service.DeleteOwnedAsync(
                ownerUserId,
                projectId,
                attachmentId,
                cancellationToken);

        if (!result.IsSuccess)
        {
            return CommandFailure(result.Status);
        }

        return Results.NoContent();
    }

    // ---------------------------------------------------
    // Authenticated owner resolution
    // ---------------------------------------------------

    private static bool TryGetOwner(
        HttpContext context,
        out Guid ownerUserId)
    {
        ownerUserId = Guid.Empty;

        return context.User.Identity?.IsAuthenticated == true

            && Guid.TryParse(
                context.User
                    .FindFirst("quantdesk_user_id")?.Value,

                out ownerUserId)

            && ownerUserId != Guid.Empty;
    }

    // ---------------------------------------------------
    // Bounded HTTP request body reading
    // ---------------------------------------------------

    private static Task<(
    CreateResearchDatasetAttachmentBody? Body,
    IResult? Error)>
    ReadBodyAsync(
        HttpContext context,
        CancellationToken cancellationToken)
{
    return ResearchJsonRequestReader
        .ReadAsync<CreateResearchDatasetAttachmentBody>(
            context,
            MaximumRequestBodyBytes,
            ResearchDatasetAttachmentRequestMapper
                .DeserializeCreate,
            InvalidInput,
            RequestTooLarge,
            cancellationToken);
}

    // ---------------------------------------------------
    // Application result translation
    // ---------------------------------------------------

    private static IResult CommandFailure(
        ResearchDatasetAttachmentCommandStatus status)
    {
        return status switch
        {
            ResearchDatasetAttachmentCommandStatus
                .InvalidInput =>
                    InvalidInput(),

            ResearchDatasetAttachmentCommandStatus
                .ProjectNotFound =>
                    ProjectNotFound(),

            ResearchDatasetAttachmentCommandStatus
                .AttachmentNotFound =>
                    AttachmentNotFound(),

            ResearchDatasetAttachmentCommandStatus
                .DatasetUnavailable =>
                    Error(
                        StatusCodes.Status404NotFound,
                        "DATASET_UNAVAILABLE",
                        "The requested dataset version or format is unavailable."),

            ResearchDatasetAttachmentCommandStatus
                .AliasConflict =>
                    Error(
                        StatusCodes.Status409Conflict,
                        "DATASET_ATTACHMENT_ALIAS_CONFLICT",
                        "A dataset attachment with this alias already exists."),

            ResearchDatasetAttachmentCommandStatus
                .LimitExceeded =>
                    Error(
                        StatusCodes.Status409Conflict,
                        "DATASET_ATTACHMENT_LIMIT_EXCEEDED",
                        "The project has reached its dataset attachment limit."),

            _ => throw new InvalidOperationException(
                $"Unexpected dataset attachment command status: {status}.")
        };
    }

    // ---------------------------------------------------
    // Standardized research API errors
    // ---------------------------------------------------

    private static IResult InvalidInput()
    {
        return Error(
            StatusCodes.Status400BadRequest,
            "INVALID_DATASET_ATTACHMENT",
            "The dataset attachment request is invalid.");
    }

    private static IResult InvalidCsrf()
    {
        return Error(
            StatusCodes.Status400BadRequest,
            "INVALID_CSRF_TOKEN",
            "The CSRF token is missing or invalid.");
    }

    private static IResult ProjectNotFound()
    {
        return Error(
            StatusCodes.Status404NotFound,
            "PROJECT_NOT_FOUND",
            "The research project was not found.");
    }

    private static IResult AttachmentNotFound()
    {
        return Error(
            StatusCodes.Status404NotFound,
            "DATASET_ATTACHMENT_NOT_FOUND",
            "The dataset attachment was not found.");
    }

    private static IResult RequestTooLarge()
    {
        return Error(
            StatusCodes.Status413PayloadTooLarge,
            "DATASET_ATTACHMENT_REQUEST_TOO_LARGE",
            "The dataset attachment request exceeds the permitted size.");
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
