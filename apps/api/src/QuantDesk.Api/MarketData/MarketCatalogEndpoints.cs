using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Npgsql;
using QuantDesk.Api.Research;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Api.MarketData;

internal static class MarketCatalogEndpoints
{
    public static void MapMarketCatalog(this WebApplication app)
    {
        var group = app.MapGroup("/api/market/catalog").RequireAuthorization("PlayerOnly");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var market = http.RequestServices.GetRequiredService<MarketDataSettings>();
            var catalog = http.RequestServices.GetRequiredService<MarketCatalogSettings>();
            if (!market.Enabled || !market.UsageRightsConfirmed || !catalog.Enabled || !catalog.ReferenceRightsConfirmed)
                return Error(404,"MARKET_CATALOG_DISABLED");
            if (!Guid.TryParse(http.User.FindFirst("quantdesk_user_id")?.Value,out var owner) || owner == Guid.Empty ||
                !market.AllowedOwnerIds.Any(s=>Guid.TryParse(s,out var allowed) && allowed==owner))
                return Error(403,"MARKET_DATA_NOT_AUTHORIZED");
            if (HttpMethods.IsPost(http.Request.Method))
            {
                if (!catalog.ImportsEnabled || !catalog.ImportOperatorIds.Any(s=>Guid.TryParse(s,out var allowed) && allowed==owner))
                    return Error(403,"CATALOG_IMPORT_NOT_AUTHORIZED");
                if (!await ResearchRequestSecurity.HasValidCsrfTokenAsync(http,http.RequestServices.GetRequiredService<IAntiforgery>()))
                    return Error(400,"INVALID_CSRF_TOKEN");
            }
            try { return await next(context); }
            catch (ArgumentException ex) { return Results.Json(new { code="INVALID_CATALOG_REQUEST", detail=ex.Message }, statusCode:400); }
            catch (PostgresException ex) when (ex.SqlState=="42P01") { return Error(503,"CATALOG_MIGRATION_REQUIRED"); }
            catch (NpgsqlException) { return Error(503,"CATALOG_STORAGE_UNAVAILABLE"); }
            catch (TimeoutException) { return Error(503,"CATALOG_STORAGE_UNAVAILABLE"); }
        });

        group.MapGet("/instruments",async (string? q,string? venue,string? kind,string? status,
            string? underlyingIsin,string? productCode,DateOnly? expiry,int? offset,int? limit,
            IMarketCatalogStore store,CancellationToken ct) => Results.Ok(await store.SearchAsync(
                CatalogRules.Search(q,venue,kind,status,underlyingIsin,productCode,expiry,offset??0,limit??50),ct)));
        group.MapGet("/instruments/{venue}/{isin}",async (string venue,string isin,IMarketCatalogStore store,CancellationToken ct) =>
        {
            var key = TradeDay.Create(venue,isin,new DateOnly(2000,1,1));
            var rows = await store.FindAsync(key.Venue,key.Isin,ct);
            return rows.Count==0 ? Error(404,"INSTRUMENT_NOT_CATALOGUED") : Results.Ok(new { key.Venue,key.Isin,listings=rows });
        });
        group.MapGet("/options",async (string? underlyingIsin,string? productCode,DateOnly? expiry,string? status,
            int? offset,int? limit,IMarketCatalogStore store,CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(underlyingIsin) && string.IsNullOrWhiteSpace(productCode))
                return Error(400,"OPTION_FILTER_REQUIRED");
            return Results.Ok(await store.SearchAsync(CatalogRules.Search(null,"XEUR","Option",status,underlyingIsin,
                productCode,expiry,offset??0,limit??50),ct));
        });
        group.MapGet("/coverage",async (string venue,string isin,DateOnly? from,DateOnly? to,TimeProvider clock,
            MarketDataSettings market,IMarketCatalogStore store,CancellationToken ct) =>
        {
            var now=clock.GetUtcNow(); var today=DateOnly.FromDateTime(now.UtcDateTime);
            var start=from??today.AddMonths(-1); var end=to??today; CatalogRules.Range(start,end);
            var key=TradeDay.Create(venue,isin,start);
            var evidence=await store.CoverageAsync(key.Venue,key.Isin,start,end,market.DeutscheBoerseTermsAccepted,ct);
            return Results.Ok(CatalogCoveragePlanner.Build(key.Venue,key.Isin,start,end,evidence,now,market));
        });
        group.MapGet("/inventory",async (string? venue,DateOnly? from,DateOnly? to,int? offset,int? limit,
            TimeProvider clock,MarketDataSettings market,IMarketCatalogStore store,CancellationToken ct) =>
        {
            var today=DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var start=from??today.AddMonths(-1); var end=to??today;
            CatalogRules.Range(start,end); CatalogRules.Page(offset??0,limit??50);
            var page=await store.InventoryAsync(start,end,venue is null?null:CatalogRules.Venue(venue),
                offset??0,limit??50,market.DeutscheBoerseTermsAccepted,ct);
            return Results.Ok(new { from=start,to=end,integrityMode="IndexOnly",page.Items,page.Offset,page.Limit,page.HasMore });
        });
        group.MapGet("/imports/{id:guid}",async (Guid id,IMarketCatalogStore store,CancellationToken ct) =>
        {
            var batch=await store.GetImportAsync(id,ct);
            return batch is null ? Error(404,"IMPORT_NOT_FOUND") : Results.Ok(batch);
        });
        group.MapPost("/imports/xetra", (HttpContext http,MarketCatalogSettings settings,IMarketCatalogStore store,
            CatalogImportGate gate,TimeProvider clock,CancellationToken ct) =>
            Import(http,settings,store,gate,clock,"xetra",ct));
        group.MapPost("/imports/eurex", (HttpContext http,MarketCatalogSettings settings,IMarketCatalogStore store,
            CatalogImportGate gate,TimeProvider clock,CancellationToken ct) =>
            Import(http,settings,store,gate,clock,"eurex",ct));
        group.MapPost("/imports/calendar", (HttpContext http,MarketCatalogSettings settings,IMarketCatalogStore store,
            CatalogImportGate gate,TimeProvider clock,CancellationToken ct) =>
            Import(http,settings,store,gate,clock,"calendar",ct));
    }

    private static async Task<IResult> Import(HttpContext http,MarketCatalogSettings settings,IMarketCatalogStore store,
        CatalogImportGate gate,TimeProvider clock,string type,CancellationToken ct)
    {
        var contentType=http.Request.ContentType?.Split(';',2)[0].Trim().ToLowerInvariant();
        if (type=="xetra" ? contentType is not ("text/csv" or "application/octet-stream") : contentType!="application/json")
            return Error(415,"CATALOG_CONTENT_TYPE");
        if (http.Request.ContentLength > settings.MaxImportBytes) return Error(413,"CATALOG_IMPORT_LIMIT");
        if (!await gate.Slot.WaitAsync(0,ct)) return Error(429,"CATALOG_IMPORT_BUSY");
        try
        {
            var limit=http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly:false }) limit.MaxRequestBodySize=settings.MaxImportBytes;
            using var buffer=new MemoryStream();
            var chunk=new byte[64*1024];
            while (true)
            {
                var n=await http.Request.Body.ReadAsync(chunk.AsMemory(),ct);
                if (n==0) break;
                if (buffer.Length+n>settings.MaxImportBytes) return Error(413,"CATALOG_IMPORT_LIMIT");
                buffer.Write(chunk,0,n);
            }
            var bytes=buffer.ToArray();
            var today=DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            var batch=type switch { "xetra"=>CatalogImportParser.Xetra(bytes,today,settings),
                "eurex"=>CatalogImportParser.Eurex(bytes,today,settings),
                _=>CatalogImportParser.Calendar(bytes,today,settings) };
            return Results.Ok(await store.ImportAsync(batch,ct));
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode==413) { return Error(413,"CATALOG_IMPORT_LIMIT"); }
        finally { gate.Slot.Release(); }
    }
    private static IResult Error(int status,string code)=>Results.Json(new {code},statusCode:status);
}

internal sealed class CatalogImportGate : IDisposable
{
    public SemaphoreSlim Slot { get; }=new(1,1);
    public void Dispose()=>Slot.Dispose();
}
