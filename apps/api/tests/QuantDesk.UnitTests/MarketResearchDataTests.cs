using System.Text.Json;
using QuantDesk.Modules.MarketIntelligence;
namespace QuantDesk.UnitTests;
public sealed class MarketResearchDataTests
{
    static readonly DateOnly Today=new(2026,12,4);
    [Fact] public void Old_cache_without_fundamentals_remains_valid()
    {
        var value=JsonSerializer.Deserialize<MarketSnapshot>("""{"series":[],"news":[],"options":[]}""",global::QuantDesk.Modules.MarketIntelligence.MarketData.Json)!;
        Assert.Empty(global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(value,Today).Fundamentals);
    }
    [Fact] public void Crypto_uses_completed_days_and_preserves_missing_volume()
    {
        using var doc=JsonDocument.Parse("""{"Meta Data":{"2. Digital Currency Code":"BTC","4. Market Code":"USD"},"Time Series (Digital Currency Daily)":{"2026-12-04":{"1. open":"100","2. high":"110","3. low":"90","4. close":"105"},"2026-12-03":{"1a. open (USD)":"100","2a. high (USD)":"110","3a. low (USD)":"90","4a. close (USD)":"101"}}}""");
        var s=Assert.Single(MarketResearchData.ParseCrypto(doc.RootElement,"BTC","Bitcoin",Today).Series);
        Assert.Equal("Crypto",s.Kind); Assert.Equal("BTC/USD",s.Symbol); var b=Assert.Single(s.Bars); Assert.Equal(101m,b.Close); Assert.Null(b.Volume);
        Assert.Throws<FormatException>(()=>MarketResearchData.ParseCrypto(doc.RootElement,"ETH","Ethereum",Today));
    }
    [Fact] public void Fundamentals_distinguish_missing_values_and_periods()
    {
        using var doc=JsonDocument.Parse("""{"symbol":"AAPL","annualReports":[{"fiscalDateEnding":"2025-09-30","reportedCurrency":"USD","totalRevenue":"1000","grossProfit":"None","netIncome":"0"}],"quarterlyReports":[]}""");
        var report=Assert.Single(MarketResearchData.ParseFundamentals(doc.RootElement,"AAPL","NASDAQ","INCOME_STATEMENT",Today).Fundamentals);
        Assert.Equal("Annual",report.Period);Assert.Equal(1000m,report.Values["totalRevenue"]);Assert.Null(report.Values["grossProfit"]);Assert.Equal(0m,report.Values["netIncome"]);
        Assert.Throws<FormatException>(()=>MarketResearchData.ParseFundamentals(doc.RootElement,"MSFT","NASDAQ","INCOME_STATEMENT",Today));
    }
    [Fact] public void Overview_quota_error_is_not_success()
    {
        using var doc=JsonDocument.Parse("""{"Information":"Quota exhausted"}""");
        Assert.Throws<FormatException>(()=>MarketResearchData.ParseFundamentals(doc.RootElement,"AAPL","NASDAQ","OVERVIEW",Today));
    }
    [Fact] public void Bvmt_rejects_wrong_exchange_and_invalid_bar()
    {
        var series=new InstrumentSeries("BVMT","TEST","Synthetic unit test only","Tunisia","Equity","TND",null,"Unit test","https://example.org/","Unadjusted",[new(Today,100,102,98,101,null)]);
        Assert.Single(MarketResearchData.ValidateBvmt(new([series],[],[]),Today).Series);
        Assert.Throws<FormatException>(()=>MarketResearchData.ValidateBvmt(new([series with {Exchange="NASDAQ"}],[],[]),Today));
        Assert.Throws<FormatException>(()=>MarketResearchData.ValidateBvmt(new([series with {Bars=[new(Today,100,90,80,100,null)]}],[],[]),Today));
    }
}
