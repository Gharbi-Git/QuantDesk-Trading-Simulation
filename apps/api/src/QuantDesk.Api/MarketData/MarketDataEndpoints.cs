using Microsoft.AspNetCore.Antiforgery;
using QuantDesk.Api.Research;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Api.MarketData;

internal static class MarketDataEndpoints
{
    public static void MapMarketDataPhase1(this WebApplication app)
    {
        // Phase 1 pilot: PLAYER authentication plus explicit internal owner allowlist.
        var group = app.MapGroup("/api/market/trades").RequireAuthorization("PlayerOnly");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var settings = http.RequestServices.GetRequiredService<MarketDataSettings>();
            if (!settings.Enabled || !settings.UsageRightsConfirmed)
                return Error(404, "MARKET_DATA_DISABLED");
            if (!Guid.TryParse(http.User.FindFirst("quantdesk_user_id")?.Value, out var owner) || owner == Guid.Empty ||
                !settings.AllowedOwnerIds.Any(s => Guid.TryParse(s, out var allowed) && allowed == owner))
                return Error(403, "MARKET_DATA_NOT_AUTHORIZED");
            if (HttpMethods.IsPost(http.Request.Method) &&
                !await ResearchRequestSecurity.HasValidCsrfTokenAsync(http, http.RequestServices.GetRequiredService<IAntiforgery>()))
                return Error(400, "INVALID_CSRF_TOKEN");
            try { return await next(context); }
            catch (ArgumentException) { return Error(400, "INVALID_MARKET_REQUEST"); }
        });

        group.MapPost("/acquire", async (string venue, string isin, DateOnly date, HttpContext http, IMarketTradeReader reader, CancellationToken ct) =>
        {
            var day = TradeDay.Create(venue, isin, date);
            var result = await reader.GetOrAcquireAsync(day, ct);
            return result.Archive is null ? Error(503, result.Reason ?? "DATA_UNAVAILABLE") : MarketDataArchiveResponse.Create(http, result.Archive, result.Status);
        });

        group.MapPost("/backfill", async (string venue, string isin, DateOnly? from, DateOnly? to, TimeProvider clock, IMarketTradeReader reader, CancellationToken ct) =>
        {
            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var days = await reader.BackfillAsync(venue, isin, from ?? today.AddMonths(-1), to ?? today, ct);
            // Explicit per-day outcomes; HTTP 200 does not mean full coverage.
            return Results.Ok(new { venue = venue.ToUpperInvariant(), isin = isin.ToUpperInvariant(), days });
        });

        group.MapGet("/archive", async (string venue, string isin, DateOnly date, string? sha256, HttpContext http, IMarketTradeReader reader, CancellationToken ct) =>
        {
            var day = TradeDay.Create(venue, isin, date);
            var archive = await reader.ReadAsync(day, ct);
            if (archive is null) return Error(404, "ARCHIVE_UNAVAILABLE");
            if (sha256 is not null && !string.Equals(sha256, archive.Index.ZipSha256, StringComparison.Ordinal))
                return Error(409, "ARCHIVE_VERSION_CHANGED");
            return MarketDataArchiveResponse.Create(http, archive, "cached");
        });
    }

    private static IResult Error(int status, string code) => Results.Json(new { code }, statusCode: status);
}
