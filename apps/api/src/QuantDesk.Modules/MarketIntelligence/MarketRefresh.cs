using System.Text.Json;
namespace QuantDesk.Modules.MarketIntelligence;

public static class MarketRefresh
{
    // Conservative publication windows, not an exchange holiday calendar or live status.
    private static (TimeZoneInfo Zone, int Hour, int Minute) Window(string exchange)
    {
        var (iana,windows,hour,minute)=exchange switch {
            "NASDAQ" or "NYSE" or "NYSE ARCA" or "TSX" => ("America/New_York","Eastern Standard Time",17,30),
            "XETRA" => ("Europe/Berlin","W. Europe Standard Time",18,30),
            "BSE" => ("Asia/Kolkata","India Standard Time",16,30),
            "SSE" => ("Asia/Shanghai","China Standard Time",16,0),
            "FX" => ("Etc/UTC","UTC",0,30),
            _ => throw new ArgumentOutOfRangeException(nameof(exchange))
        };
        TimeZoneInfo zone;
        try { zone=TimeZoneInfo.FindSystemTimeZoneById(iana); }
        catch(TimeZoneNotFoundException) { zone=TimeZoneInfo.FindSystemTimeZoneById(windows); }
        return (zone,hour,minute);
    }
    public static DateTimeOffset LatestSlot(string exchange,DateTimeOffset now)
    {
        var (zone,hour,minute)=Window(exchange);
        var local=TimeZoneInfo.ConvertTime(now,zone);
        var date=local.Date;
        var candidate=date.AddHours(hour).AddMinutes(minute);
        if(local.DateTime<candidate) candidate=candidate.AddDays(-1);
        while((exchange=="FX"?candidate.AddDays(-1):candidate).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) candidate=candidate.AddDays(-1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(candidate,zone));
    }
    public static DateOnly SessionDate(string exchange,DateTimeOffset slot) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot,Window(exchange).Zone).DateTime.AddDays(exchange=="FX"?-1:0));
    public static MarketSnapshot ParseCoinbase(JsonElement root,string symbol,string name,DateTimeOffset end)
    {
        if(root.ValueKind!=JsonValueKind.Array || root.GetArrayLength()>300 || end.Offset!=TimeSpan.Zero || end.Ticks%TimeSpan.TicksPerHour!=0) throw new FormatException("Invalid Coinbase candle response.");
        var bars=new List<DailyBar>();
        foreach(var row in root.EnumerateArray()) {
            if(row.ValueKind!=JsonValueKind.Array || row.GetArrayLength()!=6) throw new FormatException("Invalid Coinbase candle.");
            var time=DateTimeOffset.FromUnixTimeSeconds(row[0].GetInt64());
            if(time.Ticks%TimeSpan.TicksPerHour!=0) throw new FormatException("Unaligned Coinbase candle.");
            if(time>=end || time<end.AddHours(-240)) continue; // Current incomplete candle and extra leading buckets excluded.
            bars.Add(new DailyBar(DateOnly.FromDateTime(time.UtcDateTime),row[3].GetDecimal(),row[2].GetDecimal(),row[1].GetDecimal(),row[4].GetDecimal(),row[5].GetDecimal()){TimeUtc=time});
        }
        return MarketData.Validate(new([new InstrumentSeries("COINBASE",symbol+"/USD",name,"Worldwide","Crypto","USD",null,"Coinbase Exchange","https://api.exchange.coinbase.com/","Unadjusted",bars.ToArray()){Interval="1h"}],[],[]),DateOnly.FromDateTime(end.UtcDateTime));
    }
}
