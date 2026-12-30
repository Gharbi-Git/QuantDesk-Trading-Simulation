using System.Text.Json;
using QuantDesk.Modules.MarketIntelligence;

namespace QuantDesk.UnitTests;
public sealed class MarketDataTests
{
    static readonly DateOnly Day = new(2026,12,4);
    [Fact] public void Daily_series_is_sorted_and_missing_volume_is_not_zero()
    {
        using var json=JsonDocument.Parse("""{"Time Series (Daily)":{"2026-12-04":{"1. open":"101","2. high":"103","3. low":"100","4. close":"102"},"2026-12-03":{"1. open":"99","2. high":"101","3. low":"98","4. close":"100","5. volume":"200"}}}""");
        var result=global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseDaily(json.RootElement,"TEST","TEST","Test","USD","Equity","Time Series (Daily)"),Day);
        Assert.Equal(100m,result.Series[0].Bars[0].Close);
        Assert.Equal(102m,result.Series[0].Bars[1].Close);
        Assert.Null(result.Series[0].Bars[1].Volume);
    }
    [Fact] public void Quota_response_is_not_a_price_series()
    {
        using var doc=JsonDocument.Parse("""{"Information":"quota exhausted"}""");
        Assert.Throws<KeyNotFoundException>(()=>global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseDaily(doc.RootElement,"TEST","TEST","Test","USD","Equity","Time Series (Daily)"));
    }
    [Fact] public void Invalid_bar_or_non_web_link_is_rejected()
    {
        var series=new InstrumentSeries("TEST","TEST","Test","Tunisia","Equity","TND",null,"Test","https://example.org/","Unadjusted",[new(Day,100,90,80,100,null)]);
        Assert.Throws<FormatException>(()=>global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(new([series],[],[]),Day));
        Assert.False(global::QuantDesk.Modules.MarketIntelligence.MarketData.IsWebUrl("javascript:alert(1)"));
        Assert.False(global::QuantDesk.Modules.MarketIntelligence.MarketData.IsWebUrl("https://user:pass@example.org/"));
    }
    [Fact] public void Gdelt_deduplicates_and_marks_index_time()
    {
        using var doc=JsonDocument.Parse("""{"articles":[{"title":"Test","url":"https://example.org/news","domain":"example.org","seendate":"20261204T100000Z","language":"French"},{"title":"Test","url":"https://example.org/news","domain":"example.org","seendate":"20261204T100000Z","language":"French"}]}""");
        var news=Assert.Single(global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseGdelt(doc.RootElement,"Tunisia"),Day).News);
        Assert.Equal("Indexed",news.TimeKind);Assert.Equal("Tunisia",news.Region);
    }
    [Fact] public void Option_missing_greeks_remain_missing()
    {
        using var doc=JsonDocument.Parse("""{"data":[{"symbol":"TEST","contractID":"TEST-C","date":"2026-12-04","expiration":"2026-12-18","type":"call","strike":"100","bid":"0","ask":"1"}]}""");
        var option=Assert.Single(global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseOptions(doc.RootElement,"TEST"),Day).Options);
        Assert.Equal(0m,option.Bid);Assert.Null(option.Delta);Assert.Equal("Call",option.Right);
    }
    [Fact] public void Institutional_feed_deduplicates_and_does_not_invent_dates()
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""
            <rss version="2.0"><channel><item><title>Policy statement</title><link>https://example.org/a</link><pubDate>Fri, 04 Dec 2026 10:00:00 GMT</pubDate></item><item><title>Undated</title><link>https://example.org/b</link></item><item><title>Duplicate</title><link>https://example.org/a</link><pubDate>Fri, 04 Dec 2026 10:00:00 GMT</pubDate></item></channel></rss>
            """));
        var news=Assert.Single(global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseInstitutionalNews(stream,"Institution"),Day).News);
        Assert.Equal("Published",news.TimeKind);Assert.Equal("Institution",news.Publisher);
    }
    [Fact] public void Institutional_feed_rejects_dtd()
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE rss [<!ENTITY x SYSTEM 'file:///secret'>]><rss><channel>&x;</channel></rss>"));
        Assert.Throws<System.Xml.XmlException>(()=>global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseInstitutionalNews(stream,"Institution"));
    }
}
