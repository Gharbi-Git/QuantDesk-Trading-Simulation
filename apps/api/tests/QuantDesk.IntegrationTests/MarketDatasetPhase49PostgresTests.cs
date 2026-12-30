using System.Text;
using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.MarketData.Application.Datasets;
using QuantDesk.Modules.MarketData.Domain.Entities;
using QuantDesk.Modules.MarketData.Infrastructure.Persistence;

namespace QuantDesk.IntegrationTests;

public sealed class MarketDatasetPhase49PostgresTests
{
    [Fact]
    public async Task DatasetVersionsAreImmutableOwnerScopedAndRightsAwareAndClaimsAreExclusive()
    {
        await using var db=M03PostgreSqlTestDatabase.CreateContext();
        await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db);
        var cs=db.Database.GetConnectionString()!;
        var owner=Guid.NewGuid(); var other=Guid.NewGuid(); var now=new DateTimeOffset(2026,12,29,12,0,0,TimeSpan.Zero);
        foreach (var id in new[]{owner,other})
        {
            var tag=id.ToString("N");
            var user=new Utilisateur {Id=id,KeycloakSubject="md-"+tag,Username="md_"+tag,
                Email=tag+"@example.invalid",CreatedAtUtc=now.UtcDateTime};
            user.UpdateDisplayName("Dataset test");
            db.Utilisateurs.Add(user);
        }
        await db.SaveChangesAsync();
        var market=new PostgresMarketDatasetStore(cs,new MarketDatasetSettings {MaxDatasetsPerOwner=1});
        try
        {
            var csv=Encoding.UTF8.GetBytes("fixture"); var events=Encoding.UTF8.GetBytes("fixture-event");
            var date=new DateOnly(2026,12,28);
            var day=new DatasetSourceDay(date,"Archived",null,"deutsche-boerse",DayCoverage.Snapshot,1,
                new string('a',64),new string('b',64),now,"fixture",0,7);
            var manifest=new DatasetManifest(1,"XEUR","DE000F4EV1X9",date,date,false,false,
                "ProviderSnapshots",1,DatasetIdentity.Sha(csv),DatasetIdentity.Sha(events),csv.Length,events.Length,[day]);
            var descriptor=new DatasetDescriptor(DatasetIdentity.Id(manifest.Venue,manifest.Isin),
                DatasetIdentity.Version(manifest),now,manifest);
            var payload=new DatasetPayload(descriptor,csv,events);
            var writes=await Task.WhenAll(market.PutAsync(owner,payload,default),market.PutAsync(owner,payload,default));
            Assert.All(writes,d=>Assert.Equal(descriptor.DatasetVersion,d.DatasetVersion));
            Assert.Single(await market.ListAsync(owner,true,0,10,default));
            Assert.Empty(await market.ListAsync(other,true,0,10,default));
            Assert.Empty(await market.ListAsync(owner,false,0,10,default));
            Assert.Null(await market.ReadAsync(other,descriptor.DatasetId,descriptor.DatasetVersion,true,default));
            Assert.Null(await market.ReadAsync(owner,descriptor.DatasetId,descriptor.DatasetVersion,false,default));
            var read=await market.ReadAsync(owner,descriptor.DatasetId,descriptor.DatasetVersion,true,default);
            Assert.NotNull(read); Assert.Equal(csv,read.Csv); Assert.Equal(events,read.Events);
            // Exercise the REAL API resolver and M03 attachment writer (not an authorization stub).
            var project=ResearchProject.Create(owner,"M01 P49 fixture",ResearchProjectTemplate.Blank,now.UtcDateTime);
            db.ResearchProjects.Add(project);await db.SaveChangesAsync();
            using var baseline=new M03ResearchHttpTestFactory(cs);
            using var factory=baseline.WithWebHostBuilder(b=>b.ConfigureTestServices(services=>{
                services.RemoveAll<MarketDataSettings>();services.AddSingleton(new MarketDataSettings
                    {Enabled=true,UsageRightsConfirmed=true,DeutscheBoerseTermsAccepted=true,
                    AllowedOwnerIds=[owner.ToString(),other.ToString()]});
                services.RemoveAll<MarketCatalogSettings>();services.AddSingleton(new MarketCatalogSettings
                    {Enabled=true,ReferenceRightsConfirmed=true});
                services.RemoveAll<MarketDatasetSettings>();services.AddSingleton(new MarketDatasetSettings
                    {Enabled=true,DatasetRightsConfirmed=true});
            }));
            HttpClient Client(Guid id)
            {
                var c=factory.CreateClient(new WebApplicationFactoryClientOptions {AllowAutoRedirect=false,HandleCookies=true});
                c.DefaultRequestHeaders.Add("X-M03-Test-Role","PLAYER");
                c.DefaultRequestHeaders.Add("X-M03-Test-User",id.ToString("D"));
                return c;
            }
            using var player=Client(owner);using var stranger=Client(other);
            var token=await M03ResearchHttpFixture.GetCsrfTokenAsync(player);
            using var attachmentRequest=new HttpRequestMessage(HttpMethod.Post,$"/api/research/projects/{project.Id:D}/dataset-attachments")
            {
                Content=JsonContent.Create(new {datasetId=descriptor.DatasetId,datasetVersion=descriptor.DatasetVersion,alias="market_trades",format="csv"})
            };
            attachmentRequest.Headers.Add("X-CSRF-TOKEN",token);
            using var attached=await player.SendAsync(attachmentRequest);
            Assert.Equal(HttpStatusCode.Created,attached.StatusCode);
            using var attachmentJson=JsonDocument.Parse(await attached.Content.ReadAsStringAsync());
            var attachmentId=attachmentJson.RootElement.GetProperty("id").GetGuid();
            var download=$"/api/market/datasets/projects/{project.Id:D}/attachments/{attachmentId:D}/csv";
            using var permitted=await player.GetAsync(download);
            Assert.Equal(HttpStatusCode.OK,permitted.StatusCode);
            Assert.Equal(csv,await permitted.Content.ReadAsByteArrayAsync());
            Assert.Equal(HttpStatusCode.NotFound,(await stranger.GetAsync(download)).StatusCode);

            var second=manifest with {AllowPartial=true};
            var newer=payload with {Descriptor=descriptor with {Manifest=second,DatasetVersion=DatasetIdentity.Version(second)}};
            Assert.Equal("DATASET_OWNER_QUOTA",(await Assert.ThrowsAsync<DatasetFailure>(()=>market.PutAsync(owner,newer,default))).Code);
            var schedule=await market.ScheduleAsync(owner,new("XEUR","DE000F4EV1X9"),default);
            Assert.False(await market.RemoveScheduleAsync(other,schedule.Id,default));
            var claims=await Task.WhenAll(market.ClaimAsync([owner],default),market.ClaimAsync([owner],default));
            var claim=Assert.Single(claims.OfType<IngestionClaim>());
            Assert.Equal(schedule.Id,claim.Schedule.Id);
            await market.CompleteAsync(claim,"ok",null,default);
            Assert.Equal("ok",Assert.Single(await market.SchedulesAsync(owner,default)).LastStatus);
            Assert.Null(await market.ClaimAsync([owner],default));
        }
        finally
        {
            await using var conn=new NpgsqlConnection(cs); await conn.OpenAsync();
            await using var cleanup=new NpgsqlCommand("""
                DELETE FROM market_data.ingestion_schedule WHERE owner_user_id IN (@owner,@other);
                DELETE FROM market_data.dataset_version WHERE owner_user_id IN (@owner,@other);
                DELETE FROM dataset_attachments WHERE project_id IN (SELECT id FROM research_projects WHERE owner_user_id IN (@owner,@other));
                DELETE FROM research_projects WHERE owner_user_id IN (@owner,@other);
                DELETE FROM utilisateurs WHERE id IN (@owner,@other);
                """,conn);
            cleanup.Parameters.AddWithValue("owner",owner);cleanup.Parameters.AddWithValue("other",other);
            await cleanup.ExecuteNonQueryAsync();
        }
    }
}
