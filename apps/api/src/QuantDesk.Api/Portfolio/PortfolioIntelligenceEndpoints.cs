using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Infrastructure.Services;

namespace QuantDesk.Api.Portfolio;

// Local development bridge only. No arbitrary destination, account writes or trading.
public static class PortfolioIntelligenceEndpoints
{
    private static readonly HttpClient Engine = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false
    }) { BaseAddress = new Uri("http://127.0.0.1:8072/"), Timeout = TimeSpan.FromSeconds(60) };
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public sealed record AnalysisInput(string Dataset, string[]? Symbols, DateOnly? AsOf,
        int Lookback = 252, string Profile = "balanced", double Cap = .4, double Rf = .03,
        double Capital = 10000, double RiskAversion = 10, double MaxVolatility = .2,
        double? TargetReturn = null, bool Forecast = false, string? ExplainSymbol = null, Guid? AccountId = null);

    public static void MapPortfolioIntelligence(this WebApplication app)
    {
        var group = app.MapGroup("/api/portfolio-intelligence").RequireAuthorization("PlayerOnly");
        group.MapGet("/catalog", async (HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return await RelayAsync(new HttpRequestMessage(HttpMethod.Get, "catalog"), ct);
        });
        group.MapPost("/analyze", async (AnalysisInput input, ClaimsPrincipal user,
            HttpContext context, IAntiforgery antiforgery, QuantDeskDbContext db,
            DbContextOptions<QuantDeskDbContext> options, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { detail = "Invalid or missing CSRF token." });
            if (!Guid.TryParse(user.FindFirst("quantdesk_user_id")?.Value, out var owner) || owner == Guid.Empty)
                return Results.Unauthorized();
            if (input.Dataset is not ("kaggle" or "synthetic"))
                return Results.BadRequest(new { detail = "Unknown prepared dataset." });
            Dictionary<string,double>? current = null;
            var capital = input.Capital;
            if (input.AccountId is Guid id)
            {
                var owned = await db.ComptesTrading.AsNoTracking()
                    .AnyAsync(a => a.Id == id && a.OwnerUserId == owner && a.AccountType == "Personal", ct);
                if (!owned) return Results.NotFound();
                var snapshot = await new PortfolioSnapshotReader(options).ReadOwnedAsync(owner, id, ct);
                if (snapshot is null) return Results.NotFound();
                if (snapshot.Currency != "USD" || snapshot.OptionPositions.Any(p => p.Quantity != 0) || input.Dataset != "kaggle")
                    return Results.UnprocessableEntity(new { detail = "Current comparison requires USD equity-only holdings and historical research data." });
                var positions = snapshot.Positions.Where(p => p.Quantity != 0).ToArray();
                if (positions.Length == 0 || positions.Any(p => p.Quantity < 0 || p.MarketValue is null || p.MarketValue <= 0))
                    return Results.UnprocessableEntity(new { detail = "No eligible stock sleeve, or at least one holding lacks a positive recent account mark." });
                if (positions.Any(p => input.Symbols is not null && !input.Symbols.Contains(p.InstrumentId, StringComparer.Ordinal)))
                    return Results.UnprocessableEntity(new { detail = "Include every open stock holding in the selected historical universe." });
                var total = positions.Sum(p => p.MarketValue!.Value);
                current = positions.ToDictionary(p => p.InstrumentId, p => (double)(p.MarketValue!.Value / total), StringComparer.Ordinal);
                capital = (double)total;
            }
            // Explicit allowlist of fields; never forward identity, credentials, cookies or account IDs.
            var payload = new { input.Dataset, input.Symbols, input.AsOf, input.Lookback, input.Profile,
                input.Cap, input.Rf, Capital = capital, input.RiskAversion, input.MaxVolatility,
                input.TargetReturn, input.Forecast, input.ExplainSymbol, Current = current };
            var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(payload, Wire));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            var request = new HttpRequestMessage(HttpMethod.Post, "analyze") { Content = content };
            return await RelayAsync(request, ct);
        }).WithMetadata(new RequestSizeLimitAttribute(16384));
    }

    private static async Task<IResult> RelayAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            try
            {
                using var reply = await Engine.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (reply.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest or HttpStatusCode.TooManyRequests))
                    return Results.Json(new { detail = "Local analysis service failed." }, statusCode: 502);
                if (reply.Content.Headers.ContentType?.MediaType != "application/json")
                    return Results.Json(new { detail = "Unexpected analysis response." }, statusCode: 502);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(60));
                await using var source = await reply.Content.ReadAsStreamAsync(deadline.Token);
                using var buffer = new MemoryStream();
                var bytes = new byte[8192];
                int n;
                while ((n = await source.ReadAsync(bytes.AsMemory(), deadline.Token)) != 0)
                {
                    if (buffer.Length + n > 2_000_000)
                        return Results.Json(new { detail = "Analysis response exceeds limit." }, statusCode: 502);
                    buffer.Write(bytes, 0, n);
                }
                using var json = JsonDocument.Parse(buffer.ToArray());
                return Results.Json(json.RootElement.Clone(), statusCode: (int)reply.StatusCode);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && (ex is HttpRequestException or OperationCanceledException or JsonException or IOException))
            {
                return Results.Json(new { detail = "Local Portfolio Intelligence engine unavailable. Start ML09 on port 8072." }, statusCode: 503);
            }
        }
    }
}
