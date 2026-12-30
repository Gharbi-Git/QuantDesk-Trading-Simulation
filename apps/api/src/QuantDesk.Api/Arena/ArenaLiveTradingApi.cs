using System.Security.Claims;
using Grpc.Core;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Exchange.Outcomes.Settlement;

namespace QuantDesk.Api.Arena;

public sealed record ArenaLimitRequest(Guid OrderId, string Side, long Quantity, decimal LimitPrice);
public sealed record ArenaCancelRequest(Guid CommandId);

internal static class ArenaLiveTradingApi
{
    // No client-selected address, certificate, match scope, account or instrument.
    internal static void Add(IServiceCollection services) => services.AddScoped<IArenaLiveTradingBackend>(sp =>
    {
        var cfg = sp.GetRequiredService<IConfiguration>();
        var runtime = sp.GetRequiredService<ArenaSharedRuntime>();
        if (runtime.Configured && Guid.TryParse(sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.Request.RouteValues["matchId"]?.ToString(), out var sharedMatch))
            return runtime.Trading(sharedMatch);
        var (match, port, tls) = Settings(cfg);
        return new ArenaLiveTradingService(cfg.GetConnectionString("QuantDesk")
            ?? throw new InvalidOperationException("Arena database configuration required."), match, TimeProvider.System,
            (scope, epoch) => new ArenaExchangeClient(OutcomeTlsOptions.FromDirectory(tls), port, epoch, scope, TimeSpan.FromSeconds(3)));
    });

    private static (Guid Match, int Port, string Tls) Settings(IConfiguration cfg)
    {
        if (!Guid.TryParse(cfg["ArenaLocal:TradingMatchId"], out var match) || match == Guid.Empty ||
            !int.TryParse(cfg["ArenaLocal:TradingPort"], out int port) || port is < 1 or > 65535 ||
            cfg["ArenaLocal:TradingTlsDirectory"] is not string tls || !Path.IsPathFullyQualified(tls))
            throw new InvalidOperationException("Arena local trading requires one match, loopback port and absolute TLS directory.");
        return (match, port, tls);
    }

