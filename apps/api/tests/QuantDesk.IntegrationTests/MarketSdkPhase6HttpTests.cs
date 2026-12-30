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

public sealed class MarketSdkPhase6HttpTests
{
    [Fact]
    public async Task GraphqlRequiresFeatureOwnerCsrfAndRegisteredOperation()
    {
        await using var db=M03PostgreSqlTestDatabase.CreateContext();
        await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db);
        using var baseline=new M03ResearchHttpTestFactory(db.Database.GetConnectionString()!);
        var owner=Guid.NewGuid();
        using var factory=baseline.WithWebHostBuilder(b=>b.ConfigureTestServices(s=>{
            s.RemoveAll<MarketDataSettings>();s.AddSingleton(new MarketDataSettings
                {Enabled=true,UsageRightsConfirmed=true,AllowedOwnerIds=[owner.ToString()]});
            s.RemoveAll<MarketCatalogSettings>();s.AddSingleton(new MarketCatalogSettings {Enabled=true,ReferenceRightsConfirmed=true});
            s.RemoveAll<MarketDatasetSettings>();s.AddSingleton(new MarketDatasetSettings {Enabled=true,DatasetRightsConfirmed=true});
            s.RemoveAll<MarketSdkSettings>();s.AddSingleton(new MarketSdkSettings {Enabled=true});
        }));
        HttpClient Client(WebApplicationFactory<Program> f, Guid? id)
        {
            var c=f.CreateClient(new WebApplicationFactoryClientOptions {AllowAutoRedirect=false,HandleCookies=true});
            if(id is not null){c.DefaultRequestHeaders.Add("X-M03-Test-Role","PLAYER");c.DefaultRequestHeaders.Add("X-M03-Test-User",id.Value.ToString("D"));}
            return c;
        }
        using var disabled=Client(baseline,owner);
        using var anonymous=Client(factory,null);
        using var stranger=Client(factory,Guid.NewGuid());
        using var permitted=Client(factory,owner);
        const string path="/api/market/graphql";
        var body=new {query="query Unregistered { __typename }",operationName="Unregistered",variables=new {input=new {}}};
        Assert.Equal(HttpStatusCode.NotFound,(await disabled.PostAsJsonAsync(path,body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.PostAsJsonAsync(path,body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await stranger.PostAsJsonAsync(path,body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await permitted.PostAsJsonAsync(path,body)).StatusCode);
        var token=await M03ResearchHttpFixture.GetCsrfTokenAsync(permitted);
        using var request=new HttpRequestMessage(HttpMethod.Post,path) {Content=JsonContent.Create(body)};
        request.Headers.Add("X-CSRF-TOKEN",token);
        using var result=await permitted.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest,result.StatusCode);
        Assert.Contains("GRAPHQL_OPERATION_NOT_REGISTERED",await result.Content.ReadAsStringAsync());
    }
}
