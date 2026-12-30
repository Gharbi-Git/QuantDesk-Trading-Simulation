using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Datasets;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;
using QuantDesk.Modules.MarketData.Infrastructure.Persistence;

namespace QuantDesk.UnitTests.MarketData;

public sealed class MarketDatasetPhase49Tests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"qd-dataset-"+Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now=new(2026,12,29,12,0,0,TimeSpan.Zero);
    private static readonly TradeDay Day=TradeDay.Create("XETR","DE0007164600",new(2026,12,28));
    private readonly MemoryIndex index=new();
    private MarketDataSettings Settings=>new() { ArchiveRoot=root, DeutscheBoerseTermsAccepted=true };
private async Task<(MarketDatasetBuilder Builder, Reader Reader)> Fixture(
    DayCoverage coverage = DayCoverage.Snapshot,
    MarketDatasetSettings? limits = null,
    string executionVenue = "XETA",
    string provider = "sparcero")
    {
        var store=new ZipTradeArchiveStore(Settings,index);
        var rows = new[]
{
    new MarketTrade(
        provider, "b", "XETR", executionVenue,
        Day.Isin, "EUR", 12m, 2m,
        Now.AddDays(-1), Now, null, null),

    new MarketTrade(
        provider, "a", "XETR", executionVenue,
        Day.Isin, "EUR", 10m, 3m,
        Now.AddDays(-1), Now, null, null)
};

await store.PublishAsync(
    new(provider, Day, coverage, Now, rows, "fixture"),
    default);
        var reader=new Reader(store);
        return (new(reader,new StubCatalog(index),Settings,limits??new(),new Clock()),reader);
    }
    [Fact]
    public async Task IdenticalVerifiedInputsYieldSameDatasetAndReplayOrder()
    {
        var (builder,reader)=await Fixture();
        var request=new DatasetRequest(Day.Venue,Day.Isin,Day.Date,Day.Date);
        var first=await builder.BuildAsync(request,default);
        var second=await builder.BuildAsync(request,default);
        Assert.Equal(first.Descriptor.DatasetVersion,second.Descriptor.DatasetVersion);
        Assert.Equal(first.Csv,second.Csv); Assert.Equal(0,reader.Acquisitions);
        Assert.True(DatasetIdentity.Valid(first.Descriptor.DatasetId,first.Descriptor.DatasetVersion));
        var page=MarketReplay.Page(first,0,1,default);
        Assert.True(page.HasMore); Assert.Equal(1,page.NextOffset);
        Assert.Equal("a",Assert.Single(page.Events).Trade.TradeId);
        var next=MarketReplay.Page(first,page.NextOffset,1,default);
        Assert.False(next.HasMore); Assert.Equal("b",Assert.Single(next.Events).Trade.TradeId);
        Assert.Equal(0L,Assert.Single(next.Events).ElapsedTicks);
        var bar=Assert.Single(MarketReplay.Bars(first,60,10,default));
        Assert.Equal(10m,bar.Open); Assert.Equal(12m,bar.Close); Assert.Equal(10m,bar.Low);
        Assert.Equal(12m,bar.High); Assert.Equal(5m,bar.Volume);
        first.Csv[0]^=1;
        Assert.Equal("DATASET_INTEGRITY_FAILED",Assert.Throws<DatasetFailure>(()=>MarketReplay.Page(first,0,1,default)).Code);
    }
    [Fact]
    public async Task MissingAndPartialRequireExplicitOptIn()
    {
        var (builder,_)=await Fixture(DayCoverage.Partial);
        var request=new DatasetRequest(Day.Venue,Day.Isin,Day.Date,Day.Date);
        Assert.Equal("DATASET_PARTIAL_DAY",(await Assert.ThrowsAsync<DatasetFailure>(()=>builder.BuildAsync(request,default))).Code);
        var extended=request with { From=Day.Date.AddDays(-1), AllowPartial=true };
        Assert.Equal("DATASET_MISSING_DAY",(await Assert.ThrowsAsync<DatasetFailure>(()=>builder.BuildAsync(extended,default))).Code);
        var result=await builder.BuildAsync(extended with {AllowMissing=true},default);
        Assert.Equal("GapsOrPartial",result.Descriptor.Manifest.Completeness);
        Assert.Equal("Missing",result.Descriptor.Manifest.Days[0].State);
    }
    [Fact]
    public async Task LimitsPreventUnboundedWork()
    {
        var (builder,_)=await Fixture(limits:new MarketDatasetSettings { MaxRows=1 });
        var request=new DatasetRequest(Day.Venue,Day.Isin,Day.Date,Day.Date);
        Assert.Equal("DATASET_ROW_LIMIT",(await Assert.ThrowsAsync<DatasetFailure>(()=>builder.BuildAsync(request,default))).Code);
        await Assert.ThrowsAsync<ArgumentException>(()=>builder.BuildAsync(request with {To=Day.Date.AddDays(1)},default));
    }
    [Fact]
    public void SettingsFailClosed()
    {
        Assert.Throws<InvalidOperationException>(()=>new MarketDatasetSettings { Enabled=true }.Validate(new(),new()));
        Assert.Throws<InvalidOperationException>(()=>new MarketDatasetSettings { IngestionEnabled=true }.Validate(new(),new()));
        new MarketDatasetSettings().Validate(new(),new());
    }
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    private sealed class Clock:TimeProvider {public override DateTimeOffset GetUtcNow()=>Now;}
    private sealed class MemoryIndex:IArchiveIndex
    {
        public ArchiveIndex? Value;
        public Task<ArchiveIndex?> ReadAsync(TradeDay d,CancellationToken ct)=>Task.FromResult(Value?.Manifest.Day==d?Value:null);
        public Task WriteAsync(TradeDay d,ArchiveIndex i,CancellationToken ct){Value=i;return Task.CompletedTask;}
    }
    private sealed class Reader(ITradeArchiveStore store):IMarketTradeReader
    {
        public int Acquisitions;
        public Task<TradeArchive?> ReadAsync(TradeDay d,CancellationToken ct)=>store.ReadAsync(d,ct);
        public Task<DayAcquisition> GetOrAcquireAsync(TradeDay d,CancellationToken ct){Acquisitions++;throw new InvalidOperationException();}
        public Task<IReadOnlyList<DaySummary>> BackfillAsync(string v,string i,DateOnly f,DateOnly t,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class StubCatalog(MemoryIndex index):IMarketCatalogStore
    {
        public Task<IReadOnlyList<CoverageEvidence>> CoverageAsync(string v,string i,DateOnly from,DateOnly to,bool direct,CancellationToken ct)=>
            Task.FromResult<IReadOnlyList<CoverageEvidence>>(Enumerable.Range(0,to.DayNumber-from.DayNumber+1).Select(n=>
            {var day=from.AddDays(n);return new CoverageEvidence(day,index.Value?.Manifest.Day.Date==day?index.Value:null,false,null,null);}).ToArray());
        public Task<CatalogImportResult> ImportAsync(CatalogImportBatch b,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CatalogImportInfo?> GetImportAsync(Guid id,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CatalogPage<ReferenceListing>> SearchAsync(CatalogSearch s,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ReferenceListing>> FindAsync(string v,string i,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CatalogPage<ArchiveInventory>> InventoryAsync(DateOnly f,DateOnly t,string? v,int o,int l,bool a,CancellationToken ct)=>throw new NotSupportedException();
        public Task RecordOutcomesAsync(string v,string i,IReadOnlyList<DaySummary> d,DateTimeOffset n,CancellationToken ct)=>throw new NotSupportedException();
    }
    [Fact]
public async Task SparceroSegmentMicIsPreserved()
{
    var (builder, _) = await Fixture(executionVenue: "XEMA");

    var request = new DatasetRequest(
        Day.Venue, Day.Isin, Day.Date, Day.Date);

    var result = await builder.BuildAsync(request, default);

    Assert.Equal(2, result.Descriptor.Manifest.TradeCount);

    var replay = MarketReplay.Page(result, 0, 10, default);

    Assert.All(replay.Events, e =>
        Assert.Equal("XEMA", e.Trade.ExecutionVenue));
}

[Theory]
[InlineData("sparcero", "BAD!")]
[InlineData("sparcero", "ABC")]
[InlineData("deutsche-boerse", "XEMA")]
public async Task InvalidProviderExecutionVenueIsRejected(
    string provider,
    string executionVenue)
{
    var (builder, _) = await Fixture(
        executionVenue: executionVenue,
        provider: provider);

    var request = new DatasetRequest(
        Day.Venue, Day.Isin, Day.Date, Day.Date);

    var error = await Assert.ThrowsAsync<DatasetFailure>(
        () => builder.BuildAsync(request, default));

    Assert.Equal("SOURCE_ARCHIVE_UNVERIFIED", error.Code);
}
}
