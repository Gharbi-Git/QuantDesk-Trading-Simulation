using Microsoft.AspNetCore.Antiforgery;
using Npgsql;
using QuantDesk.Api.Research;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Explorer;
using QuantDesk.Modules.MarketData.Application.UseCases;

namespace QuantDesk.Api.MarketData;

internal static class MarketExplorerEndpoints
{
    public static void AddMarketExplorer(this IServiceCollection services, IConfiguration config,
        MarketDataSettings market, MarketCatalogSettings catalog)
    {
        var settings = new MarketExplorerSettings();
        config.GetSection("MarketExplorer").Bind(settings);
        settings.Validate(market, catalog);
        services.AddSingleton(settings);
        services.AddSingleton<MarketExplorerProvider>();
        services.AddSingleton<MarketExplorerService>();
        services.AddSingleton<MarketReferenceSync>();
        services.AddHostedService<MarketReferenceSync>(sp => sp.GetRequiredService<MarketReferenceSync>());
    }

    public static void MapMarketExplorer(this WebApplication app)
    {
        var group = app.MapGroup("/api/market/explorer").RequireAuthorization("PlayerOnly");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var market = http.RequestServices.GetRequiredService<MarketDataSettings>();
            var catalog = http.RequestServices.GetRequiredService<MarketCatalogSettings>();
            var settings = http.RequestServices.GetRequiredService<MarketExplorerSettings>();
            if (!settings.Enabled || !market.Enabled || !market.UsageRightsConfirmed ||
                !catalog.Enabled || !catalog.ReferenceRightsConfirmed) return Error(404, "MARKET_EXPLORER_DISABLED");
            if (!Guid.TryParse(http.User.FindFirst("quantdesk_user_id")?.Value, out var owner) ||
                owner == Guid.Empty || !market.AllowedOwnerIds.Any(x => Guid.TryParse(x, out var id) && id == owner))
                return Error(403, "MARKET_DATA_NOT_AUTHORIZED");
            if (HttpMethods.IsPost(http.Request.Method))
            {
                if (!settings.CanSync(owner) || !catalog.ImportsEnabled ||
                    !catalog.ImportOperatorIds.Any(x => Guid.TryParse(x, out var id) && id == owner))
                    return Error(403, "EXPLORER_SYNC_NOT_AUTHORIZED");
                if (!await ResearchRequestSecurity.HasValidCsrfTokenAsync(http, http.RequestServices.GetRequiredService<IAntiforgery>()))
                    return Error(400, "INVALID_CSRF_TOKEN");
            }
            try { return await next(context); }
            catch (ArgumentException) { return Error(400, "INVALID_EXPLORER_REQUEST"); }
            catch (ExplorerProviderFailure ex) { return Error(ex.Status, ex.Code); }
            catch (System.Text.Json.JsonException) { return Error(503, "EXPLORER_UPSTREAM_SCHEMA"); }
            catch (InvalidOperationException) { return Error(503, "EXPLORER_UPSTREAM_SCHEMA"); }
            catch (NpgsqlException) { return Error(503, "CATALOG_STORAGE_UNAVAILABLE"); }
            catch (TimeoutException) { return Error(503, "CATALOG_STORAGE_UNAVAILABLE"); }
        });

        group.MapGet("/capabilities", (HttpContext http, MarketExplorerSettings settings) =>
        {
            var owner = Guid.Parse(http.User.FindFirst("quantdesk_user_id")!.Value);
            return Results.Ok(new { resolver = settings.ResolverEnabled, logos = settings.LogosEnabled,
                sync = settings.ReferenceSyncEnabled, canSync = settings.CanSync(owner),
                acquisitionVenues = new[] { "XETR", "XEUR" }, resolverMaxResults = 100 });
        });
        group.MapGet("/catalog", async (string? q, string? venue, string? kind, string? underlyingIsin,
            int? offset, int? limit, bool? enrich, MarketExplorerService explorer, CancellationToken ct) =>
            Results.Ok(await explorer.CatalogAsync(q, venue, kind, underlyingIsin, offset ?? 0, limit ?? 25, enrich ?? false, ct)));
        group.MapGet("/resolve", async (string mode, string? q, string? venue,
            MarketExplorerService explorer, CancellationToken ct) =>
            Results.Ok(await explorer.ResolveAsync(mode, q, venue, ct)));
        group.MapGet("/logos/{isin}", async (HttpContext http, string isin, MarketExplorerProvider provider, CancellationToken ct) =>
        {
            var bytes = await provider.LogoAsync(isin, ct);
            if (bytes is null) return Error(404, "EXPLORER_LOGO_NOT_AVAILABLE");
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.Bytes(bytes, "image/png");
        });
        group.MapGet("/sync", (MarketReferenceSync sync) => Results.Ok(sync.Snapshot()));
        group.MapPost("/sync", (MarketReferenceSync sync) => sync.Queue() ?
            Results.Accepted(value: new { queued = true }) : Error(409, "EXPLORER_SYNC_BUSY"));
    }
    private static IResult Error(int status, string code) => Results.Json(new { code }, statusCode: status);
}
