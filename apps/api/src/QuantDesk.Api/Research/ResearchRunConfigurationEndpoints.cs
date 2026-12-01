
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;

namespace QuantDesk.Api.Research;

public static class ResearchRunConfigurationEndpoints
{
    private const int MaximumRequestBodyBytes =
        256 * 1024;

    public static IEndpointRouteBuilder
        MapResearchRunConfigurationEndpoints(
            this IEndpointRouteBuilder app)
    {
        var group =
            app.MapGroup(
                    "/api/research/projects/{projectId:guid}/run-configurations")
                .RequireAuthorization("PlayerOnly");

        // Configuration metadata and execution parameters
        // must not be cached by browsers or intermediaries.

        group.AddEndpointFilter(
            async (context, next) =>
            {
                context.HttpContext.Response.Headers
                    .CacheControl = "no-store";

                return await next(context);
            });

        group.MapGet("", ListAsync);

        group.MapGet(
            "/{configurationId:guid}",
            GetAsync);

        group.MapPost("", CreateAsync);

        group.MapPut(
            "/{configurationId:guid}",
            UpdateAsync);

        group.MapDelete(
            "/{configurationId:guid}",
            DeleteAsync);

        return app;
    }

    // ---------------------------------------------------
    // List configurations
    // ---------------------------------------------------

