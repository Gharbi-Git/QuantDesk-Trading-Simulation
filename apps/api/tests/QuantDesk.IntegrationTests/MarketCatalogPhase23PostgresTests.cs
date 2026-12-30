using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;
using QuantDesk.Modules.MarketData.Infrastructure.Persistence;

namespace QuantDesk.IntegrationTests;

public sealed class MarketCatalogPhase23PostgresTests
{
    [Fact]
    public async Task CatalogRecordsProvenanceReplayAndCoverageWithoutChangingP1Identity()
    {
        await using var db=M03PostgreSqlTestDatabase.CreateContext();
        await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db);
        var cs=db.Database.GetConnectionString()!;
        var store=new PostgresMarketCatalogStore(cs);
        var isin=SyntheticIsin();
        var unique=Guid.NewGuid().ToString("N");
        var root=Path.Combine(Path.GetTempPath(),"qd-catalog-test-"+unique);
        var today=new DateOnly(2026,12,29);
        var day=TradeDay.Create("XEUR",isin,today.AddDays(-1));
        var now=new DateTimeOffset(2026,12,29,12,0,0,TimeSpan.Zero);
        var batches=new List<Guid>();
        var row=new ReferenceInput("XEUR",isin,unique,"Synthetic test option","SYNTH","Option","EUR",
            "Active",unique.ToUpperInvariant(),null,new DateOnly(2027,3,19),50m,"Call",100m);
        CatalogImportBatch Batch(DateOnly asof,ReferenceInput input)=>new("eurex-contract-upload",asof,
            "Synthetic integration test",Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString("N")))),
            [input],[]);
        try
        {
            var batch=Batch(today,row);
            var first=await store.ImportAsync(batch,default);
            batches.Add(first.ImportId);
            Assert.False(first.Replayed);
            Assert.Equal(1,first.AppliedRows);
            var replay=await store.ImportAsync(batch,default);
            Assert.True(replay.Replayed);
            Assert.Equal(first.ImportId,replay.ImportId);
            var info=await store.GetImportAsync(first.ImportId,default);
            Assert.NotNull(info);
            Assert.Equal(batch.Sha256,info.Sha256);
            var older=await store.ImportAsync(Batch(today.AddDays(-1),row with { Name="Stale name" }),default);
            batches.Add(older.ImportId);
            Assert.Equal(0,older.AppliedRows);
            var page=await store.SearchAsync(CatalogRules.Search(null,"XEUR","Option",null,null,row.ProductCode,null,0,20),default);
            Assert.Equal("Synthetic test option",Assert.Single(page.Items).Name);
            Assert.Equal(first.ImportId,Assert.Single(await store.FindAsync(day.Venue,day.Isin,default)).ImportId);

            await store.RecordOutcomesAsync(day.Venue,day.Isin,
                [new(day.Date,"unavailable",null,null,null,null,null,"PROVIDERS_UNAVAILABLE")],now,default);
            var missing=Assert.Single(await store.CoverageAsync(day.Venue,day.Isin,day.Date,day.Date,true,default));
            Assert.Null(missing.Archive);
            Assert.Equal("unavailable",missing.LastAcquisition!.Status);

            var trade=new MarketTrade("deutsche-boerse","synthetic-trade",day.Venue,"XEUR",day.Isin,"EUR",50m,2m,
                now.AddDays(-1),now,null,null);
            var archiveStore=new ZipTradeArchiveStore(new MarketDataSettings { ArchiveRoot=root },new PostgresArchiveIndex(cs));
            var archive=await archiveStore.PublishAsync(new("deutsche-boerse",day,DayCoverage.Snapshot,now,
                [trade],"Deutsche Börse delayed market data",1,7),default);
            await store.RecordOutcomesAsync(day.Venue,day.Isin,[new(day.Date,"acquired","deutsche-boerse",
                DayCoverage.Snapshot,1,now,archive.Index.ZipSha256,null)],now.AddSeconds(1),default);
            // Older observations cannot overwrite the latest one.
            await store.RecordOutcomesAsync(day.Venue,day.Isin,
                [new(day.Date,"unavailable",null,null,null,null,null,"PROVIDERS_UNAVAILABLE")],now,default);
            var evidence=Assert.Single(await store.CoverageAsync(day.Venue,day.Isin,day.Date,day.Date,true,default));
            Assert.Equal(archive.Index.ZipSha256,evidence.Archive!.ZipSha256);
            Assert.Equal("acquired",evidence.LastAcquisition!.Status);
            Assert.Equal<int?>(1,evidence.Archive.Manifest.ExcludedZeroQuantityRecordCount);
            Assert.Equal<int?>(7,evidence.Archive.Manifest.ExcludedSourcePretradeRecordCount);
            var denied=Assert.Single(await store.CoverageAsync(day.Venue,day.Isin,day.Date,day.Date,false,default));
            Assert.Null(denied.Archive);
            Assert.Null(denied.LastAcquisition);
            var inventory=await store.InventoryAsync(day.Date,day.Date,"XEUR",0,100,true,default);
            Assert.Contains(inventory.Items,x=>x.Isin==isin && x.IndexedDays==1 && x.IndexedTradeCount==1);
            var hidden=await store.InventoryAsync(day.Date,day.Date,"XEUR",0,100,false,default);
            Assert.DoesNotContain(hidden.Items,x=>x.Isin==isin);
            Assert.NotNull(await archiveStore.ReadAsync(day,default));

            // Far-future synthetic calendar date; do not overwrite prior calendar evidence.
            var calendarDate=new DateOnly(2199,1,1).AddDays(Random.Shared.Next(0,365));
            var priorCalendar=Assert.Single(await store.CoverageAsync(day.Venue,day.Isin,calendarDate,calendarDate,true,default));
            Assert.Null(priorCalendar.Calendar);
            var calendarBatch=new CatalogImportBatch("calendar-upload",today,"Synthetic calendar integration test",
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(unique))),[],
                [new("XEUR",calendarDate,"Closed","Synthetic closure")]);
            var calendarResult=await store.ImportAsync(calendarBatch,default);
            batches.Add(calendarResult.ImportId);
            var calendar=Assert.Single(await store.CoverageAsync(day.Venue,day.Isin,calendarDate,calendarDate,true,default));
            Assert.Equal("Closed",calendar.Calendar!.Status);
            Assert.Equal("Synthetic calendar integration test",calendar.Calendar.SourceReference);
        }
        finally
        {
            // Only the random synthetic fixture keys created by this test may be removed.
            await using var connection=new NpgsqlConnection(cs);
            await connection.OpenAsync();
            await using var cleanup=new NpgsqlCommand("""
                DELETE FROM market_data.trade_day_observation WHERE venue='XEUR' AND isin=@isin;
                DELETE FROM market_data.trade_day_cache WHERE venue='XEUR' AND isin=@isin;
                DELETE FROM market_data.reference_listing WHERE venue='XEUR' AND isin=@isin AND listing_id=@listing;
                DELETE FROM market_data.venue_calendar WHERE import_id=ANY(@ids);
                DELETE FROM market_data.catalog_import_batch WHERE id=ANY(@ids);
                """,connection);
            cleanup.Parameters.AddWithValue("isin",isin);
            cleanup.Parameters.AddWithValue("listing",unique);
            cleanup.Parameters.AddWithValue("ids",NpgsqlDbType.Array|NpgsqlDbType.Uuid,batches.ToArray());
            await cleanup.ExecuteNonQueryAsync();
            if (Directory.Exists(root)) Directory.Delete(root,true);
        }
    }

    private static string SyntheticIsin()
    {
        var prefix="ZZ"+Guid.NewGuid().ToString("N")[..9].ToUpperInvariant();
        for (var i=0;i<10;i++)
        {
            try { return TradeDay.Create("XEUR",prefix+i.ToString(System.Globalization.CultureInfo.InvariantCulture),new(2026,12,28)).Isin; }
            catch (ArgumentException) { }
        }
        throw new InvalidOperationException("Synthetic fixture checksum failed.");
    }
}
