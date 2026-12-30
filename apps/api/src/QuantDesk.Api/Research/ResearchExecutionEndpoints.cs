using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;

namespace QuantDesk.Api.Research;

public static class ResearchExecutionEndpoints
{
    private sealed record Submission(ExecutionIntent Intent, string Mode, bool HasParameters, JsonElement? Datasets, string Version);
    private static Submission Parse(ReadOnlySpan<byte> bytes)
    {
        using var doc = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in root.EnumerateObject())
        {
            if (!names.Add(p.Name) || p.Name is not ("contractVersion" or "projectId" or "expectedRevision" or "entryPointFileId" or "mode" or "environmentProfileId" or "resourceProfileId" or "parameters" or "datasets" or "workingDirectory")) throw new JsonException();
        }
        CheckDuplicates(root);
        string Get(string name)
        {
            if (!root.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String || p.GetString() is not { } value) throw new JsonException();
            return value;
        }
        string? Optional(string name) => root.TryGetProperty(name, out _) ? Get(name) : null;
        if (!Guid.TryParseExact(Get("projectId"), "D", out var project) || !Guid.TryParseExact(Get("expectedRevision"), "D", out var revision)) throw new JsonException();
        var file = Get("entryPointFileId"); var env = Optional("environmentProfileId"); var resource = Optional("resourceProfileId");
        if (!ExecutionWire.Identifier(file) || (env is not null && !ExecutionWire.Identifier(env)) || (resource is not null && !ExecutionWire.Identifier(resource))) throw new JsonException();
        var mode = Get("mode");
        if (mode is not ("SCRIPT" or "RESEARCH" or "MODEL" or "BACKTEST" or "SIMULATION")) throw new JsonException();
        var hasParams = root.TryGetProperty("parameters", out var parameters);
        var hasDatasets = root.TryGetProperty("datasets", out var datasets);
        if ((hasParams && parameters.ValueKind != JsonValueKind.Object) || (hasDatasets && datasets.ValueKind != JsonValueKind.Array)) throw new JsonException();
        return new(new(project, revision, file, env, resource, Optional("workingDirectory")), mode,
            hasParams && parameters.EnumerateObject().Any(), hasDatasets && datasets.GetArrayLength() != 0 ? datasets.Clone() : null, Get("contractVersion"));
    }
    private static void CheckDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in element.EnumerateObject()) { if (!keys.Add(p.Name)) throw new JsonException(); CheckDuplicates(p.Value); }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) CheckDuplicates(child);
    }
    private static IResult Reply(ExecutionReply reply) => Results.Json(reply.Body, statusCode: reply.Status);
    private static IResult Error(int status, string code, string message) => Reply(ExecutionWire.Error(status, code, message));
    private static Guid Owner(HttpContext context) => context.User.Identity?.IsAuthenticated == true &&
        Guid.TryParse(context.User.FindFirst("quantdesk_user_id")?.Value, out var id) ? id : Guid.Empty;
    private static IResult Unauthorized() => Error(401, "AUTHENTICATION_REQUIRED", "Authentication required.");
    public static IEndpointRouteBuilder MapResearchExecutionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/research").RequireAuthorization("PlayerOnly");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            if (Owner(context.HttpContext) == Guid.Empty) return Unauthorized();
            return await next(context);
        });
        group.MapPost("/projects/{projectId:guid}/executions", SubmitAsync);
        group.MapGet("/projects/{projectId:guid}/executions", async (Guid projectId, int? limit, HttpContext ctx, IResearchExecutionService service, CancellationToken ct) =>
            Reply(await service.HistoryAsync(Owner(ctx), projectId, limit ?? 100, ct)));
                group.MapGet(
            "/projects/{projectId:guid}/executions/active",
            async (
                Guid projectId,
                HttpContext ctx,
                IResearchExecutionService service,
                CancellationToken ct) =>
                Reply(await service.ActiveAsync(
                    Owner(ctx),
                    projectId,
                    ct)));
        group.MapGet("/executions/{executionId:guid}", async (Guid executionId, HttpContext ctx, IResearchExecutionService service, CancellationToken ct) =>
            Reply(await service.GetAsync(Owner(ctx), executionId, ct)));
        group.MapPost("/executions/{executionId:guid}/cancel", async (Guid executionId, HttpContext ctx, IAntiforgery csrf, IResearchExecutionService service, CancellationToken ct) =>
        {
            if (!await ResearchRequestSecurity.HasValidCsrfTokenAsync(ctx, csrf)) return Error(400, "INVALID_REQUEST", "Invalid CSRF token.");
            return Reply(await service.CancelAsync(Owner(ctx), executionId, ct));
        });
        group.MapGet("/executions/{executionId:guid}/result", async (Guid executionId, HttpContext ctx, IResearchExecutionService service, CancellationToken ct) =>
            Reply(await service.ResultAsync(Owner(ctx), executionId, ct)));
        group.MapGet("/executions/{executionId:guid}/workspace-candidate", async (Guid executionId, HttpContext ctx, IResearchExecutionService service, CancellationToken ct) =>
        {
            var reply = await service.WorkspaceCandidateAsync(Owner(ctx), executionId, ct);
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            return reply.Status == 200 && reply.Body is byte[] bytes
                ? Results.File(bytes, "application/zip", $"workspace-{executionId:D}.zip") : Reply(reply);
        });
        group.MapGet("/executions/{executionId:guid}/events", async (Guid executionId, long? afterSequence, int? limit, HttpContext ctx, IResearchExecutionService service, CancellationToken ct) =>
            Reply(await service.EventsAsync(Owner(ctx), executionId, afterSequence ?? 0, limit ?? 100, ct)));
        return app;
    }
    private static async Task<IResult> SubmitAsync(Guid projectId, HttpContext ctx, IAntiforgery csrf,
        IResearchExecutionService service, IConfiguration configuration, IWebHostEnvironment host, CancellationToken ct)
    {
        if (!await ResearchRequestSecurity.HasValidCsrfTokenAsync(ctx, csrf)) return Error(400, "INVALID_REQUEST", "Invalid CSRF token.");
        if (!host.IsDevelopment() || !configuration.GetValue<bool>("ResearchExecution:EnableAdmissionAcceptance"))
            return Error(503, "CAPACITY_UNAVAILABLE", "Native execution integration is not enabled.");
        if (!ctx.Request.HasJsonContentType()) return Error(400, "INVALID_REQUEST", "JSON submission required.");
        if (!ctx.Request.Headers.TryGetValue("Idempotency-Key", out var keys) || keys.Count != 1 || !ExecutionWire.Identifier(keys[0]))
            return Error(400, "INVALID_REQUEST", "One valid Idempotency-Key is required.");
        var (body, error) = await ResearchJsonRequestReader.ReadAsync<Submission>(ctx, 128 * 1024, Parse,
            () => Error(400, "INVALID_REQUEST", "Invalid execution submission."),
            () => Error(413, "REQUEST_TOO_LARGE", "Execution submission exceeds 128 KiB."), ct);
        if (error is not null) return error;
        if (body is null || body.Intent.ProjectId != projectId) return Error(400, "INVALID_REQUEST", "Project identity mismatch.");
        if (body.Version != "1.0") return Error(400, "CONTRACT_VERSION_UNSUPPORTED", "Only QEC 1.0 is supported.");
        if (body.Mode != "SCRIPT") return Error(422, "MODE_UNAVAILABLE", "Only SCRIPT mode is supported.");
        if (body.HasParameters) return Error(422, "CAPABILITY_UNAVAILABLE", "Parameter binding is disabled.");
        var intent=body.Intent;
        if(body.Datasets is { } selected)
        {
            if(!configuration.GetValue<bool>("ResearchExecution:AssignmentAcceptance:EnableMarketDatasets"))
                return Error(422,"CAPABILITY_UNAVAILABLE","Dataset binding is disabled.");
            if(selected.GetArrayLength()>MarketExecutionDatasetRules.MaxCount)
                return Error(422,"DATASET_LIMIT","Too many datasets.");
            var rows=new List<MarketDatasetSelection>();
            foreach(var item in selected.EnumerateArray())
            {
                if(item.ValueKind!=JsonValueKind.Object||item.EnumerateObject().Count()!=4||
                   new[]{"datasetId","version","alias","format"}.Any(n=>!item.TryGetProperty(n,out var v)||v.ValueKind!=JsonValueKind.String))
                    return Error(400,"INVALID_REQUEST","Invalid dataset selection.");
                var row=new MarketDatasetSelection(item.GetProperty("datasetId").GetString()!,item.GetProperty("version").GetString()!,
                    item.GetProperty("alias").GetString()!,item.GetProperty("format").GetString()!);
                if(!MarketExecutionDatasetRules.Valid(row)||rows.Any(r=>r.Alias==row.Alias))
                    return Error(400,"INVALID_REQUEST","Invalid dataset selection.");
                rows.Add(row);
            }
            intent=intent with {MarketDatasets=rows.OrderBy(r=>r.Alias,StringComparer.Ordinal).ToArray()};
        }
        return Reply(await service.SubmitAsync(Owner(ctx), intent, keys[0]!, ct));
    }
}
