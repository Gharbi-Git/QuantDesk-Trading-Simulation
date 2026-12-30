using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Npgsql;
using QuantDesk.Api.Research;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Datasets;
using QuantDesk.Modules.MarketData.Application.UseCases;

namespace QuantDesk.Api.MarketData;

// A persisted-operation GraphQL endpoint: deliberately no arbitrary query execution,
// aliases, fragments, batching or introspection. JSON is an opaque custom scalar.
public static class MarketSdkEndpoints
{
    public const string Search = "query MarketSearch($input: MarketSearchInput!) { marketSearch(input: $input) }";
    public const string Coverage = "query MarketCoverage($input: MarketCoverageInput!) { marketCoverage(input: $input) }";
    public const string Dataset = "query MarketDataset($input: MarketDatasetLookup!) { marketDataset(input: $input) }";
    public const string Prepare = "mutation PrepareMarketDataset($input: PrepareMarketDatasetInput!) { prepareMarketDataset(input: $input) }";
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive=false, UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true, AllowDuplicateProperties=false, MaxDepth=10
    };
    private sealed record Variables(JsonElement Input);
    private sealed record Envelope(string Query, string OperationName, Variables Variables);
    private static IResult Error(string code,int status=200) =>
        Results.Json(new { errors=new[]{new {message=code,extensions=new {code}}}},statusCode:status);
    private static T Input<T>(Envelope body) where T:class =>
        body.Variables.Input.Deserialize<T>(Strict) ?? throw new JsonException();
    public static void MapMarketSdk(this WebApplication app)
    {
        app.MapGet("/api/market/sdk/capabilities",(HttpContext http,Guid? projectId,MarketSdkSettings sdk,MarketDatasetSettings settings,
            MarketDataSettings market,MarketCatalogSettings catalog,QuantDesk.Modules.StrategyRegistry.Application.Execution.ResearchAssignmentAcceptanceOptions assignment)=>
        {
            http.Response.Headers.CacheControl="no-store";
            var owner=Guid.TryParse(http.User.FindFirst("quantdesk_user_id")?.Value,out var id)?id:Guid.Empty;
            return Results.Ok(new {enabled=sdk.Enabled&&settings.Allows(owner,market,catalog),
                automaticAcquisition=sdk.Enabled&&sdk.AutomaticAcquisitionEnabled&&settings.Allows(owner,market,catalog),
                nativeBinding=sdk.Enabled&&assignment.EnableMarketDatasets&&projectId is { } project&&assignment.AllowsProject(project)&&settings.Allows(owner,market,catalog),
                maxNativeBytes=QuantDesk.Modules.StrategyRegistry.Application.Execution.MarketExecutionDatasetRules.MaxBytes,
                maxNativeCount=QuantDesk.Modules.StrategyRegistry.Application.Execution.MarketExecutionDatasetRules.MaxCount});
        }).RequireAuthorization("PlayerOnly");
        app.MapPost("/api/market/graphql",async (HttpContext http,IAntiforgery csrf,MarketSdkSettings sdk,
            MarketDatasetSettings settings,MarketDataSettings market,MarketCatalogSettings catalogSettings,
            IMarketCatalogStore catalog,IMarketDatasetStore store,MarketDatasetPreparation preparation,MarketDatasetRuntime runtime,
            TimeProvider clock,CancellationToken ct)=>
        {
            http.Response.Headers.CacheControl="no-store";
            if (!sdk.Enabled) return Error("MARKET_SDK_DISABLED",404);
            if (!Guid.TryParse(http.User.FindFirst("quantdesk_user_id")?.Value,out var owner)||!settings.Allows(owner,market,catalogSettings))
                return Error("MARKET_SDK_NOT_AUTHORIZED",403);
            if (!http.Request.HasJsonContentType()) return Error("JSON_REQUIRED",415);
            if (!await ResearchRequestSecurity.HasValidCsrfTokenAsync(http,csrf)) return Error("INVALID_CSRF_TOKEN",400);
            var (body,error)=await ResearchJsonRequestReader.ReadAsync<Envelope>(http,16*1024,
                bytes=>JsonSerializer.Deserialize<Envelope>(bytes,Strict),()=>Error("INVALID_GRAPHQL_REQUEST",400),
                ()=>Error("GRAPHQL_REQUEST_LIMIT",413),ct);
            if(error is not null)return error;
            if(body is null||body.Variables is null||body.Query is null||body.Variables.Input.ValueKind!=JsonValueKind.Object)
                return Error("INVALID_GRAPHQL_REQUEST",400);
            if(!await runtime.Work.WaitAsync(0,ct))return Error("MARKET_SDK_BUSY",429);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(120));
            var token=deadline.Token;
            try
            {
                object? result; string field;
                switch(body.OperationName,body.Query)
                {
                    case ("MarketSearch",Search):
                        var s=Input<MarketSearchInput>(body);
                        result=await catalog.SearchAsync(CatalogRules.Search(s.Query,s.Venue,s.Kind,s.Status,s.UnderlyingIsin,s.ProductCode,s.Expiry,s.Offset,s.Limit),token);
                        field="marketSearch";break;
                    case ("MarketCoverage",Coverage):
                        var c=Input<MarketCoverageInput>(body);
                        CatalogRules.Range(c.From,c.To);
                        var venue=CatalogRules.Venue(c.Venue);var isin=CatalogRules.Isin(c.Isin);
                        result=CatalogCoveragePlanner.Build(venue,isin,c.From,c.To,await catalog.CoverageAsync(venue,isin,c.From,c.To,market.DeutscheBoerseTermsAccepted,token),clock.GetUtcNow(),market);
                        field="marketCoverage";break;
                    case ("MarketDataset",Dataset):
                        var d=Input<MarketDatasetLookup>(body);
                        if(!DatasetIdentity.Valid(d.DatasetId,d.Version))return Error("INVALID_DATASET_ID");
                        result=await store.FindAsync(owner,d.DatasetId,d.Version,market.DeutscheBoerseTermsAccepted,token);
                        if(result is null)return Error("DATASET_NOT_FOUND");
                        field="marketDataset";break;
                    case ("PrepareMarketDataset",Prepare):
                        result=await preparation.PrepareAsync(owner,Input<PrepareMarketDataset>(body),token);
                        field="prepareMarketDataset";break;
                    default:return Error("GRAPHQL_OPERATION_NOT_REGISTERED",400);
                }
                runtime.Record(true);
                return Results.Json(new {data=new Dictionary<string,object?>{{field,result}}},DatasetIdentity.Json);
            }
            catch(DatasetFailure e){runtime.Record(false);return Error(e.Code);}
            catch(ArgumentException){runtime.Record(false);return Error("INVALID_GRAPHQL_VARIABLES");}
            catch(JsonException){runtime.Record(false);return Error("INVALID_GRAPHQL_VARIABLES");}
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){runtime.Record(false);return Error("PREPARATION_TIMEOUT");}
            catch(NpgsqlException){runtime.Record(false);return Error("MARKET_STORAGE_UNAVAILABLE");}
            catch(IOException){runtime.Record(false);return Error("SOURCE_ARCHIVE_UNVERIFIED");}
            finally{runtime.Work.Release();}
        }).RequireAuthorization("PlayerOnly");
    }
}
