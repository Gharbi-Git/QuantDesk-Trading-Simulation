using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;

namespace QuantDesk.Api.Research;

// Private protocol boundary, deliberately incapable of granting native authority.
// Full worker identity/lease/report/recovery integration must replace this gate.
public static class ResearchWorkerAdmissionGate
{
    private sealed record HealthRequest(string RequestId, string WorkerId);
    private static HealthRequest Parse(ReadOnlySpan<byte> bytes)
    {
        using var doc = JsonDocument.Parse(bytes.ToArray());
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new JsonException();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in r.EnumerateObject()) if (!names.Add(p.Name) || p.Name is not ("protocol" or "operation" or "requestId" or "payload")) throw new JsonException();
        string Get(JsonElement e, string k) => e.TryGetProperty(k, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { } v ? v : throw new JsonException();
        if (Get(r, "protocol") != "qd-local-worker-v1" || Get(r, "operation") != "health" || !r.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) throw new JsonException();
        if (payload.EnumerateObject().Count() != 1) throw new JsonException();
        var id = Get(r, "requestId"); var worker = Get(payload, "workerId");
        if (!ExecutionWire.Identifier(id) || !ExecutionWire.Identifier(worker)) throw new JsonException();
        return new(id, worker);
    }
    public static IEndpointRouteBuilder MapResearchWorkerAdmissionGate(this IEndpointRouteBuilder app)
    {
        app.MapPost("/internal/worker-adapter", async (HttpContext ctx, IConfiguration config, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            // Do not trust browser cookies, forwarded-proto headers or request workerId alone.
            if (!ctx.Request.IsHttps) return Results.StatusCode(403);
            var worker = config["ResearchExecution:WorkerHealth:WorkerId"];
            var expected = config["ResearchExecution:WorkerHealth:TokenSha256"];
            var auth = ctx.Request.Headers.Authorization;
            if (!ExecutionWire.Identifier(worker) || expected is not { Length: 64 } || !expected.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
                auth.Count != 1 || auth[0] is not { } header || !header.StartsWith("Bearer ", StringComparison.Ordinal) || header.Length is < 39 or > 8199 ||
                !header[7..].All(c => c is >= '!' and <= '~') || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expected), SHA256.HashData(Encoding.ASCII.GetBytes(header[7..]))))
                return Results.Unauthorized();
            if (!ctx.Request.HasJsonContentType()) return Results.BadRequest();
            var (body, error) = await ResearchJsonRequestReader.ReadAsync<HealthRequest>(ctx, 64 * 1024, Parse,
                () => Results.StatusCode(503), () => Results.StatusCode(413), ct);
            if (error is not null) return error;
            if (body is null || body.WorkerId != worker) return Results.StatusCode(403);
            return Results.Json(new { requestId = body.RequestId, workerId = body.WorkerId, ready = false });
        }).AllowAnonymous(); // Explicit independent bearer authentication above; no PLAYER authority.
        return app;
    }
}
