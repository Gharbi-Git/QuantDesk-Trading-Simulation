namespace QuantDesk.Modules.Arena.Application;

public sealed record ArenaRiskFill(Guid ExecutionId, Guid Buyer, Guid Seller, long Quantity, decimal Price, long ExecutedTicks);
public sealed record ArenaEquityPoint(long UtcTicks, long MarkUnits, decimal Cash, long Shares, decimal Equity);
public sealed record ArenaRiskMetrics(decimal TotalReturn, decimal MaximumDrawdown, int FullPeriods,
    double? PeriodVolatility, double? PeriodSharpe);
public sealed record ArenaPlayerRisk(Guid CompetitorId, Guid AccountId, ArenaEquityPoint[] Points, ArenaRiskMetrics Metrics);

/// <summary>Retrospective, long-only, single instrument, fee-free replay. Sampling is at the end
/// of each market interval (exclusive cutoff), with an initial pre-trade point and final cutoff.
/// The possibly shorter final interval contributes to return/drawdown, not periodic risk statistics.</summary>
public static class ArenaRiskAnalytics
{
    public const string Version = "arena-sampled-risk-v1";
    public static ArenaRiskMetrics Metrics(IReadOnlyList<ArenaEquityPoint> points, long intervalTicks)
    {
        if(points.Count < 2 || intervalTicks <= 0 || points.Any(p=>p.Equity <= 0))
            throw new ArgumentException("Positive sampled equity and interval required.");
        decimal peak=points[0].Equity, drawdown=0;
        var returns=new List<double>();
        for(int i=1;i<points.Count;i++)
        {
            long dt=checked(points[i].UtcTicks-points[i-1].UtcTicks);
            if(dt<=0 || dt>intervalTicks || (dt!=intervalTicks && i!=points.Count-1))
                throw new ArgumentException("Invalid sample spacing.");
            var equity=points[i].Equity;
            peak=Math.Max(peak,equity);
            drawdown=Math.Max(drawdown,(peak-equity)/peak);
            if(dt==intervalTicks) returns.Add((double)((equity-points[i-1].Equity)/points[i-1].Equity));
        }
        double? volatility=null, sharpe=null;
        if(returns.Count>=2)
        {
            double mean=returns.Average();
            // Constant series is exactly zero volatility, not numerical noise.
            double sd=returns.All(r=>r==returns[0]) ? 0 : Math.Sqrt(returns.Sum(r=>(r-mean)*(r-mean))/(returns.Count-1));
            if(!double.IsFinite(sd)) throw new InvalidOperationException("Nonfinite risk statistic.");
            volatility=sd;
            if(sd>0) { var ratio=mean/sd; if(!double.IsFinite(ratio)) throw new InvalidOperationException("Nonfinite Sharpe."); sharpe=ratio; }
        }
        return new((points[^1].Equity-points[0].Equity)/points[0].Equity,drawdown,returns.Count,volatility,sharpe);
    }
    public static ArenaPlayerRisk[] Replay(ArenaPlayerScore first, ArenaPlayerScore second, Guid maker,
        decimal makerCash, long makerShares, DateTimeOffset start, DateTimeOffset end, ArenaMarketPolicy policy,
        IReadOnlyList<ArenaRiskFill> fills)
    {
        ArenaFinalScoring.Winner(first,second); // comparable distinct competitors
        if(maker==Guid.Empty || maker==first.AccountId || maker==second.AccountId || makerCash<0 || makerShares<0)
            throw new ArgumentException("Invalid maker genesis.");
        int finalStep=policy.StepAt(start,end,end.AddTicks(-1));
        if(finalStep>=2048 || first.MarkPrice!=policy.ReferenceAt(finalStep)/10000m)
            throw new ArgumentException("Unsupported schedule or final mark.");
        var cash=new Dictionary<Guid,decimal>{{first.AccountId,first.StartingCash},{second.AccountId,second.StartingCash},{maker,makerCash}};
        var shares=new Dictionary<Guid,long>{{first.AccountId,0},{second.AccountId,0},{maker,makerShares}};
        var ids=new HashSet<Guid>(); long previous=start.UtcTicks;
        foreach(var f in fills)
        {
            if(f.ExecutionId==Guid.Empty || !ids.Add(f.ExecutionId) || f.Buyer==f.Seller || !cash.ContainsKey(f.Buyer) || !cash.ContainsKey(f.Seller) ||
                f.Quantity<=0 || f.Price<=0 || f.ExecutedTicks<previous || f.ExecutedTicks>=end.UtcTicks)
                throw new InvalidOperationException("Invalid ordered execution history.");
            previous=f.ExecutedTicks;
        }
        var a=new List<ArenaEquityPoint>(); var b=new List<ArenaEquityPoint>();
        void Sample(long ticks,long mark)
        {
            foreach(var (score,list) in new[]{(first,a),(second,b)})
                list.Add(new(ticks,mark,cash[score.AccountId],shares[score.AccountId],checked(cash[score.AccountId]+shares[score.AccountId]*(mark/10000m))));
        }
        Sample(start.UtcTicks,policy.ReferenceAt(0));
        long interval=policy.IntervalSeconds*TimeSpan.TicksPerSecond;
        int cursor=0;
        for(int step=0;step<=finalStep;step++)
        {
            long cutoff=checked(start.UtcTicks+Math.Min(end.UtcTicks-start.UtcTicks,(step+1L)*interval));
            while(cursor<fills.Count && fills[cursor].ExecutedTicks<cutoff)
            {
                var f=fills[cursor++]; decimal notional=checked(f.Quantity*f.Price);
                if(cash[f.Buyer]<notional || shares[f.Seller]<f.Quantity)
                    throw new InvalidOperationException("Execution history exceeds funded assets.");
                cash[f.Buyer]-=notional; cash[f.Seller]=checked(cash[f.Seller]+notional);
                shares[f.Seller]-=f.Quantity; shares[f.Buyer]=checked(shares[f.Buyer]+f.Quantity);
            }
            Sample(cutoff,policy.ReferenceAt(step));
        }
        if(cursor!=fills.Count || a[^1].Cash!=first.Cash || a[^1].Shares!=first.Shares || a[^1].Equity!=first.FinalEquity ||
            b[^1].Cash!=second.Cash || b[^1].Shares!=second.Shares || b[^1].Equity!=second.FinalEquity)
            throw new InvalidOperationException("Replayed portfolio does not match final result.");
        return [new(first.CompetitorId,first.AccountId,a.ToArray(),Metrics(a,interval)),
            new(second.CompetitorId,second.AccountId,b.ToArray(),Metrics(b,interval))];
    }
}