    private static async Task<IResult> ListAsync(
        Guid projectId,
        HttpContext context,

        [FromServices]
        IResearchRunConfigurationService service,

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
            ResearchRunConfigurationListResponse
                .FromList(result));
    }

    // ---------------------------------------------------
    // Retrieve a specific configuration
    // ---------------------------------------------------

    private static async Task<IResult> GetAsync(
        Guid projectId,
        Guid configurationId,
        HttpContext context,

        [FromServices]
        IResearchRunConfigurationService service,

        CancellationToken cancellationToken)
    {
        if (!TryGetOwner(
                context,
                out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        if (projectId == Guid.Empty ||
            configurationId == Guid.Empty)
        {
            return ConfigurationNotFound();
        }

        var result =
            await service.GetOwnedAsync(
                ownerUserId,
                projectId,
                configurationId,
                cancellationToken);

        if (result is null)
        {
            // Do not reveal whether an inaccessible
            // configuration or its parent project exists.

            return ConfigurationNotFound();
        }

        return Results.Ok(
            ResearchRunConfigurationViewResponse
                .FromView(result));
    }

    // ---------------------------------------------------
    // Create configuration
    // ---------------------------------------------------

    private static async Task<IResult> CreateAsync(
        Guid projectId,
        HttpContext context,

        [FromServices]
        IAntiforgery antiforgery,

        [FromServices]
        IResearchRunConfigurationService service,

        CancellationToken cancellationToken)
    {
        if (!TryGetOwner(
                context,
                out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        var validationError =
            await ValidateJsonMutationAsync(
                context,
                antiforgery);

        if (validationError is not null)
        {
            return validationError;
        }

        if (projectId == Guid.Empty)
        {
            return ProjectNotFound();
        }

        var payload =
            await ReadBodyAsync(
                context,

                bytes =>
                    ResearchRunConfigurationRequestMapper
                        .DeserializeCreate(bytes),

                cancellationToken);

        if (payload.Error is not null)
        {
            return payload.Error;
        }

        if (!ResearchRunConfigurationRequestMapper.TryMap(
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

        var configuration =
            ResearchRunConfigurationResponse.FromSnapshot(
                result.Configuration!);

        var location =
            $"/api/research/projects/{projectId:D}"
            + $"/run-configurations/{configuration.Id:D}";

        return Results.Created(
            location,
            configuration);
    }

    // ---------------------------------------------------
    // Update configuration
    // ---------------------------------------------------

    private static async Task<IResult> UpdateAsync(
        Guid projectId,
        Guid configurationId,
        HttpContext context,

        [FromServices]
        IAntiforgery antiforgery,

        [FromServices]
        IResearchRunConfigurationService service,

        CancellationToken cancellationToken)
    {
        if (!TryGetOwner(
                context,
                out var ownerUserId))
        {
            return Results.Unauthorized();
        }

        var validationError =
            await ValidateJsonMutationAsync(
                context,
                antiforgery);

        if (validationError is not null)
        {
            return validationError;
        }

        if (projectId == Guid.Empty)
        {
            return ProjectNotFound();
        }

        if (configurationId == Guid.Empty)
        {
            return ConfigurationNotFound();
        }

        var payload =
            await ReadBodyAsync(
                context,

                bytes =>
                    ResearchRunConfigurationRequestMapper
                        .DeserializeUpdate(bytes),

                cancellationToken);

        if (payload.Error is not null)
        {
            return payload.Error;
        }

        if (!ResearchRunConfigurationRequestMapper.TryMap(
                payload.Body,
                out var request))
        {
            return InvalidInput();
        }

        var result =
            await service.UpdateOwnedAsync(
                ownerUserId,
                projectId,
                configurationId,
                request,
                cancellationToken);

        if (!result.IsSuccess)
        {
            return CommandFailure(result.Status);
        }

        return Results.Ok(
            ResearchRunConfigurationResponse
                .FromSnapshot(result.Configuration!));
    }

    // ---------------------------------------------------
    // Delete configuration
    // ---------------------------------------------------

    private static async Task<IResult> DeleteAsync(
        Guid projectId,
        Guid configurationId,
        HttpContext context,

        [FromServices]
        IAntiforgery antiforgery,

        [FromServices]
        IResearchRunConfigurationService service,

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

        if (configurationId == Guid.Empty)
        {
            return ConfigurationNotFound();
        }

        // Read the query manually to reject missing,
        // repeated, negative and malformed versions.

        if (!TryReadExpectedVersion(
                context.Request.Query,
                out var expectedVersion))
        {
            return Error(
                StatusCodes.Status400BadRequest,
                "INVALID_EXPECTED_VERSION",
                "A single non-negative configuration version is required.");
        }

        var result =
            await service.DeleteOwnedAsync(
                ownerUserId,
                projectId,
                configurationId,

                new DeleteResearchRunConfigurationRequest(
                    expectedVersion),

                cancellationToken);

        if (!result.IsSuccess)
        {
            return CommandFailure(result.Status);
        }

        return Results.NoContent();
    }

    // ---------------------------------------------------
    // Authentication and request validation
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

    private static async Task<IResult?>
        ValidateJsonMutationAsync(
            HttpContext context,
            IAntiforgery antiforgery)
    {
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

        return null;
    }

    private static bool TryReadExpectedVersion(
        IQueryCollection query,
        out long expectedVersion)
    {
        expectedVersion = default;

        return query.TryGetValue(
                "expectedVersion",
                out var values)

            && values.Count == 1

            && long.TryParse(
                values[0],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out expectedVersion)

            && expectedVersion >= 0;
    }

    // ---------------------------------------------------
    // Bounded JSON body reading
    // ---------------------------------------------------

    private static async Task<(
        T? Body,
        IResult? Error)>
        ReadBodyAsync<T>(
            HttpContext context,
            Func<byte[], T?> deserialize,
            CancellationToken cancellationToken)
        where T : class
    {
        var request =
            context.Request;

        // Reject oversized requests before
        // reading their body whenever possible.

        if (request.ContentLength >
            MaximumRequestBodyBytes)
        {
            return (
                null,
                RequestTooLarge());
        }

        var sizeFeature =
            context.Features
                .Get<IHttpMaxRequestBodySizeFeature>();

        // Apply our transport limit while preserving
        // any stricter server-configured limit.

        if (sizeFeature is not null &&
            !sizeFeature.IsReadOnly &&
            (
                sizeFeature.MaxRequestBodySize is null ||
                sizeFeature.MaxRequestBodySize >
                    MaximumRequestBodyBytes
            ))
        {
            sizeFeature.MaxRequestBodySize =
                MaximumRequestBodyBytes;
        }

        try
        {
            using var stream =
                new MemoryStream();

            var buffer =
                new byte[8192];

            while (true)
            {
                var bytesRead =
                    await request.Body.ReadAsync(
                        buffer.AsMemory(),
                        cancellationToken);

                if (bytesRead == 0)
                {
                    break;
                }

                // Enforce the actual received byte count.
                //
                // Content-Length may be unavailable
                // for streamed or chunked requests.

                if (stream.Length + bytesRead >
                    MaximumRequestBodyBytes)
                {
                    return (
                        null,
                        RequestTooLarge());
                }

                stream.Write(
                    buffer,
                    0,
                    bytesRead);
            }

            var body =
                deserialize(
                    stream.ToArray());

            return (body, null);
        }
        catch (JsonException)
        {
            return (
                null,
                InvalidInput());
        }
        catch (BadHttpRequestException exception)
            when (
                exception.StatusCode ==
                    StatusCodes.Status413PayloadTooLarge)
        {
            return (
                null,
                RequestTooLarge());
        }
    }

    // ---------------------------------------------------
    // Application status translation
    // ---------------------------------------------------

    private static IResult CommandFailure(
        ResearchRunConfigurationCommandStatus status)
    {
        return status switch
        {
            ResearchRunConfigurationCommandStatus
                .InvalidInput =>
                    InvalidInput(),

            ResearchRunConfigurationCommandStatus
                .ProjectNotFound =>
                    ProjectNotFound(),

            ResearchRunConfigurationCommandStatus
                .ConfigurationNotFound =>
                    ConfigurationNotFound(),

            ResearchRunConfigurationCommandStatus
                .NameConflict =>
                    Error(
                        StatusCodes.Status409Conflict,
                        "RUN_CONFIGURATION_NAME_CONFLICT",
                        "A configuration with this name already exists."),

            ResearchRunConfigurationCommandStatus
                .VersionConflict =>
                    Error(
                        StatusCodes.Status409Conflict,
                        "RUN_CONFIGURATION_VERSION_CONFLICT",
                        "The configuration has changed. Reload it before retrying."),

            ResearchRunConfigurationCommandStatus
                .WorkspaceRevisionConflict =>
                    Error(
                        StatusCodes.Status409Conflict,
                        "WORKSPACE_REVISION_CONFLICT",
                        "The workspace revision has changed. Reload it before retrying."),

            ResearchRunConfigurationCommandStatus
                .LimitExceeded =>
                    Error(
                        StatusCodes.Status409Conflict,
                        "RUN_CONFIGURATION_LIMIT_EXCEEDED",
                        "The project has reached its run configuration limit."),

            ResearchRunConfigurationCommandStatus
                .EntryPointUnavailable =>
                    Error(
                        StatusCodes.Status422UnprocessableEntity,
                        "ENTRY_POINT_UNAVAILABLE",
                        "The selected entry point is not an available Python file."),

            _ => throw new InvalidOperationException(
                $"Unexpected run configuration command status: {status}.")
        };
    }

    // ---------------------------------------------------
    // Standardized research API errors
    // ---------------------------------------------------

    private static IResult InvalidInput()
    {
        return Error(
            StatusCodes.Status400BadRequest,
            "INVALID_RUN_CONFIGURATION",
            "The run configuration request is invalid.");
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

    private static IResult ConfigurationNotFound()
    {
        return Error(
            StatusCodes.Status404NotFound,
            "RUN_CONFIGURATION_NOT_FOUND",
            "The run configuration was not found.");
    }

    private static IResult RequestTooLarge()
    {
        return Error(
            StatusCodes.Status413PayloadTooLarge,
            "RUN_CONFIGURATION_REQUEST_TOO_LARGE",
            "The run configuration request exceeds the permitted size.");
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