    internal static void Map(RouteGroupBuilder lobby, IConfiguration cfg, bool shared = false)
    {
        if (!shared) _ = Settings(cfg);
        // Inherits PlayerOnly, claim validation, no-store and antiforgery from lobby.
        var group = lobby.MapGroup("/matches/{matchId:guid}");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var mutation = HttpMethods.IsPost(http.Request.Method);
            var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("QuantDesk.Arena.OrderDiagnostics");
            var submit = context.Arguments.OfType<ArenaLimitRequest>().FirstOrDefault();
            var cancel = context.Arguments.OfType<ArenaCancelRequest>().FirstOrDefault();
            var match = http.Request.RouteValues["matchId"];
            var order = submit is not null ? submit.OrderId.ToString("D") : http.Request.RouteValues["orderId"]?.ToString();
            var command = submit?.OrderId ?? cancel?.CommandId;
            var started = System.Diagnostics.Stopwatch.StartNew();
            void Failure(Exception ex)
            {
                if (mutation) logger.LogWarning(ex, "ARENA_ORDER_FAILURE match={MatchId} order={OrderId} command={CommandId} trace={TraceId} elapsedMs={ElapsedMs}",
                    match, order, command, http.TraceIdentifier, started.ElapsedMilliseconds);
            }
            if (mutation) logger.LogInformation("ARENA_ORDER_BEGIN match={MatchId} order={OrderId} command={CommandId} side={Side} quantity={Quantity} limitUsd={LimitUsd} trace={TraceId}",
                match, order, command, submit?.Side, submit?.Quantity, submit?.LimitPrice, http.TraceIdentifier);
            try
            {
                var result = await next(context);
                if (mutation) logger.LogInformation("ARENA_ORDER_RESPONSE match={MatchId} order={OrderId} command={CommandId} trace={TraceId} status={StatusCode} elapsedMs={ElapsedMs}",
                    match, order, command, http.TraceIdentifier, (result as IStatusCodeHttpResult)?.StatusCode, started.ElapsedMilliseconds);
                return result;
            }
            catch (KeyNotFoundException ex) { Failure(ex); return Results.NotFound(); }
            catch (ArgumentException ex) { Failure(ex); return Results.BadRequest(new { error = "Invalid Arena trading request." }); }
            catch (InvalidOperationException ex)
            {
                Failure(ex);
                var detail = ex.Message switch
                {
                    "Market busy; retry same command." => "Market refreshing. Retry the same command.",
                    "Arena trading window is closed." => "Trading has ended.",
                    "Competition forfeited; trading is closed." => "Competition forfeited; trading is closed for both players.",
                    "Local match order limit reached." => "Match order limit reached.",
                    "Insufficient available cash for reservation." => "Insufficient available cash. Reduce quantity or limit price.",
                    "Insufficient available shares for reservation." => "Insufficient available shares. Buy shares before selling.",
                    _ => "Order or match state conflict. Check available assets and existing orders."
                };
                return Results.Conflict(new { error = detail, code = ex.Message == "Market busy; retry same command." ? "market_busy_before_admission" : "order_conflict" });
            }
            catch (RpcException ex) { Failure(ex); return Uncertain(); }
            catch (TimeoutException ex) { Failure(ex); return Uncertain(); }
            catch (InvalidDataException ex) { Failure(ex); return Uncertain(); }
            catch (IOException ex) { Failure(ex); return Uncertain(); }
            catch (System.Security.Cryptography.CryptographicException ex) { Failure(ex); return Uncertain(); }
            catch (OperationCanceledException ex) { Failure(ex); throw; }
        });
        group.MapGet("/portfolio", async (Guid matchId, ClaimsPrincipal user, IArenaLiveTradingBackend backend, CancellationToken ct) =>
            Results.Ok(await backend.PortfolioAsync(Owner(user), matchId, ct)));
        group.MapGet("/orders", async (Guid matchId, ClaimsPrincipal user, IArenaLiveTradingBackend backend, CancellationToken ct) =>
            Results.Ok(await backend.OrdersAsync(Owner(user), matchId, ct)));
        group.MapGet("/market", async Task<IResult> (Guid matchId, ClaimsPrincipal user, IArenaLiveTradingBackend backend, CancellationToken ct) =>
        {
            var view = await backend.MarketAsync(Owner(user), matchId, ct);
            return view is null ? Results.NoContent() : Results.Ok(view);
        });
        group.MapPost("/orders", async Task<IResult> (Guid matchId, ArenaLimitRequest request, ClaimsPrincipal user, IArenaLiveTradingBackend backend, CancellationToken ct) =>
        {
            if (request.OrderId == Guid.Empty || request.Side is not ("Buy" or "Sell") || request.Quantity is < 1 or > 100000 ||
                request.LimitPrice <= 0 || request.LimitPrice > 1000000m || decimal.Round(request.LimitPrice, 4) != request.LimitPrice)
                return Results.BadRequest();
            return Results.Ok(await backend.SubmitAsync(Owner(user), matchId, request.OrderId, request.Side, request.Quantity, request.LimitPrice, ct));
        });
        group.MapPost("/orders/{orderId:guid}/cancel", async Task<IResult> (Guid matchId, Guid orderId, ArenaCancelRequest request, ClaimsPrincipal user, IArenaLiveTradingBackend backend, CancellationToken ct) =>
        {
            if (orderId == Guid.Empty || request.CommandId == Guid.Empty || orderId == request.CommandId) return Results.BadRequest();
            return Results.Ok(await backend.CancelAsync(Owner(user), matchId, orderId, request.CommandId, ct));
        });
    }

    private static Guid Owner(ClaimsPrincipal user) => Guid.Parse(user.FindFirst("quantdesk_user_id")!.Value);
    private static IResult Uncertain() => Results.Json(new { error = "Arena operation unavailable or outcome uncertain. Do not generate a new command ID." }, statusCode: 503);
}
