using System.Globalization;
using System.Text.Json;
namespace QuantDesk.Modules.MarketIntelligence;

// Informational data, independent of the trade ledger. Statement values retain the reporting currency.
public sealed record FundamentalReport(string Exchange, string Symbol, string Kind, string Period, DateOnly Date,
    string Currency, string Source, Dictionary<string,decimal?> Values);
public static class MarketResearchData
{
    static readonly Dictionary<string,string[]> Fields = new(StringComparer.Ordinal) {
        ["OVERVIEW"] = ["MarketCapitalization","PERatio","ForwardPE","PriceToBookRatio","PriceToSalesRatioTTM","EPS","DividendYield","ReturnOnEquityTTM","ReturnOnAssetsTTM","ProfitMargin","OperatingMarginTTM","Beta","BookValue"],
        ["INCOME_STATEMENT"] = ["totalRevenue","grossProfit","operatingIncome","netIncome","ebit","ebitda","incomeTaxExpense","interestExpense"],
        ["BALANCE_SHEET"] = ["totalAssets","totalCurrentAssets","cashAndCashEquivalentsAtCarryingValue","totalLiabilities","totalCurrentLiabilities","totalShareholderEquity","shortLongTermDebtTotal","commonStockSharesOutstanding"],
        ["CASH_FLOW"] = ["operatingCashflow","capitalExpenditures","cashflowFromInvestment","cashflowFromFinancing","dividendPayout"]
    };
    static DateOnly Date(string s) => DateOnly.ParseExact(s,"yyyy-MM-dd",CultureInfo.InvariantCulture);
    static void Check(bool ok) { if(!ok) throw new FormatException("Invalid research observation."); }
    static bool Text(string? s,int max) => !string.IsNullOrWhiteSpace(s)&&s.Length<=max;
    public static FundamentalReport[] ValidateReports(FundamentalReport[]? reports, DateOnly today)
    {
        Check(reports is {Length:<=2000});
        foreach(var r in reports!) {
            Check(r is not null && Text(r.Exchange,32)&&Text(r.Symbol,64)&&Text(r.Source,120)&&r.Currency is {Length:3}&&r.Currency.All(c=>c is >= 'A' and <= 'Z') && r.Date>=new DateOnly(1900,1,1)&&r.Date<=today);
            Check(Fields.ContainsKey(r!.Kind)&& (r.Kind=="OVERVIEW"?r.Period=="Snapshot":r.Period is "Annual" or "Quarterly") && r.Values is not null && r.Values.Count>0 && r.Values.Keys.All(Fields[r.Kind].Contains) && r.Values.Values.Any(v=>v.HasValue));
        }
        Check(reports!.DistinctBy(r=>(r.Exchange,r.Symbol,r.Kind,r.Period,r.Date,r.Currency)).Count()==reports!.Length);
        return reports!;
    }
    public static MarketSnapshot ParseFundamentals(JsonElement root,string symbol,string exchange,string kind,DateOnly today)
    {
        Check(Fields.TryGetValue(kind,out var fields)&&MarketData.String(root,kind=="OVERVIEW"?"Symbol":"symbol")==symbol);
        FundamentalReport Report(JsonElement e,string period,DateOnly date,string currency) => new(exchange,symbol,kind,period,date,currency,"Alpha Vantage",fields!.ToDictionary(f=>f,f=>MarketData.Number(e,f)));
        var reports=new List<FundamentalReport>();
        if(kind=="OVERVIEW") reports.Add(Report(root,"Snapshot",today,MarketData.String(root,"Currency")));
        else foreach(var (key,period) in new[]{("annualReports","Annual"),("quarterlyReports","Quarterly")})
            foreach(var e in root.GetProperty(key).EnumerateArray().Take(40)) {
                var r=Report(e,period,Date(MarketData.String(e,"fiscalDateEnding")),MarketData.String(e,"reportedCurrency"));
                if(r.Values.Values.Any(v=>v.HasValue)) reports.Add(r);
            }
        Check(reports.Count>0);
        return MarketSnapshot.Empty with { Fundamentals=ValidateReports(reports.ToArray(),today) };
    }
    public static MarketSnapshot ParseCrypto(JsonElement root,string symbol,string name,DateOnly today)
    {
        // Alpha's USD feed has used both simple and currency-qualified fields. Never use a non-USD price.
        var meta=root.GetProperty("Meta Data");
        Check(MarketData.String(meta,"2. Digital Currency Code")==symbol && MarketData.String(meta,"4. Market Code")=="USD");
        decimal Price(JsonElement e,string field,int index) => MarketData.Number(e,index+". "+field) ?? MarketData.Number(e,index+"a. "+field+" (USD)") ?? throw new FormatException("Missing USD crypto price.");
        var bars=root.GetProperty("Time Series (Digital Currency Daily)").EnumerateObject().Select(x=>new DailyBar(Date(x.Name),Price(x.Value,"open",1),Price(x.Value,"high",2),Price(x.Value,"low",3),Price(x.Value,"close",4),MarketData.Number(x.Value,"5. volume")))
            .Where(b=>b.Date<today).OrderByDescending(b=>b.Date).Take(100).ToArray();
        return MarketData.Validate(new([new("CRYPTO",symbol+"/USD",name,"Worldwide","Crypto","USD",null,"Alpha Vantage","https://www.alphavantage.co/","Provider reported",bars)],[],[]),today);
    }
    public static MarketSnapshot ValidateBvmt(MarketSnapshot snapshot,DateOnly today)
    {
        Check(snapshot.Series is {Length:>0}&&snapshot.Series.All(s=>s is not null&&s.Exchange=="BVMT"&&s.Region=="Tunisia"&&s.Currency=="TND"&&s.Kind is "Equity" or "Index" or "Bond"));
        Check(snapshot.Fundamentals is not null && snapshot.Fundamentals.All(r=>r is not null&&r.Exchange=="BVMT"&&r.Currency=="TND"));
        return MarketData.Validate(snapshot with {News=[],Options=[]},today);
    }
}
