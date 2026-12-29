using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.IntegrationTests;

public sealed class MarketCatalogPhase23HttpTests
{
    [Fact]
    public async Task CatalogEnforcesSeparateOperatorAllowlistAndCsrf()
    {
        await using var db=M03PostgreSqlTestDatabase.CreateContext();
        await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db);
        using var baseFactory=new M03ResearchHttpTestFactory(db.Database.GetConnectionString()!);
        var op=Guid.NewGuid(); var reader=Guid.NewGuid();
        var store=new SpyCatalogStore();
        using var factory=baseFactory.WithWebHostBuilder(builder=>builder.ConfigureTestServices(services=>
        {
            services.RemoveAll<MarketDataSettings>();
            services.AddSingleton(new MarketDataSettings { Enabled=true,UsageRightsConfirmed=true,
                AllowedOwnerIds=[op.ToString(),reader.ToString()] });
            services.RemoveAll<MarketCatalogSettings>();
            services.AddSingleton(new MarketCatalogSettings { Enabled=true,ReferenceRightsConfirmed=true,
                ImportsEnabled=true,ImportOperatorIds=[op.ToString()] });
            services.RemoveAll<IMarketCatalogStore>();
            services.AddSingleton<IMarketCatalogStore>(store);
        }));
        HttpClient Client(Guid? id)
        {
            var client=factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect=false,HandleCookies=true });
            if (id is not null)
            {
                client.DefaultRequestHeaders.Add("X-M03-Test-Role","PLAYER");
                client.DefaultRequestHeaders.Add("X-M03-Test-User",id.Value.ToString("D"));
            }
            return client;
        }
        using var anon=Client(null);
        using var stranger=Client(Guid.NewGuid());
        using var permitted=Client(reader);
        using var importer=Client(op);
        const string search="/api/market/catalog/instruments";
        const string import="/api/market/catalog/imports/calendar";
        using (var response=await anon.GetAsync(search))
            Assert.Equal(HttpStatusCode.Unauthorized,response.StatusCode);
        using (var response=await stranger.GetAsync(search))
            Assert.Equal(HttpStatusCode.Forbidden,response.StatusCode);
        using (var response=await permitted.GetAsync(search))
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var today=DateOnly.FromDateTime(DateTime.UtcNow);
        var fixture=new CalendarImportInput(today,"Synthetic HTTP test",[new("XETR",today,"Unknown")]);
        using (var response=await permitted.PostAsJsonAsync(import,fixture))
            Assert.Equal(HttpStatusCode.Forbidden,response.StatusCode);
        using (var response=await importer.PostAsJsonAsync(import,fixture))
            Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
        Assert.Equal(0,store.ImportCalls);
        var token=await M03ResearchHttpFixture.GetCsrfTokenAsync(importer);
        using var request=new HttpRequestMessage(HttpMethod.Post,import) { Content=JsonContent.Create(fixture) };
        request.Headers.Add("X-CSRF-TOKEN",token);
        using (var response=await importer.SendAsync(request))
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        Assert.Equal(1,store.ImportCalls);
    }

    private sealed class SpyCatalogStore:IMarketCatalogStore
    {
        public int ImportCalls { get; private set; }
        public Task<CatalogImportResult> ImportAsync(CatalogImportBatch batch,CancellationToken ct)
        {
            ImportCalls++;
            return Task.FromResult(new CatalogImportResult(Guid.NewGuid(),batch.Source,batch.SourceAsOf,batch.Sha256,1,1,false));
        }
        public Task<CatalogPage<ReferenceListing>> SearchAsync(CatalogSearch search,CancellationToken ct)
            =>Task.FromResult(new CatalogPage<ReferenceListing>([],search.Offset,search.Limit,false));
        public Task<CatalogImportInfo?> GetImportAsync(Guid id,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ReferenceListing>> FindAsync(string venue,string isin,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<CoverageEvidence>> CoverageAsync(string venue,string isin,DateOnly from,DateOnly to,bool allowDirect,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CatalogPage<ArchiveInventory>> InventoryAsync(DateOnly from,DateOnly to,string? venue,int offset,int limit,bool allowDirect,CancellationToken ct)=>throw new NotSupportedException();
        public Task RecordOutcomesAsync(string venue,string isin,IReadOnlyList<DaySummary> days,DateTimeOffset observedAtUtc,CancellationToken ct)=>throw new NotSupportedException();
    }
}
