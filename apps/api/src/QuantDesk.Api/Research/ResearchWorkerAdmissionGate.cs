using QuantDesk.Modules.StrategyRegistry.Application.Execution;

namespace QuantDesk.Api.Research;

// Private transport: health stays not-ready until dispatch/recovery and native
// observations are complete. Intake permits only bounded durable evidence for
// an already assigned attempt, never claim or execution authorization.
public static class ResearchWorkerAdmissionGate
{
    public static IEndpointRouteBuilder MapResearchWorkerAdmissionGate(this IEndpointRouteBuilder app)
    {
        app.MapPost("/internal/worker-adapter", async (HttpContext ctx, IResearchWorkerRegistry registry, IResearchWorkerDeliveryIntake intake, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (!ctx.Request.IsHttps) return Results.StatusCode(403);
            var auth = ctx.Request.Headers.Authorization;
            if (auth.Count != 1 || auth[0] is not { } header || !header.StartsWith("Bearer ", StringComparison.Ordinal) || header.Length is < 39 or > 8199 ||
                !header[7..].All(c => c is >= '!' and <= '~')) return Results.Unauthorized();
            if (!ctx.Request.HasJsonContentType()) return Results.BadRequest();
            var token = header[7..];
            // Authenticate before allowing a 24 MiB bridge message to be read.
            var worker = await registry.FindWorkerIdAsync(token,ct);
            if (worker is null) return Results.Unauthorized();
            var (body, error) = await ResearchJsonRequestReader.ReadAsync<WorkerDeliveryRequest>(ctx, WorkerPrivateProtocol.MaxMessage, WorkerPrivateProtocol.Parse,
                () => Results.StatusCode(503), () => Results.StatusCode(413), ct);
            if (error is not null) return error;
            if (body is null || body.WorkerId != worker || !await registry.AuthenticateAsync(worker,token,ct)) return Results.Unauthorized();
            if (body.Operation == "health") return Results.Json(new { requestId = body.RequestId, workerId = body.WorkerId, ready = false });
            if (body.Operation is "outputReport" or "result" or "reconciliationRequired" or "stopAck")
            {
                var reply = await intake.ReceiveAsync(body,token,ct);
                return Results.Json(reply.Body, ExecutionWire.Json, statusCode: reply.Status);
            }
            return Results.StatusCode(503);
        }).AllowAnonymous();
        return app;
    }
}
