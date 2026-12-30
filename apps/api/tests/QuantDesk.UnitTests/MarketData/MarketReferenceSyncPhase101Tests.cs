using QuantDesk.Modules.MarketData.Application.Explorer;

namespace QuantDesk.UnitTests.MarketData;

public sealed class MarketReferenceSyncPhase101Tests
{
    private const string Csv = "/resource/blob/1528/0123456789abcdef0123456789abcdef/data/t7-xetr-allTradableInstruments.csv";

    [Fact]
    public void ExplicitScopeIsOrderIndependentAndAllIsSeparate()
    {
        var a = new MarketExplorerSettings { EurexProductCodes = ["SAP", "ALV"] };
        var b = new MarketExplorerSettings { EurexProductCodes = ["ALV", "SAP", "SAP"] };
        Assert.Equal(ReferenceSyncRules.Scope(a), ReferenceSyncRules.Scope(b));
        Assert.NotEqual(ReferenceSyncRules.Scope(a), ReferenceSyncRules.Scope(new() { EurexProductCodes = ["SAP"] }));
        Assert.Equal("all-stock-options", ReferenceSyncRules.Scope(new() { AllEquityOptionProducts = true }));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(7, 60)]
    [InlineData(30, 60)]
    public void RetryBackoffIsBounded(int failures, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), ReferenceSyncRules.RetryDelay(failures));

    [Fact]
    public void OfficialLinkUsesCurrentResourceHash()
    {
        var expected = new Uri(XetraReferenceDiscovery.LandingPage, Csv);
        Assert.Equal(expected, XetraReferenceDiscovery.Find($"<a href='{Csv}'>Download</a>"));
        Assert.Equal(expected, XetraReferenceDiscovery.Find($"<a href=\"{expected}\">Download</a><a href='{Csv}'>Download</a>"));
    }

    [Fact]
    public void RejectsMissingAmbiguousAndUnsafeLinks()
    {
        foreach (var html in new[] {
            "<a href='https://evil.example" + Csv + "'>bad</a>",
            "<a href='http://www.cashmarket.deutsche-boerse.com" + Csv + "'>bad</a>",
            "<a href='" + Csv + "?x=1'>bad</a>",
            "<a href='" + Csv.Replace("xetr", "xfra") + "'>bad</a>",
            "<a data-href='" + Csv + "'>not a download</a>",
            "<a href='" + Csv + "'>a</a><a href='" + Csv.Replace("1528", "1234") + "'>b</a>"
        }) Assert.Throws<ArgumentException>(() => XetraReferenceDiscovery.Find(html));
    }

    [Fact]
    public void SyncLimitsAreValidatedEvenWhenDisabled()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new MarketExplorerSettings { BacklogIntervalSeconds = 0 }.Validate(new(), new()));
        Assert.Throws<InvalidOperationException>(() =>
            new MarketExplorerSettings { DiscoveryRefreshMinutes = 1 }.Validate(new(), new()));
    }
}
