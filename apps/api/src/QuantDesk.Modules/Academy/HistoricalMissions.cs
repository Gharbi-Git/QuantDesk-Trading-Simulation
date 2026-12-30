using System.Security.Cryptography;
namespace QuantDesk.Modules.Academy;
public sealed record MissionSpec(string Event,string Kind,string Asset,string RoleA,string RoleB,int LossMin,int LossMax,int RecoveryMin,int RecoveryMax);
public sealed record MissionBrief(Guid Id,string Event,string Role,string Asset,string Kind,decimal Capital,decimal CashNeed,int Maturity,decimal InitialYield,int Variant, string? Profile=null, DateTimeOffset? DeadlineUtc=null, decimal? DrawdownBudget=null, int MinimumExposure=0, string? MissionTitle=null, string? MissionContext=null);
public sealed record MissionScenario(MissionBrief Brief,decimal Shock,decimal Recovery,decimal ExecutionHaircut);
public sealed record MissionOutcome(int Allocation,decimal Cash,decimal StressValue,decimal FinalValue,decimal ReturnPercent,decimal SnapshotDrawdownPercent,decimal CashGap,decimal StressReturnPercent,decimal RecoveryReturnPercent, bool? MeetsMandate=null);
public sealed record MissionReport(MissionBrief Brief,int Allocation,decimal Shock,decimal Recovery,decimal ExecutionHaircut,MissionOutcome[] Comparisons);
public static class HistoricalMissions
{
    private static readonly MissionSpec[] Specs=[
        new("crash-1929","equity","equities","family investment adviser","investment trust manager",22,48,5,25),
        new("black-monday-1987","execution","equities","institutional execution trader","pension portfolio manager",15,30,5,22),
        new("credit-2008","credit","credit securities","credit portfolio manager","treasury risk analyst",10,35,2,15),
        new("pandemic-2020","equity","equities","multi-asset portfolio manager","foundation investment officer",18,38,15,55),
        new("rates-2022","bond","zero-coupon bonds","fixed-income portfolio manager","insurance investment analyst",100,300,25,100),
        new("banking-2023","bond","zero-coupon bonds","bank treasury manager","asset-liability committee analyst",100,350,25,100),
        new("asia-1997","equity","USD-marked regional securities","regional treasury analyst","regional risk manager",15,45,5,40),
        new("argentina-2001","credit","USD-marked sovereign credit","corporate treasury manager","credit risk officer",25,60,5,45),
        new("tunisia-2011","credit","USD-marked tourism-sensitive securities","tourism-sector treasury analyst","Tunisian bank credit analyst",10,35,5,30),
        new("uk-gilts-2022","bond","zero-coupon gilt proxy","pension treasury manager","pension risk analyst",100,300,25,120),
    ];
    private static readonly Dictionary<string,(string Title,string Role,string Context)[]> Profiles=new(){
        ["crash-1929"]=[("Redemption wave","investment trust manager","Clients are requesting cash; preserve liquidity while deciding how much equity to retain."),("Capital preservation","family investment adviser","A family mandate imposes a tight drawdown budget after a long boom."),("Long-horizon mandate","endowment investment officer","The institution needs continued market participation and a modest operating cash reserve.")],
        ["black-monday-1987"]=[("Urgent liquidation","institutional execution trader","A redemption must be funded in a market with fragile depth; reserve cash to avoid a stressed sale."),("Execution risk limit","pension execution analyst","The mandate limits modeled drawdown and exposure to stressed execution costs."),("Market participation","equity index manager","Track the mandate through turmoil rather than abandoning all equity exposure.")],
        ["asia-1997"]=[("Foreign debt payment","regional corporate treasury analyst","A USD obligation is due while local assets face exchange-rate pressure."),("Currency-value loss","emerging-markets risk analyst","Control the USD-valued pool’s loss under a combined asset and currency shock."),("Regional recovery","emerging-markets portfolio manager","Maintain regional exposure while holding a cash reserve.")],
        ["argentina-2001"]=[("Dollar funding","corporate treasury manager","Set aside cash for foreign-currency obligations before credit stress."),("Sovereign concentration","credit risk officer","Limit losses on a pool concentrated in domestic sovereign credit."),("Restructuring horizon","institutional credit manager","Maintain some participation while meeting current cash obligations.")],
        ["credit-2008"]=[("Funding freeze","credit portfolio manager","Short-term lenders are reluctant to refinance; cover an unusually large cash requirement."),("Default stress","credit risk analyst","Control a loss budget on a concentrated credit-securities pool."),("Recovery mandate","institutional credit investor","Maintain a minimum credit allocation and meet obligations during a possible recovery.")],
        ["tunisia-2011"]=[("Working-capital squeeze","tourism-sector treasury analyst","Cash receipts are slowing; ensure operating obligations can be covered."),("Sector credit exposure","Tunisian bank credit analyst","Limit a modeled loss on a tourism-sensitive securities pool."),("Recovery strategy","Tunisian sector fund manager","Retain strategic exposure while preserving a cash buffer.")],
        ["pandemic-2020"]=[("Emergency spending","foundation investment officer","The organization must fund emergency expenditure without relying on asset sales."),("Volatility limit","risk manager","Keep snapshot drawdown within the committee’s loss budget."),("Recovery participation","long-horizon portfolio manager","Maintain strategic exposure while providing enough operating liquidity.")],
        ["rates-2022"]=[("Cash liabilities","insurance investment analyst","Reserve cash to meet near-term payments during a yield shock."),("Duration budget","fixed-income risk analyst","Keep modeled valuation losses within a strict risk budget."),("Income mandate","bond portfolio manager","Preserve minimum bond participation while managing repricing risk.")],
        ["uk-gilts-2022"]=[("Collateral call","pension treasury manager","Reserve cash for a large immediate collateral requirement."),("Long-duration loss","pension risk analyst","Stress the duration exposure against a maximum modeled drawdown."),("Hedging mandate","pension investment officer","Retain minimum bond exposure while holding cash for obligations.")],
        ["banking-2023"]=[("Deposit run","bank treasury manager","Maintain cash against an unusually large near-term withdrawal demand."),("Rate sensitivity","asset-liability risk analyst","Test a long-duration asset pool against the stated drawdown budget."),("Treasury mandate","bank investment committee analyst","Maintain a minimum securities allocation without missing liquidity needs.")],
    };
    public static readonly string[] ProfileIds=["liquidity","risk-budget","participation"];
    public static string[] Events=>Specs.Select(s=>s.Event).ToArray();
    public static MissionScenario Create(string eventId,int? seed=null)
    {
        var spec=Specs.SingleOrDefault(x=>x.Event==eventId)??throw new ArgumentException("Unknown historical event.");
        var random=seed.HasValue?new Random(seed.Value):null;
        int Draw(int min,int max)=>random is null?RandomNumberGenerator.GetInt32(min,max):random.Next(min,max);
        var capital=Draw(5,21)*10000m;var cashNeed=capital*Draw(15,61)/100m;
        var role=Draw(0,2)==0?spec.RoleA:spec.RoleB;
        var brief=new MissionBrief(Guid.NewGuid(),spec.Event,role,spec.Asset,spec.Kind,capital,cashNeed,spec.Kind=="bond"?Draw(5,16):0,spec.Kind=="bond"?1.63m:0m,RandomNumberGenerator.GetInt32(100000,1000000));
        var shock=Draw(spec.LossMin,spec.LossMax+1);var recovery=Draw(spec.RecoveryMin,spec.RecoveryMax+1);
        return new(brief,shock,recovery,spec.Kind=="execution"?Draw(1,6):0);
    }
    public static MissionScenario CreateForProfile(string eventId,string profile,int minutes,DateTimeOffset now,int? seed=null)
    {
        if(minutes is not (10 or 15))throw new ArgumentException("Select 10 or 15 minutes.");
        if(!Profiles.TryGetValue(eventId,out var options))throw new ArgumentException("Unknown historical event.");
        var index=Array.IndexOf(ProfileIds,profile);
        if(index<0)throw new ArgumentException("Unknown mission scenario.");
        var s=Create(eventId,seed);var b=s.Brief;
        var random=seed.HasValue?new Random(unchecked(seed.Value*397+index)):null;
        int Draw(int min,int max)=>random is null?RandomNumberGenerator.GetInt32(min,max):random.Next(min,max);
        var need=b.Capital*(index==0?Draw(55,81):index==1?Draw(15,36):Draw(10,26))/100m;
        decimal? budget=index==1?Draw(5,16):null;
        var minimum=index==2?50:0;
        // Participation missions may experience a stronger rebound; loss paths remain fictional.
        var recovery=index==2?s.Recovery+Draw(8,21):s.Recovery;
        var entry=options[index];
        return s with {Brief=b with {Role=entry.Role,CashNeed=need,Profile=profile,DeadlineUtc=now.AddMinutes(minutes),DrawdownBudget=budget,MinimumExposure=minimum,MissionTitle=entry.Title,MissionContext=entry.Context},Recovery=recovery};
    }
    public static int[] Allocations(MissionBrief b)=>b.Profile is null?[0,50,100]:[0,25,50,75,100];
    public static bool Expired(MissionBrief b,DateTimeOffset now)=>b.DeadlineUtc is { } deadline&&now>=deadline;
    public static MissionReport Evaluate(MissionScenario s,int allocation)
    {
        if(!Allocations(s.Brief).Contains(allocation))throw new ArgumentException("Invalid exposure for this mission.");
        var b=s.Brief;decimal stress,final;
        if(b.Kind=="bond"){
            decimal Ratio(decimal y)=> (decimal)Math.Pow((double)((1+b.InitialYield/100)/(1+y/100)),b.Maturity);
            stress=Ratio(b.InitialYield+s.Shock/100);final=Ratio(b.InitialYield+(s.Shock-s.Recovery)/100);
        }else{stress=(1-s.Shock/100)*(1-s.ExecutionHaircut/100);final=stress*(1+s.Recovery/100);}
        decimal R(decimal n)=>Math.Round(n,2,MidpointRounding.AwayFromZero);
        var comparisons=Allocations(b).Select(a=>{
            var cash=b.Capital*(100-a)/100;var risky=b.Capital*a/100;
            var v1=R(cash+risky*stress);var v2=R(cash+risky*final);
            var peak=Math.Max(b.Capital,v1);var dd=Math.Max((b.Capital-v1)/b.Capital,(peak-v2)/peak);
            var gap=R(Math.Max(0,b.CashNeed-cash));var drawdown=R(100*Math.Max(0,dd));
            bool? meets=b.Profile is null?null:gap==0&&a>=b.MinimumExposure&&(b.DrawdownBudget is null||drawdown<=b.DrawdownBudget.Value);
            return new MissionOutcome(a,R(cash),v1,v2,R(100*(v2/b.Capital-1)),drawdown,gap,R(100*(stress-1)),R(100*(final/stress-1)),meets);
        }).ToArray();
        return new(b,allocation,s.Shock,s.Recovery,s.ExecutionHaircut,comparisons);
    }
}
