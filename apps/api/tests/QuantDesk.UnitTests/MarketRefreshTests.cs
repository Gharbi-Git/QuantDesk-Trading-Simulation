using System.Text.Json;
using QuantDesk.Modules.MarketIntelligence;
namespace QuantDesk.UnitTests;
public sealed class MarketRefreshTests
{
    [Fact] public void Us_refresh_uses_exchange_local_time_and_skips_weekends()
    {
        var before=DateTimeOffset.Parse("2026-12-04T20:00:00Z");
        Assert.Equal(new DateOnly(2026,12,3),MarketRefresh.SessionDate("NASDAQ",MarketRefresh.LatestSlot("NASDAQ",before)));
        var after=DateTimeOffset.Parse("2026-12-04T22:31:00Z");
        Assert.Equal(DateTimeOffset.Parse("2026-12-04T22:30:00Z"),MarketRefresh.LatestSlot("NASDAQ",after));
        Assert.Equal(new DateOnly(2026,12,4),MarketRefresh.SessionDate("NASDAQ",MarketRefresh.LatestSlot("NASDAQ",after.AddDays(2))));
        Assert.Equal(DateTimeOffset.Parse("2026-07-10T21:30:00Z"),MarketRefresh.LatestSlot("NASDAQ",DateTimeOffset.Parse("2026-07-10T22:00:00Z")));
    }
    [Fact] public void Fx_window_does_not_claim_incomplete_utc_day()
    {
        Assert.Equal(new DateOnly(2026,12,3),MarketRefresh.SessionDate("FX",MarketRefresh.LatestSlot("FX",DateTimeOffset.Parse("2026-12-04T20:00:00Z"))));
        Assert.Equal(new DateOnly(2026,12,4),MarketRefresh.SessionDate("FX",MarketRefresh.LatestSlot("FX",DateTimeOffset.Parse("2026-12-07T20:00:00Z"))));
    }
    [Fact] public void Coinbase_parses_completed_ohlcv_without_collapsing_same_day_bars()
    {
        var end=DateTimeOffset.Parse("2025-01-01T03:00:00Z");
        using var doc=JsonDocument.Parse("[[1735696800,99,103,100,102,1.5],[1735693200,90,110,95,100,2],[1735694000,90,110,95,100,2]]");
        Assert.Throws<FormatException>(()=>MarketRefresh.ParseCoinbase(doc.RootElement,"BTC","Bitcoin",end));
        using var valid=JsonDocument.Parse("[[1735696800,99,103,100,102,1.5],[1735693200,90,110,95,100,2],[1735700400,99,105,102,103,3]]");
        var series=Assert.Single(MarketRefresh.ParseCoinbase(valid.RootElement,"BTC","Bitcoin",end).Series);
        Assert.Equal("1h",series.Interval);Assert.Equal(2,series.Bars.Length);Assert.Equal(100m,series.Bars[0].Close);Assert.Equal(102m,series.Bars[1].Close);Assert.Equal(1.5m,series.Bars[1].Volume);
    }
    [Fact] public void Only_bvmt_indices_accept_close_only_observations()
    {
        var today=new DateOnly(2025,1,1);
        var index=new InstrumentSeries("BVMT","TEST","Synthetic test index","Tunisia","Index","TND",null,"Test","https://example.org/","Provider reported",[new(today,null,null,null,100,null)]);
        Assert.Null(Assert.Single(Assert.Single(global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(new([index],[],[]),today).Series).Bars).Open);
        Assert.Throws<FormatException>(()=>global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(new([index with {Kind="Equity"}],[],[]),today));
        Assert.Throws<FormatException>(()=>global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(new([index with {Bars=[new(today,100,null,null,100,null)]}],[],[]),today));
    }
}
