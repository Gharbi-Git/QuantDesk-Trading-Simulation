using System.Text.Json;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Explorer;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.UnitTests.MarketData;

public sealed class MarketExplorerPhase10Tests
{
    [Fact]
    public void DisabledDefaultsAndExplicitRights()
    {
        new MarketExplorerSettings().Validate(new(),new());
        Assert.Throws<InvalidOperationException>(() => new MarketExplorerSettings {Enabled=true}.Validate(new(),new()));
        Assert.Throws<InvalidOperationException>(() => new MarketExplorerSettings {ResolverEnabled=true}.Validate(new(),new()));
        Assert.Throws<InvalidOperationException>(() => new MarketExplorerSettings {LogosEnabled=true}.Validate(new(),new()));
        var owner=Guid.NewGuid().ToString();
        var market=new MarketDataSettings {Enabled=true,UsageRightsConfirmed=true,SparceroApiKey="test",AllowedOwnerIds=[owner]};
        var catalog=new MarketCatalogSettings {Enabled=true,ReferenceRightsConfirmed=true,ImportsEnabled=true,ImportOperatorIds=[owner]};
        var ok=new MarketExplorerSettings {Enabled=true,ResolverEnabled=true,ResolverRightsConfirmed=true,
          ReferenceSyncEnabled=true,SyncOperatorIds=[owner],XetraCsvUrl="https://www.cashmarket.deutsche-boerse.com/data/instruments.csv"};
        ok.Validate(market,catalog);
        Assert.True(ok.CanSync(Guid.Parse(owner)));
        Assert.False(ok.CanSync(Guid.NewGuid()));
        ok.SyncOperatorIds=[Guid.NewGuid().ToString()];
        Assert.Throws<InvalidOperationException>(()=>ok.Validate(market,catalog));
    }
    [Theory]
    [InlineData("http://www.xetra.com/file.csv")]
    [InlineData("https://www.xetra.com.evil.example/file.csv")]
    [InlineData("https://user@www.xetra.com/file.csv")]
    [InlineData("https://www.xetra.com:444/file.csv")]
    [InlineData("https://www.xetra.com/file.csv?redirect=evil")]
    [InlineData("https://127.0.0.1/secret.csv")]
    public void RejectsUnsafeReferenceUrls(string url) =>
        Assert.Throws<InvalidOperationException>(()=>ExplorerRules.XetraUri(url));

    [Fact]
    public void MapperNeverInventsOfficialListingsOrCrossVenueAvailability()
    {
        using var doc=JsonDocument.Parse("""
        {
          "isin":"US0378331005",
          "resolved":{"name":"APPLE INC","ticker":"AAPL","security_type":"Common Stock","market_sector":"Equity"},
          "tickers":[{"mic":"XETA","operating_mic":"XETR","ticker":"APC","name":"Apple Inc.","currency":"EUR","type":"CS"},
                     {"mic":"XPAR","operating_mic":"XPAR","ticker":"APPLE","name":"Apple Inc.","currency":"EUR","type":"CS"},
                     {"mic":"XETR","operating_mic":"XETR","ticker":"APC","name":"Apple Inc.","currency":"EUR","type":"CS"}]
        }
        """);
        var rows=ExplorerRules.ParseMapper(doc.RootElement);
        Assert.Equal(2,rows.Count);
        Assert.All(rows,r=>{Assert.Null(r.ListingId);Assert.False(r.Catalogued);Assert.Equal("NotChecked",r.CoverageStatus);});
        Assert.True(rows.Single(x=>x.Venue=="XETR").AcquisitionSupported);
        Assert.False(rows.Single(x=>x.Venue=="XPAR").AcquisitionSupported);
        Assert.Equal("APC",rows.Single(x=>x.Venue=="XETR").Symbol);
    }
    [Fact]
    public void ContractLogoUsesUnderlyingAndPreservesIdentity()
    {
        var official=new ReferenceListing("XEUR","DE000F4EV1X9","real-id","SAP contract","SAP","Option","EUR","Unknown",
            "SAP","DE0007164600",new(2027,1,15),150m,"Call",100m,new(2026,12,29),"eurex-contract-upload",Guid.NewGuid());
        var x=ExplorerListing.Official(official);
        Assert.Equal("DE0007164600",x.LogoIsin);
        Assert.Equal("real-id",x.ListingId);
        Assert.Equal(150m,x.Strike);
        Assert.True(x.Catalogued);
    }
    [Theory]
    [InlineData("..","ticker")]
    [InlineData("SAP/../","ticker")]
    [InlineData("https://example.com","ticker")]
    [InlineData("ab","name")]
    [InlineData("DE0007164601","isin")]
    public void RejectsInvalidResolverInput(string input,string mode) =>
        Assert.Throws<ArgumentException>(()=>ExplorerRules.SafeSearch(input,mode));
    [Fact]
    public void OnlySmallSquarePngAccepted()
    {
        Assert.False(ExplorerRules.IsPng("<svg onload='evil()'/>"u8.ToArray()));
        Assert.False(ExplorerRules.IsPng(new byte[131073]));
        byte[] png=new byte[33];
        byte[] header=[137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,0,64,0,0,0,64];
        header.CopyTo(png,0);
        Assert.True(ExplorerRules.IsPng(png));
        png[23]=65;
        Assert.False(ExplorerRules.IsPng(png));
    }
}
