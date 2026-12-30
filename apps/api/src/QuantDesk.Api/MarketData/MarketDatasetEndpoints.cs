using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Npgsql;
using QuantDesk.Api.Research;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Datasets;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Api.MarketData;

internal static class MarketDatasetEndpoints
{
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive=false, UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true, AllowDuplicateProperties=false, MaxDepth=8
    };
    private static Guid Owner(HttpContext http) => Guid.TryParse(http.User.FindFirst("quantdesk_user_id")?.Value,out var owner) ? owner : Guid.Empty;
    private static IResult Error(int status,string code) => Results.Json(new {code},statusCode:status);

    public static void MapMarketDatasets(this WebApplication app)
    {
        var group = app.MapGroup("/api/market/datasets").RequireAuthorization("PlayerOnly");
        group.AddEndpointFilter(async (context,next) =>
        {
            var http = context.HttpContext; var services = http.RequestServices;
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers["X-Content-Type-Options"]="nosniff";
            var settings=services.GetRequiredService<MarketDatasetSettings>();
            var market=services.GetRequiredService<MarketDataSettings>(); var catalog=services.GetRequiredService<MarketCatalogSettings>();
            if (!settings.Enabled || !settings.DatasetRightsConfirmed || !market.Enabled || !catalog.Enabled)
                return Error(404,"MARKET_DATASETS_DISABLED");
            if (!settings.Allows(Owner(http),market,catalog)) return Error(403,"MARKET_DATA_NOT_AUTHORIZED");
            if ((HttpMethods.IsPost(http.Request.Method) || HttpMethods.IsDelete(http.Request.Method)) &&
                !await ResearchRequestSecurity.HasValidCsrfTokenAsync(http,services.GetRequiredService<IAntiforgery>()))
                return Error(400,"INVALID_CSRF_TOKEN");
            var runtime=services.GetRequiredService<MarketDatasetRuntime>();
            if (!await runtime.Work.WaitAsync(0,http.RequestAborted)) return Error(429,"DATASET_BUSY");
            try { var result=await next(context); runtime.Record(result is not IStatusCodeHttpResult { StatusCode: >= 400 }); return result; }
            catch (DatasetFailure e) { runtime.Record(false); return Error(e.Status,e.Code); }
            catch (ArgumentException) { runtime.Record(false); return Error(400,"INVALID_DATASET_REQUEST"); }
            catch (PostgresException e) when (e.SqlState=="42P01") { runtime.Record(false); return Error(503,"DATASET_MIGRATION_REQUIRED"); }
            catch (NpgsqlException) { runtime.Record(false); return Error(503,"DATASET_STORAGE_UNAVAILABLE"); }
            catch (TimeoutException) { runtime.Record(false); return Error(503,"DATASET_STORAGE_UNAVAILABLE"); }
            catch (Exception e) when (e is IOException or JsonException or System.Text.DecoderFallbackException or OverflowException)
            { runtime.Record(false); return Error(503,"DATASET_INTEGRITY_FAILED"); }
            finally { runtime.Work.Release(); }
        });
        group.MapGet("",async (HttpContext http,IMarketDatasetStore store,MarketDataSettings market,int? offset,int? limit,CancellationToken ct) =>
        {
            var items=await store.ListAsync(Owner(http),market.DeutscheBoerseTermsAccepted,offset??0,limit??50,ct);
            return Results.Ok(new {items,offset=offset??0,limit=limit??50});
        });
        group.MapPost("",async (HttpContext http,MarketDatasetBuilder builder,IMarketDatasetStore store,CancellationToken ct) =>
        {
            if (!http.Request.HasJsonContentType()) return Error(415,"DATASET_CONTENT_TYPE");
            var (body,error)=await ResearchJsonRequestReader.ReadAsync<DatasetRequest>(http,8192,
                bytes=>JsonSerializer.Deserialize<DatasetRequest>(bytes,Strict),
                ()=>Error(400,"INVALID_DATASET_REQUEST"),()=>Error(413,"DATASET_REQUEST_LIMIT"),ct);
            if (error is not null) return error;
            if (body is null) return Error(400,"INVALID_DATASET_REQUEST");
            var payload=await builder.BuildAsync(body,ct);
            return Results.Ok(await store.PutAsync(Owner(http),payload,ct));
        });
        group.MapGet("/{id}/{version}",async (string id,string version,HttpContext http,IMarketDatasetStore store,MarketDataSettings market,CancellationToken ct) =>
        {
            var d=await store.FindAsync(Owner(http),id,version,market.DeutscheBoerseTermsAccepted,ct);
            return d is null ? Error(404,"DATASET_NOT_FOUND") : Results.Ok(d);
        });
        group.MapGet("/{id}/{version}/csv",async (string id,string version,HttpContext http,IMarketDatasetStore store,MarketDataSettings market,CancellationToken ct) =>
        {
            var p=await Load(http,store,market,id,version,ct);
            http.Response.Headers["X-QD-Dataset-Sha256"]=p.Descriptor.Manifest.CsvSha256;
            return Results.File(p.Csv,"text/csv; charset=utf-8",$"{id}-{version[..12]}.csv");
        });
        group.MapGet("/{id}/{version}/bundle",async (string id,string version,HttpContext http,IMarketDatasetStore store,MarketDataSettings market,CancellationToken ct) =>
        {
            var p=await Load(http,store,market,id,version,ct);
            using var output=new MemoryStream();
            using (var zip=new ZipArchive(output,ZipArchiveMode.Create,true))
            {
                Write(zip,"descriptor.json",JsonSerializer.SerializeToUtf8Bytes(p.Descriptor,DatasetIdentity.Json));
                Write(zip,"trades.csv",p.Csv); Write(zip,"events.jsonl",p.Events);
            }
            var bytes=output.ToArray();
            http.Response.Headers["X-QD-Dataset-Sha256"]=DatasetIdentity.Sha(bytes);
            return Results.File(bytes,"application/zip",$"{id}-{version[..12]}.zip");
        });
        group.MapGet("/{id}/{version}/replay",async (string id,string version,int? offset,int? limit,HttpContext http,IMarketDatasetStore store,MarketDataSettings market,CancellationToken ct) =>
            Results.Ok(MarketReplay.Page(await Load(http,store,market,id,version,ct),offset??0,limit??100,ct)));
        group.MapGet("/{id}/{version}/bars",async (string id,string version,int? seconds,int? limit,HttpContext http,IMarketDatasetStore store,MarketDataSettings market,CancellationToken ct) =>
            Results.Ok(MarketReplay.Bars(await Load(http,store,market,id,version,ct),seconds??300,limit??1000,ct)));
        // Project-scoped access rechecks attachment ownership and market entitlement at download time.
        group.MapGet("/projects/{projectId:guid}/attachments/{attachmentId:guid}/csv",async (Guid projectId,Guid attachmentId,
            HttpContext http,IResearchDatasetAttachmentService attachments,IMarketDatasetStore store,MarketDataSettings market,CancellationToken ct) =>
        {
            var attachment=await attachments.GetOwnedAsync(Owner(http),projectId,attachmentId,ct);
            if (attachment is null || attachment.Format!=DatasetFormat.Csv) return Error(404,"DATASET_NOT_FOUND");
            var payload=await Load(http,store,market,attachment.DatasetId,attachment.DatasetVersion,ct);
            http.Response.Headers["X-QD-Dataset-Sha256"]=payload.Descriptor.Manifest.CsvSha256;
            return Results.File(payload.Csv,"text/csv; charset=utf-8",attachment.LogicalFileName);
        });
        group.MapGet("/schedules",async (HttpContext http,IMarketDatasetStore store,MarketDatasetSettings settings,
            MarketDataSettings market,MarketCatalogSettings catalog,CancellationToken ct) =>
            Results.Ok(new {items=await store.SchedulesAsync(Owner(http),ct),canSchedule=settings.AllowsIngestion(Owner(http),market,catalog)}));
        group.MapPost("/schedules",async (HttpContext http,IMarketDatasetStore store,MarketDatasetSettings settings,
            MarketDataSettings market,MarketCatalogSettings catalog,CancellationToken ct) =>
        {
            if (!settings.AllowsIngestion(Owner(http),market,catalog)) return Error(403,"INGESTION_NOT_AUTHORIZED");
            if (!http.Request.HasJsonContentType()) return Error(415,"DATASET_CONTENT_TYPE");
            var (body,error)=await ResearchJsonRequestReader.ReadAsync<IngestionRequest>(http,8192,
                bytes=>JsonSerializer.Deserialize<IngestionRequest>(bytes,Strict),
                ()=>Error(400,"INVALID_DATASET_REQUEST"),()=>Error(413,"DATASET_REQUEST_LIMIT"),ct);
            if (error is not null) return error;
            if (body is null) return Error(400,"INVALID_DATASET_REQUEST");
            return Results.Ok(await store.ScheduleAsync(Owner(http),body,ct));
        });
        group.MapDelete("/schedules/{id:guid}",async (Guid id,HttpContext http,IMarketDatasetStore store,CancellationToken ct) =>
            await store.RemoveScheduleAsync(Owner(http),id,ct) ? Results.NoContent() : Error(404,"SCHEDULE_NOT_FOUND"));
        group.MapGet("/diagnostics", (MarketDatasetRuntime runtime,MarketDatasetSettings settings) =>
            Results.Ok(new {metrics=runtime.Snapshot(),settings.IngestionEnabled,settings.MaxDays,settings.MaxRows,
                settings.MaxBytesPerRepresentation,settings.MaxDatasetsPerOwner,settings.MaxStoredBytesPerOwner}));
    }
    private static async Task<DatasetPayload> Load(HttpContext http,IMarketDatasetStore store,MarketDataSettings market,
        string id,string version,CancellationToken ct) =>
        await store.ReadAsync(Owner(http),id,version,market.DeutscheBoerseTermsAccepted,ct) ??
            throw new DatasetFailure("DATASET_NOT_FOUND",404);
    private static void Write(ZipArchive zip,string name,byte[] bytes)
    {
        var entry=zip.CreateEntry(name,CompressionLevel.Fastest);
        entry.LastWriteTime=new DateTimeOffset(1980,1,1,0,0,0,TimeSpan.Zero);
        using var stream=entry.Open(); stream.Write(bytes);
    }
}
