
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;

namespace QuantDesk.Api.Research;

/// <summary>
/// Shared HTTP security rules for Research Studio.
///
/// Research mutation endpoints require header-based
/// antiforgery tokens and must not fall back to
/// reading form bodies.
/// </summary>
internal static class ResearchRequestSecurity
{
    public static async Task<bool> HasValidCsrfTokenAsync(
        HttpContext context,
        IAntiforgery antiforgery)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(antiforgery);

        var options =
            context.RequestServices
                .GetRequiredService<
                    IOptions<AntiforgeryOptions>>()
                .Value;

        var headerName =
            options.HeaderName;

        // Fail closed if header-based antiforgery
        // has not been configured.

        if (string.IsNullOrWhiteSpace(headerName))
        {
            return false;
        }

        if (!context.Request.Headers.TryGetValue(
                headerName,
                out var values))
        {
            return false;
        }

        // Exactly one non-empty token is required.

        if (values.Count != 1)
        {
            return false;
        }

        var token = values[0];

        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        // Reject multiple values combined into
        // a single comma-separated header.

        if (token.Contains(','))
        {
            return false;
        }

        // The configured token header is present.
        //
        // ASP.NET Core performs genuine antiforgery
        // validation against the cookie and identity.
        //
        // Do not implement custom token validation.

        return await antiforgery.IsRequestValidAsync(
            context);
    }
}
