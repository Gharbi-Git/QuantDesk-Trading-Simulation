using System.Text;
using System.Text.Json;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;
using Microsoft.Extensions.Logging.Abstractions;

namespace QuantDesk.UnitTests.MarketData;

public sealed class MarketCatalogPhase23Tests
{
    private static readonly DateOnly Today = new(2026,12,29);
    private static readonly DateTimeOffset Now = new(2026,12,29,12,0,0,TimeSpan.Zero);
    private static readonly MarketCatalogSettings Settings = new();
    private const string Header = """
        Market: XETR
        Date Last Update: 28.12.2026
        Instrument ID;Product Status;Instrument Status;Instrument;ISIN;Mnemonic;MIC Code;Instrument Type;Currency;Product ID
        """;
    private static string Row(string id="101",string name="Test equity",string currency="EUR",string isin="DE0007164600")
        => $"{id};Active;Active;\"{name}\";{isin};TST;XETR;CS;{currency};42";
    private static byte[] Csv(params string[] rows)=>Encoding.UTF8.GetBytes(Header+"\n"+string.Join("\n",rows));
    private static byte[] Json<T>(T value)=>JsonSerializer.SerializeToUtf8Bytes(value,new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static ReferenceInput Option()=>new("XEUR","ZZ0000000016","synthetic-option-1","Synthetic option","TEST",
        "Option","EUR","Active","SYNTH","DE000A0F5UH1",new DateOnly(2027,3,19),42m,"Call",100m);
    private static byte[] Eurex(params ReferenceInput[] rows)=>Json(new ReferenceImportInput(Today,"Synthetic fixture only",rows));

    [Fact]
    public void XetraUsesHeaderNamesQuotedFieldsMultipleListingsAndSourceDate()
    {
        var bytes=Csv(Row(name:"Test; quoted equity"),Row("102",currency:"USD"),Row(name:"Test; quoted equity"));
        var parsed=CatalogImportParser.Xetra(bytes,Today,Settings);
        Assert.Equal("xetra-csv-upload",parsed.Source);
        Assert.Equal(new DateOnly(2026,12,28),parsed.SourceAsOf);
        Assert.Equal(2,parsed.Instruments.Count);
        Assert.Equal("Test; quoted equity",parsed.Instruments[0].Name);
        Assert.Equal("Equity",parsed.Instruments[0].Kind);
        Assert.Equal("USD",parsed.Instruments[1].Currency);
        Assert.Equal(64,parsed.Sha256.Length);
        Assert.Equal(parsed.Sha256,CatalogImportParser.Xetra(bytes,Today,Settings).Sha256);
    }

    [Fact]
    public void XetraAcceptsLiveSplitPreambleAndHeaderOrderWithoutChangingSourceHash()
    {
        // Real header layout, with a synthetic listing and unrelated extra columns.
        const string csv = "Market:;XETR\r\nDate Last Update:;29.12.2026\r\n" +
            "Product Status;Instrument Status;Instrument;ISIN;Product ID;Instrument ID;WKN;Mnemonic;MIC Code;Instrument Type;Currency\r\n" +
            "Active;Active;Synthetic listing;DE0007164600;42;101;;TST;XETR;CS;EUR\r\n";
        var bytes=Encoding.UTF8.GetBytes(csv);
        var parsed=CatalogImportParser.Xetra(bytes,Today,Settings);
        Assert.Equal(Today,parsed.SourceAsOf);
        var row=Assert.Single(parsed.Instruments);
        Assert.Equal("101",row.ListingId);
        Assert.Equal("42",row.ProductCode);
        Assert.Equal("Synthetic listing",row.Name);
        Assert.Equal("Equity",row.Kind);
        Assert.Equal("EUR",row.Currency);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),parsed.Sha256);
    }

    [Theory]
    [InlineData("Market: XETR;XFRA", "Date Last Update:;29.12.2026")]
    [InlineData("Market:;XETR;XFRA", "Date Last Update:;29.12.2026")]
    [InlineData("Market:;;XETR", "Date Last Update:;29.12.2026")]
    [InlineData("Market:;XFRA", "Date Last Update:;29.12.2026")]
    [InlineData("Market:;XETR", "Date Last Update: 28.12.2026;29.12.2026")]
    [InlineData("Market:;XETR", "Date Last Update:;30.12.2026")]
    [InlineData("Market:;XETR", "Date Last Update:;")]
    public void XetraSplitPreambleRejectsAmbiguousOrInvalidValues(string market,string date)
    {
        var csv=(Header+"\n"+Row()).Replace("Market: XETR",market)
            .Replace("Date Last Update: 28.12.2026",date);
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Xetra(Encoding.UTF8.GetBytes(csv),Today,Settings));
    }

    [Theory]
    [InlineData("bad-is-in")]
    [InlineData("DE0007164601")]
    public void XetraRejectsInvalidIsin(string isin)
        => Assert.Throws<ArgumentException>(()=>CatalogImportParser.Xetra(Csv(Row(isin:isin)),Today,Settings));

    [Fact]
    public void XetraRejectsConflictsTruncatedRowsAndWrongMarket()
    {
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Xetra(Csv(Row(),Row(currency:"USD")),Today,Settings));
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Xetra(Csv("1;Active"),Today,Settings));
        var wrong=Encoding.UTF8.GetBytes((Header+"\n"+Row()).Replace("Market: XETR","Market: XFRA"));
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Xetra(wrong,Today,Settings));
    }

    [Fact]
    public void XetraRejectsFutureDateAndEnforcesLimits()
    {
        var future=Encoding.UTF8.GetBytes((Header+"\n"+Row()).Replace("28.12.2026","30.12.2026"));
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Xetra(future,Today,Settings));
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Xetra(Csv(Row(),Row("2")),Today,new(){MaxImportRows=1}));
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Xetra(Csv(Row()),Today,new(){MaxImportBytes=5}));
    }

    [Fact]
    public void EurexPreservesExactContractFields()
    {
        var row=Assert.Single(CatalogImportParser.Eurex(Eurex(Option()),Today,Settings).Instruments);
        Assert.Equal("XEUR",row.Venue);
        Assert.Equal("SYNTH",row.ProductCode);
        Assert.Equal("Call",row.OptionRight);
        Assert.Equal<decimal?>(42m,row.Strike);
        Assert.Equal<decimal?>(100m,row.ContractMultiplier);
        Assert.Equal<DateOnly?>(new DateOnly(2027,3,19),row.Expiry);
    }

    [Fact]
    public void EurexRejectsIncompleteOptionsAndProductOnlyRows()
    {
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Eurex(Eurex(Option() with { Expiry=null }),Today,Settings));
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Eurex(Eurex(Option() with { Strike=null }),Today,Settings));
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Eurex(Eurex(Option() with { OptionRight=null }),Today,Settings));
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Eurex(Eurex(Option() with { Venue="XETR" }),Today,Settings));
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Eurex(Eurex(Option() with { Kind="Other", Strike=null, OptionRight=null }),Today,Settings));
    }

    [Fact]
    public void CalendarRequiresExplicitEvidenceAndRejectsConflicts()
    {
        var closed=new CalendarInput("XETR",new(2026,12,25),"closed","Synthetic calendar observation");
        var input=new CalendarImportInput(Today,"Synthetic calendar fixture",[closed]);
        var parsed=CatalogImportParser.Calendar(Json(input),Today,Settings);
        Assert.Equal("Closed",Assert.Single(parsed.Days).Status);
        Assert.Equal("calendar-upload",parsed.Source);
        Assert.Throws<ArgumentException>(()=>CatalogImportParser.Calendar(Json(input with
        { Days=[closed,closed with { Status="Open" }] }),Today,Settings));
    }

    [Fact]
    public void SearchOptionsAndRangeAreBounded()
    {
        var filter=CatalogRules.Search("sap","xetr","equity","active",null,null,null,0,50);
        Assert.Equal("XETR",filter.Venue);
        Assert.Equal("Equity",filter.Kind);
        Assert.Throws<ArgumentException>(()=>CatalogRules.Search(null,null,null,null,null,null,null,0,101));
        Assert.Throws<ArgumentException>(()=>CatalogRules.Range(Today,Today.AddDays(366)));
        Assert.Throws<ArgumentException>(()=>CatalogRules.Range(Today,Today.AddDays(-1)));
    }

    [Fact]
    public void CoverageDistinguishesIndexFromVerifiedArchiveAndClosureFromAbsence()
    {
        var from=Today.AddDays(-4);
        var day=TradeDay.Create("XETR","DE0007164600",from);
        var manifest=new TradeArchiveManifest(1,day,"sparcero",DayCoverage.Snapshot,Now,1,new string('a',64),"fixture");
        var index=new ArchiveIndex("not-exposed.zip",new string('b',64),manifest);
        var days=new CoverageEvidence[]
        {
            new(from,index,false,new("Closed","Calendar is advisory",Today,"fixture"),null),
            new(from.AddDays(1),null,false,new("Closed",null,Today,"fixture"),null),
            new(from.AddDays(2),null,false,null,new("unavailable","PROVIDERS_UNAVAILABLE",null,null,Now)),
            new(from.AddDays(3),null,true,null,null)
        };
        var result=CatalogCoveragePlanner.Build(day.Venue,day.Isin,from,Today,days,Now,new());
        Assert.Equal("IndexOnly",result.IntegrityMode);
        Assert.Equal(new[]{"IndexedSnapshot","Missing","Unavailable","IndexInvalid","Missing"},result.Days.Select(d=>d.State));
        Assert.Equal(new[]{"ReadIndexed","ReviewClosedSession","Retry","ReviewIndex","Acquire"},result.Days.Select(d=>d.RecommendedAction));
        Assert.Equal("Closed",result.Days[0].CalendarStatus);
        Assert.Equal("Unknown",result.Days[4].CalendarStatus);
        Assert.DoesNotContain("not-exposed.zip",JsonSerializer.Serialize(result));
    }

    [Fact]
    public void CoverageUsesP1RefreshWindowAndDoesNotAcquireFutureOrOldMissingDays()
    {
        var old=Today.AddMonths(-1).AddDays(-1);
        var day=TradeDay.Create("XETR","DE0007164600",Today.AddDays(-1));
        var manifest=new TradeArchiveManifest(1,day,"deutsche-boerse",DayCoverage.Partial,Now.AddMinutes(-5),
            1,new string('a',64),"fixture",1,7);
        var result=CatalogCoveragePlanner.Build(day.Venue,day.Isin,old,Today.AddDays(1),
            [new(day.Date,new("fixture",new string('b',64),manifest),false,null,null)],Now,new());
        Assert.Equal("OutsideWindow",result.Days[0].RecommendedAction);
        var partial=Assert.Single(result.Days,d=>d.Date==day.Date);
        Assert.Equal("Refresh",partial.RecommendedAction);
        Assert.Equal<int?>(1,partial.ExcludedZeroQuantityRecordCount);
        Assert.Equal<int?>(7,partial.ExcludedSourcePretradeRecordCount);
        Assert.Equal("Future",result.Days[^1].RecommendedAction);
    }

    [Fact]
    public void ImportSettingsFailClosed()
    {
        Assert.Throws<InvalidOperationException>(()=>new MarketCatalogSettings { Enabled=true }.Validate());
        Assert.Throws<InvalidOperationException>(()=>new MarketCatalogSettings
        { Enabled=true,ReferenceRightsConfirmed=true,ImportsEnabled=true }.Validate());
        new MarketCatalogSettings().Validate();
    }

    [Fact]
    public async Task ObservationFailureDoesNotReplaceSuccessfulAcquisition()
    {
        var day=TradeDay.Create("XETR","DE0007164600",Today);
        var manifest=new TradeArchiveManifest(1,day,"sparcero",DayCoverage.Snapshot,Now,1,new string('a',64),"fixture");
        var archive=new TradeArchive(new ArchiveIndex("fixture",new string('b',64),manifest),[1,2,3]);
        var result=new DayAcquisition("acquired",archive,null);
        var reader=new CatalogObservingTradeReader(new StubReader(result),new FailingStore(),
            new FixedClock(),NullLogger<CatalogObservingTradeReader>.Instance);
        Assert.Equal(result,await reader.GetOrAcquireAsync(day,default));
    }

    private sealed class FixedClock:TimeProvider { public override DateTimeOffset GetUtcNow()=>Now; }
    private sealed class StubReader(DayAcquisition result):IMarketTradeReader
    {
        public Task<TradeArchive?> ReadAsync(TradeDay day,CancellationToken ct)=>Task.FromResult(result.Archive);
        public Task<DayAcquisition> GetOrAcquireAsync(TradeDay day,CancellationToken ct)=>Task.FromResult(result);
        public Task<IReadOnlyList<DaySummary>> BackfillAsync(string venue,string isin,DateOnly from,DateOnly to,CancellationToken ct)
            =>throw new NotSupportedException();
    }
    private sealed class FailingStore:IMarketCatalogStore
    {
        public Task RecordOutcomesAsync(string venue,string isin,IReadOnlyList<DaySummary> days,DateTimeOffset observedAtUtc,CancellationToken ct)
            =>Task.FromException(new CatalogObservationException(new IOException("synthetic")));
        public Task<CatalogImportResult> ImportAsync(CatalogImportBatch batch,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CatalogImportInfo?> GetImportAsync(Guid id,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CatalogPage<ReferenceListing>> SearchAsync(CatalogSearch search,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ReferenceListing>> FindAsync(string venue,string isin,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<CoverageEvidence>> CoverageAsync(string venue,string isin,DateOnly from,DateOnly to,bool allowDirect,CancellationToken ct)=>throw new NotSupportedException();
        public Task<CatalogPage<ArchiveInventory>> InventoryAsync(DateOnly from,DateOnly to,string? venue,int offset,int limit,bool allowDirect,CancellationToken ct)=>throw new NotSupportedException();
    }
}
