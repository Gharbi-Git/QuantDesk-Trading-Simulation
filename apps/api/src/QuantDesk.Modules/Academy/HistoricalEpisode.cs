namespace QuantDesk.Modules.Academy;

// Real Treasury par yields; fictional zero-coupon exposure valued with a flat yield proxy.
public sealed record YieldObservation(string Date,decimal YieldPercent);
public sealed record EpisodePoint(string Date,decimal YieldPercent,decimal Value);
public sealed record EpisodeComparison(int Exposure,EpisodePoint[] Points,decimal FinalReturnPercent,decimal SnapshotDrawdownPercent);
public static class HistoricalEpisode
{
    public const string Id="treasury-2022-v1";
    public const decimal Capital=100000m;
    private static readonly YieldObservation[] History=[new("2022-01-03",1.63m),new("2022-06-10",3.15m),new("2022-10-24",4.25m)];
    public static YieldObservation Initial=>History[0];
    public static EpisodeComparison Compare(int exposure)
    {
        if(exposure is not (0 or 50 or 100))throw new ArgumentException("Choose 0%, 50% or 100% bond exposure.");
        var initial=DateOnly.ParseExact(Initial.Date,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        var p0=100.0/Math.Pow(1+(double)Initial.YieldPercent/100,10);
        var points=History.Select(o=>{
            var elapsed=(DateOnly.ParseExact(o.Date,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture).DayNumber-initial.DayNumber)/365.0;
            var p=100.0/Math.Pow(1+(double)o.YieldPercent/100,10-elapsed);
            var value=Capital*(100-exposure)/100+Capital*exposure/100*(decimal)(p/p0);
            return new EpisodePoint(o.Date,o.YieldPercent,Math.Round(value,2,MidpointRounding.AwayFromZero));
        }).ToArray();
        decimal peak=Capital,drawdown=0;foreach(var point in points){peak=Math.Max(peak,point.Value);drawdown=Math.Max(drawdown,100*(peak-point.Value)/peak);}
        return new(exposure,points,Math.Round(100*(points[^1].Value/Capital-1),4),Math.Round(drawdown,4));
    }
}
