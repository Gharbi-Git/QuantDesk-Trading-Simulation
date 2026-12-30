using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Datasets;
using QuantDesk.Modules.MarketData.Application.UseCases;

namespace QuantDesk.IntegrationTests;

public sealed class MarketDatasetPhase49HttpTests
{
    [Fact]
    public async Task DatasetsDefaultDisabledAndEnforceAllowlistAndCsrfBeforeWork()
    {
        await using var db=M03PostgreSqlTestDatabase.CreateContext();
        await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db);
        using var baseline=new M03ResearchHttpTestFactory(db.Database.GetConnectionString()!);
        var owner=Guid.NewGuid();
        using var factory=baseline.WithWebHostBuilder(b=>b.ConfigureTestServices(s=>{
            s.RemoveAll<MarketDataSettings>();s.AddSingleton(new MarketDataSettings
                {Enabled=true,UsageRightsConfirmed=true,AllowedOwnerIds=[owner.ToString()]});
            s.RemoveAll<MarketCatalogSettings>();s.AddSingleton(new MarketCatalogSettings
                {Enabled=true,ReferenceRightsConfirmed=true});
            s.RemoveAll<MarketDatasetSettings>();s.AddSingleton(new MarketDatasetSettings
                {Enabled=true,DatasetRightsConfirmed=true});
        }));
        HttpClient Client(WebApplicationFactory<Program> f,Guid? id)
        {
            var c=f.CreateClient(new WebApplicationFactoryClientOptions {AllowAutoRedirect=false,HandleCookies=true});
            if(id is not null){c.DefaultRequestHeaders.Add("X-M03-Test-Role","PLAYER");c.DefaultRequestHeaders.Add("X-M03-Test-User",id.Value.ToString("D"));}
            return c;
        }
        using var disabled=Client(baseline,owner);
        using var anonymous=Client(factory,null);
        using var stranger=Client(factory,Guid.NewGuid());
        using var permitted=Client(factory,owner);
        const string path="/api/market/datasets";
        Assert.Equal(HttpStatusCode.NotFound,(await disabled.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await permitted.GetAsync(path+"/diagnostics")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await permitted.PostAsJsonAsync(path,new {venue="XETR"})).StatusCode);
        var token=await M03ResearchHttpFixture.GetCsrfTokenAsync(permitted);
        using var request=new HttpRequestMessage(HttpMethod.Post,path+"/schedules") {Content=JsonContent.Create(new {venue="XETR",isin="DE0007164600"})};
        request.Headers.Add("X-CSRF-TOKEN",token);
        Assert.Equal(HttpStatusCode.Forbidden,(await permitted.SendAsync(request)).StatusCode);
    }
}
