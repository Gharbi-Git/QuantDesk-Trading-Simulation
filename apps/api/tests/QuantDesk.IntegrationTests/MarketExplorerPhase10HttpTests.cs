using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Explorer;
using QuantDesk.Modules.MarketData.Application.UseCases;

namespace QuantDesk.IntegrationTests;

public sealed class MarketExplorerPhase10HttpTests
{
    [Fact]
    public async Task ExplorerGatesOwnerAndSyncAndDoesNotRequireOnlineProvider()
    {
        await using var db=M03PostgreSqlTestDatabase.CreateContext();
        await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db);
        using var baseline=new M03ResearchHttpTestFactory(db.Database.GetConnectionString()!);
        var owner=Guid.NewGuid();
        using var factory=baseline.WithWebHostBuilder(b=>b.ConfigureTestServices(s=>{
            s.RemoveAll<MarketDataSettings>();s.AddSingleton(new MarketDataSettings
                {Enabled=true,UsageRightsConfirmed=true,AllowedOwnerIds=[owner.ToString()]});
            s.RemoveAll<MarketCatalogSettings>();s.AddSingleton(new MarketCatalogSettings {Enabled=true,ReferenceRightsConfirmed=true});
            s.RemoveAll<MarketExplorerSettings>();s.AddSingleton(new MarketExplorerSettings {Enabled=true});
        }));
        HttpClient Client(WebApplicationFactory<Program> f, Guid? id)
        {
            var c=f.CreateClient(new WebApplicationFactoryClientOptions {AllowAutoRedirect=false,HandleCookies=true});
            if(id is not null){c.DefaultRequestHeaders.Add("X-M03-Test-Role","PLAYER");c.DefaultRequestHeaders.Add("X-M03-Test-User",id.Value.ToString("D"));}
            return c;
        }
        using var off=Client(baseline,owner);
        using var anonymous=Client(factory,null);
        using var unauthorized=Client(factory,Guid.NewGuid());
        using var allowed=Client(factory,owner);
        const string path="/api/market/explorer";
        Assert.Equal(HttpStatusCode.NotFound,(await off.GetAsync(path+"/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.GetAsync(path+"/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await unauthorized.GetAsync(path+"/capabilities")).StatusCode);
        using var result=await allowed.GetAsync(path+"/capabilities");
        result.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync());
        Assert.False(doc.RootElement.GetProperty("resolver").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("logos").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("canSync").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound,(await allowed.GetAsync(path+"/resolve?mode=isin&q=DE0007164600")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await allowed.GetAsync(path+"/logos/DE0007164600")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await allowed.PostAsync(path+"/sync",null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await allowed.GetAsync(path+"/catalog?limit=101")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await allowed.GetAsync(path+"/resolve?mode=ticker&q=..")).StatusCode);
    }
}
