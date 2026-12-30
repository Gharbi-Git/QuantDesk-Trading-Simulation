using System.Globalization;
namespace QuantDesk.Modules.Academy;

public sealed record AcademyQuestion(string Topic,string Lesson,string Kind,string Prompt,string[] Options,string Answer,string Explanation);
public static class AcademyContent
{
    public static readonly string[] Topics = ["Trading", "Portfolio", "Options", "Technical analysis", "Execution", "Risk and performance", "Quantitative analysis", "Fixed income", "Financial mathematics"];
    public static readonly string[] LessonIds = ["bondPricing","allocation","atr","autocorrelation","bands","basis","breakeven","bulkCancel","call","cash","chart","depth","drawdown","ema","equity","estimatedFill","exit","expiration","fillRatio","fillTime","histogram","imbalance","isolation","journal","kurtosis","levels","limitImprovement","limitOrder","logReturn","lower","macd","marketOrder","marks","microprice","midpoint","moneyness","notional","optionMark","optionReservations","options","orderBook","orders","overlay","portfolioEquity","position","premium","preview","previewRatio","put","rateChange","realized","referenceVwap","return","riskReward","rsi","rules","sharpe","skew","slippage","sma","spread","stochastic","stocks","timeValue","unrealized","variance","volatility","vwap","zScore","marketBasics","bondBasics","etfBasics","simpleInterest","compoundInterest","presentValue","annuities","couponYield","yieldMaturity","duration","convexity","yieldCurve","covariance","portfolioDiversification","valueAtRisk","monteCarlo"];
    public static readonly string[] Videos = ["bonds-v1", "stocks-bonds-v1"];
    public static bool Correct(AcademyQuestion q,string response)
    {
        if(response.Length>80) return false;
        if(q.Kind!="number") return string.Equals(response,q.Answer,StringComparison.Ordinal);
        return decimal.TryParse(response,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)
            && n>=-1000000000m && n<=1000000000m && decimal.TryParse(q.Answer,NumberStyles.Number,CultureInfo.InvariantCulture,out var a) && Math.Abs(n-a)<=0.005m;
    }
    private static string F(decimal v)=>v.ToString("0.##",CultureInfo.InvariantCulture);
    public static AcademyQuestion[] Bank(int seed)
    {
        var r=new Random(seed);var items=new List<AcademyQuestion>();
        void Num(string topic,string lesson,string prompt,decimal answer,string why)=>items.Add(new(topic,lesson,"number",prompt,[],F(answer),why));
        void Pick(string topic,string lesson,string prompt,string answer,string why,params string[] others)=>items.Add(new(topic,lesson,"choice",prompt,others.Append(answer).OrderBy(_=>r.Next()).ToArray(),answer,why));
        void TF(string topic,string lesson,string prompt,bool answer,string why)=>items.Add(new(topic,lesson,"boolean",prompt,["True","False"],answer?"True":"False",why));
        for(var i=0;i<4;i++){
            decimal bid=r.Next(90,150),spread=r.Next(1,21)/100m; var qty=r.Next(2,11)*5;var available=r.Next(1,qty);var delta=r.Next(1,12);decimal price=r.Next(50,151);var cash=r.Next(5,21)*1000;var reserve=r.Next(1,5)*100;var strike=r.Next(8,16)*10;var up=r.Next(1,20);var peak=r.Next(5,21)*1000;var drop=r.Next(1,6)*5;
            Num("Trading","spread",$"Best bid ${F(bid)}, best ask ${F(bid+spread)}. Spread in dollars?",spread,$"Ask minus bid = {F(spread)}.");
            Num("Trading","limitOrder",$"A buy limit for {qty} shares meets only {available} eligible shares. No other eligible orders exist. How many shares remain open (GTC)?",qty-available,$"Unfilled = {qty} − {available} = {qty-available}.");
            Num("Portfolio","realized",$"You sell {qty} shares for ${F(price+delta)} each. Their acquisition cost is ${F(price)} each. Realized P&L in dollars, no fees?",qty*delta,$"Proceeds minus removed basis = {qty} × {delta}.");
            Num("Portfolio","cash",$"Settled cash ${cash}, reserved cash ${reserve}. Available cash in dollars?",cash-reserve,"Reservations reduce buying power, not settled cash.");
            Num("Options","call",$"Long European call with strike ${strike}; spot at expiration ${strike+up}. Payoff per share (not profit)?",up,$"max(S − K, 0) = {up}.");
            Num("Options","put",$"Long European put with strike ${strike}; spot at expiration ${strike-up}. Payoff per share (not profit)?",up,$"max(K − S, 0) = {up}.");
            Num("Technical analysis","chart",$"Trades in sequence: {price}, {price+up}, {price-delta}, {price+1}. What is the candle low?",price-delta,"Low = minimum execution price in the interval.");
            Num("Technical analysis","sma",$"Three successive closes: {price}, {price+delta}, {price+2*delta}. Three-period SMA?",price+delta,"Arithmetic mean of the three closes.");
            Num("Risk and performance","drawdown",$"Portfolio peak ${peak}; current value ${F(peak*(1-drop/100m))}. Drawdown magnitude in percent (enter a positive number)?",drop,"Drawdown magnitude = (peak − current)/peak × 100.");
            Num("Quantitative analysis","return",$"Price rises from $100 to ${100+up}. Simple return in percent?",up,"Simple return = (final/initial − 1) × 100.");
            Num("Execution","fillRatio",$"An order for {qty} shares executes {available} shares. Fill ratio in percent, rounded to two decimals?",Math.Round(100m*available/qty,2),$"Executed / requested × 100 = {F(Math.Round(100m*available/qty,2))}%.");
            Num("Execution","referenceVwap",$"Two trades of equal quantity execute at {price} and {price+2*delta}. VWAP in dollars?",price+delta,"Equal quantities make VWAP the arithmetic mean.");
            Num("Fixed income","bondPricing",$"One cash flow of ${F(cash*1.1m)} due in one year, annual discount rate 10%. Present value in dollars?",cash,$"PV = {F(cash*1.1m)} / 1.10 = {cash}.");
        }
        Pick("Trading","limitOrder","Which order sets a maximum purchase price without guaranteeing execution?","Limit buy","A limit is a price constraint, not a promise to execute.","Market buy","Cancel request","Any sell order");
        TF("Trading","marketOrder","A market order guarantees the last traded price.",false,"Execution depends on available liquidity. The last price is not guaranteed.");
        TF("Portfolio","portfolioEquity","Reserved cash must be subtracted from settled cash again when calculating equity.",false,"Reserved cash is already part of settled cash; do not subtract it twice.");
        Pick("Options","premium","For a long option at expiration, profit equals:","Payoff minus premium paid","Payoff excludes acquisition cost. Include multiplier for contract-level profit.","Payoff plus premium","Strike minus premium always","Spot price");
        TF("Options","call","A long call may expire worthless.",true,"If S ≤ K, the call payoff is zero; the premium is lost.");
        TF("Technical analysis","chart","A candlestick with only one execution price has O = H = L = C.",true,"Every OHLC field comes from the same observed price.");
        TF("Risk and performance","allocation","Diversification eliminates all investment risk.",false,"Diversification can reduce concentration and idiosyncratic risk, not all risk.");
        TF("Quantitative analysis","volatility","Higher historical volatility guarantees a higher future return.",false,"Volatility measures dispersion; it does not guarantee returns.");
        Pick("Fixed income","bondPricing","All else equal, a higher discount yield changes a fixed positive cash-flow bond price how?","Decreases","A higher discount rate reduces the present value of fixed positive cash flows.","Increases","Always unchanged","Coupon automatically doubles");
        Pick("Fixed income","bondPricing","A bond is principally what kind of claim?","Debt claim","A bond represents borrowing; a stock represents an ownership claim.","Ownership share","Call option","Currency pair");
        Pick("Trading","marketBasics","Who receives the proceeds of an ordinary secondary-market stock sale?","The selling investor","The issuing company receives funds when it issues securities in the primary market. A secondary-market sale transfers proceeds to the selling investor.","The issuing company automatically","The central bank");
        Pick("Fixed income","bondBasics","What does a bond normally represent?","A debt claim","A bond is a debt claim: the issuer promises specified payments. It does not convey ordinary equity ownership, and repayment is not guaranteed.","An ownership share","A guaranteed risk-free investment");
        Pick("Portfolio","etfBasics","Which measure divides fund net assets by shares outstanding?","NAV per share","Net asset value per share divides fund net assets by outstanding shares. Market price may differ from NAV.","Bid–ask spread","Coupon rate");
        Pick("Financial mathematics","simpleInterest","$1,000 at 5% simple interest for 3 years grows to?","$1,150","$1,000 at 5% for 3 years grows to $1,150. Assumes a constant simple rate and no reinvestment.","$1,157.63","$1,050");
        Pick("Financial mathematics","compoundInterest","$1,000 at 10% compounded annually for 2 years grows to?","$1,210","Reinvest interest after each year: $1,000 × 1.10 × 1.10 = $1,210, assuming annual compounding and no fees.","$1,200","$1,100");
        Pick("Financial mathematics","presentValue","$1,210 in two years discounted at 10% is worth?","$1,000","$1,210 due in 2 years at 10% is worth $1,000 today. Discount rate should reflect horizon, currency and risk.","$1,100","$1,210");
        Pick("Financial mathematics","annuities","When does an ordinary annuity pay?","At the end of each period","An ordinary annuity pays at the end of each period. An annuity due instead pays at the beginning.","At the start of each period","Only at maturity");
        Pick("Fixed income","couponYield","A $50 annual coupon on a $1,000 face value bond priced at $800 has current yield?","6.25%","Current yield is $50 / $800 = 6.25%. The coupon rate is $50 / $1,000 = 5%.","5%","8%");
        Pick("Fixed income","yieldMaturity","A $900 zero coupon bond pays $1,000 in one year. YTM?","11.11%","A zero-coupon bond priced at $900 paying $1,000 in one year has YTM 11.11%. YTM assumes promised payments; realized return may differ.","10%","9%");
        Pick("Fixed income","duration","Modified duration 5, yield rises 1 percentage point. Approximate price change?","−5%","Duration 5 and a yield increase of 1 percentage point imply about a 5% price decline. Local approximation; large changes require convexity or full revaluation.","+5%","−1%");
        Pick("Fixed income","convexity","What does convexity improve?","Approximation for larger yield changes","Duration captures first-order price sensitivity; convexity adds curvature, improving the approximation for larger changes.","Coupon payment certainty","Order execution speed");
        Pick("Fixed income","yieldCurve","When short yields exceed long yields, the segment is called?","Inverted","A two-year yield of 4% and ten-year yield of 3% describe an inverted segment. Par, spot and forward curves are distinct; inversion is not a certain recession signal.","Flat","Always upward sloping");
        Pick("Quantitative analysis","covariance","What is the range of a defined correlation?","−1 to +1","Correlation is standardized covariance, bounded between −1 and +1 when both standard deviations are positive.","0 to 100","Any positive value");
        Pick("Risk and performance","portfolioDiversification","Holding volatilities and positive weights fixed, lower correlation generally does what?","Reduces portfolio variance","With positive weights and fixed positive volatilities, lowering correlation reduces the covariance term 2w₁w₂ρσ₁σ₂ and therefore portfolio variance.","Raises portfolio variance","Guarantees positive return");
        Pick("Risk and performance","valueAtRisk","Does a 95% VaR of $1,000 cap losses at $1,000?","No","A 95% one-day VaR of $1,000 means the modeled loss exceeds $1,000 on about 5% of days for a continuous calibrated distribution. VaR is not a maximum loss; model and horizon matter.","Yes","Only for equities");
        Pick("Quantitative analysis","monteCarlo","80 losses in 1,000 simulations gives estimated loss probability?","8%","If 80 of 1,000 simulations lose money, estimated loss probability is 8%. Simulation error and model error are separate; assumptions are not facts.","80%","0.8%");
        return items.ToArray();
    }
    public static AcademyQuestion[] Generate(int seed,string topic,int count)
    {
        if(topic!="All"&&!Topics.Contains(topic))throw new ArgumentException("Unknown topic.");
        if(count is not (5 or 10 or 20))throw new ArgumentException("Choose 5, 10 or 20 questions.");
        var r=new Random(seed); var pool=Bank(seed).Where(x=>topic=="All"||x.Topic==topic).DistinctBy(x=>x.Prompt).OrderBy(_=>r.Next()).ToArray();
        return pool.Take(Math.Min(count,pool.Length)).ToArray();
    }
    public static AcademyQuestion[] CourseQuestions(int seed,string[] lessonIds)
    {
        if(lessonIds.Length is < 1 or > 20 || lessonIds.Distinct(StringComparer.Ordinal).Count()!=lessonIds.Length || lessonIds.Any(id=>!LessonIds.Contains(id))) throw new ArgumentException("Select 1 to 20 distinct known lessons.");
        AcademyQuestion[] authored = [
        new("Trading","marketBasics","choice","Who receives the proceeds of an ordinary secondary-market stock sale?",["The selling investor","The issuing company automatically","The central bank"],"The selling investor","The issuing company receives funds when it issues securities in the primary market. A secondary-market sale transfers proceeds to the selling investor."),
        new("Fixed income","bondBasics","choice","What does a bond normally represent?",["A debt claim","An ownership share","A guaranteed risk-free investment"],"A debt claim","A bond is a debt claim: the issuer promises specified payments. It does not convey ordinary equity ownership, and repayment is not guaranteed."),
        new("Portfolio","etfBasics","choice","Which measure divides fund net assets by shares outstanding?",["NAV per share","Bid–ask spread","Coupon rate"],"NAV per share","Net asset value per share divides fund net assets by outstanding shares. Market price may differ from NAV."),
        new("Financial mathematics","simpleInterest","choice","$1,000 at 5% simple interest for 3 years grows to?",["$1,150","$1,157.63","$1,050"],"$1,150","$1,000 at 5% for 3 years grows to $1,150. Assumes a constant simple rate and no reinvestment."),
        new("Financial mathematics","compoundInterest","choice","$1,000 at 10% compounded annually for 2 years grows to?",["$1,210","$1,200","$1,100"],"$1,210","Reinvest interest after each year: $1,000 × 1.10 × 1.10 = $1,210, assuming annual compounding and no fees."),
        new("Financial mathematics","presentValue","choice","$1,210 in two years discounted at 10% is worth?",["$1,000","$1,100","$1,210"],"$1,000","$1,210 due in 2 years at 10% is worth $1,000 today. Discount rate should reflect horizon, currency and risk."),
        new("Financial mathematics","annuities","choice","When does an ordinary annuity pay?",["At the end of each period","At the start of each period","Only at maturity"],"At the end of each period","An ordinary annuity pays at the end of each period. An annuity due instead pays at the beginning."),
        new("Fixed income","couponYield","choice","A $50 annual coupon on a $1,000 face value bond priced at $800 has current yield?",["6.25%","5%","8%"],"6.25%","Current yield is $50 / $800 = 6.25%. The coupon rate is $50 / $1,000 = 5%."),
        new("Fixed income","yieldMaturity","choice","A $900 zero coupon bond pays $1,000 in one year. YTM?",["11.11%","10%","9%"],"11.11%","A zero-coupon bond priced at $900 paying $1,000 in one year has YTM 11.11%. YTM assumes promised payments; realized return may differ."),
        new("Fixed income","duration","choice","Modified duration 5, yield rises 1 percentage point. Approximate price change?",["−5%","+5%","−1%"],"−5%","Duration 5 and a yield increase of 1 percentage point imply about a 5% price decline. Local approximation; large changes require convexity or full revaluation."),
        new("Fixed income","convexity","choice","What does convexity improve?",["Approximation for larger yield changes","Coupon payment certainty","Order execution speed"],"Approximation for larger yield changes","Duration captures first-order price sensitivity; convexity adds curvature, improving the approximation for larger changes."),
        new("Fixed income","yieldCurve","choice","When short yields exceed long yields, the segment is called?",["Inverted","Flat","Always upward sloping"],"Inverted","A two-year yield of 4% and ten-year yield of 3% describe an inverted segment. Par, spot and forward curves are distinct; inversion is not a certain recession signal."),
        new("Quantitative analysis","covariance","choice","What is the range of a defined correlation?",["−1 to +1","0 to 100","Any positive value"],"−1 to +1","Correlation is standardized covariance, bounded between −1 and +1 when both standard deviations are positive."),
        new("Risk and performance","portfolioDiversification","choice","Holding volatilities and positive weights fixed, lower correlation generally does what?",["Reduces portfolio variance","Raises portfolio variance","Guarantees positive return"],"Reduces portfolio variance","With positive weights and fixed positive volatilities, lowering correlation reduces the covariance term 2w₁w₂ρσ₁σ₂ and therefore portfolio variance."),
        new("Risk and performance","valueAtRisk","choice","Does a 95% VaR of $1,000 cap losses at $1,000?",["No","Yes","Only for equities"],"No","A 95% one-day VaR of $1,000 means the modeled loss exceeds $1,000 on about 5% of days for a continuous calibrated distribution. VaR is not a maximum loss; model and horizon matter."),
        new("Quantitative analysis","monteCarlo","choice","80 losses in 1,000 simulations gives estimated loss probability?",["8%","80%","0.8%"],"8%","If 80 of 1,000 simulations lose money, estimated loss probability is 8%. Simulation error and model error are separate; assumptions are not facts."),
        new("Portfolio","stocks","choice","A stock represents what?",["Ownership in a company","A bank deposit","A fixed coupon promise"],"Ownership in a company","Shares represent equity ownership."),
        new("Trading","spread","choice","Best bid $99.90 and ask $100.10. What is the spread?",["$0.20","$100","$0.10"],"$0.20","Subtract bid from ask."),
        new("Trading","orderBook","choice","Which quote is the highest displayed buy price?",["Best bid","Best ask","Last trade"],"Best bid","The best bid is the highest resting buy quote."),
        new("Trading","marketOrder","choice","Does a market order guarantee the last traded price?",["No","Yes","Only if large"],"No","Execution depends on available eligible liquidity."),
        new("Trading","limitOrder","choice","A buy limit at $100 can execute at which price?",["$99.90","$100.10","$101"],"$99.90","A buy limit caps the execution price."),
        new("Execution","fillRatio","choice","40 of 100 shares fill. What is the fill ratio?",["40%","60%","2.5%"],"40%","Executed quantity divided by requested quantity."),
        new("Portfolio","cash","choice","$10,000 cash with $800 reserved. Available cash?",["$9,200","$10,800","$10,000"],"$9,200","Reserved cash is not available to new orders."),
        new("Portfolio","realized","choice","Sell 5 shares at $110 with basis $100 each. Realized P&L before fees?",["$50","$550","$500"],"$50","Proceeds minus removed basis."),
        new("Risk and performance","return","choice","Price increases from $100 to $110. Simple return?",["10%","110%","9.09%"],"10%","Divide the change by the initial value."),
        new("Technical analysis","chart","choice","Trades 100, 102, 99, 101. Candle high?",["102","101","99"],"102","The high is the maximum observed trade price."),
        new("Technical analysis","sma","choice","Closes 100, 102, 104. Three-period SMA?",["102","104","306"],"102","The arithmetic mean is 102."),
        new("Technical analysis","rsi","choice","Does an RSI reading guarantee a reversal?",["No","Yes","Only above 70"],"No","Indicators summarize data; they cannot guarantee future returns."),
        new("Fixed income","bondPricing","choice","A $1,000 zero coupon payment in 2 years at 10% has value approximately?",["$826.45","$907.03","$1,100"],"$826.45","Discount both years: 1000/1.1²."),
        new("Quantitative analysis","volatility","choice","Does higher historical volatility guarantee higher returns?",["No","Yes","Only for stocks"],"No","Volatility measures dispersion, not expected return."),
        new("Risk and performance","drawdown","choice","A portfolio peaks at $120,000 then falls to $90,000. Drawdown magnitude?",["25%","33.33%","30%"],"25%","Divide the decline by the peak."),
        new("Risk and performance","sharpe","choice","What is in the numerator of the Sharpe ratio?",["Return minus risk-free return","Volatility","Maximum drawdown"],"Return minus risk-free return","Excess return is scaled by volatility."),
        new("Options","call","choice","A long call strike $100 expires at spot $115. Payoff per share?",["$15","$0","$115"],"$15","Payoff is max(S−K,0), before premium."),
        new("Options","put","choice","A long put strike $100 expires at spot $85. Payoff per share?",["$15","$0","$85"],"$15","Payoff is max(K−S,0), before premium."),
        new("Quantitative analysis","variance","choice","Can variance be negative?",["No","Yes","Only for negative returns"],"No","It is an average of squared deviations."),
        new("Quantitative analysis","zScore","choice","Observation equals its mean, with positive standard deviation. Z-score?",["0","1","−1"],"0","The numerator x−mean equals zero."),
        new("Trading","orders","choice","Does an accepted working order necessarily mean shares were acquired?",["No","Yes","Only a limit order"],"No","Only confirmed executions change holdings."),
        new("Portfolio","journal","choice","Is a cash reservation itself a settled cash movement?",["No","Yes","Only on a buy"],"No","A reservation is a commitment rather than a debit."),
        new("Portfolio","position","choice","10 shares marked at $102 have value?",["$1,020","$102","$10,200"],"$1,020","Multiply number of shares by the valuation mark."),
        new("Portfolio","marks","choice","Is a valuation mark guaranteed to be executable?",["No","Yes","Only when it is the last price"],"No","A mark estimates value; execution depends on available orders."),
        new("Portfolio","equity","choice","Cash $900 and marked holdings $100. Indicative equity?",["$1,000","$900","$800"],"$1,000","Add total cash and marked holdings."),
        new("Trading","midpoint","choice","Bid $99 and ask $101. Midpoint?",["$100","$99","$101"],"$100","Take the average of the best quotes."),
        new("Trading","depth","choice","What does displayed market depth measure?",["Quantity available at quoted prices","Guaranteed future volume","Company revenue"],"Quantity available at quoted prices","Depth describes resting displayed liquidity, not future fills."),
        new("Trading","imbalance","choice","Bid quantity 60 and ask quantity 40. Displayed imbalance?",["+20%","−20%","+50%"],"+20%","100 × (60−40)/(60+40)."),
        new("Trading","notional","choice","Buy 10 shares at a $90 limit. Maximum order notional before fees?",["$900","$90","$9"],"$900","Multiply price by quantity."),
        new("Execution","estimatedFill","choice","Is a compatible-liquidity preview a confirmed execution?",["No","Yes","Only for market orders"],"No","A preview is based on a snapshot; matching confirms executions."),
        new("Execution","slippage","choice","Buy at $101 against a $100 reference. Execution is?",["$1 per share worse","$1 per share better","Identical"],"$1 per share worse","A higher buy execution price is less favorable than the reference."),
        new("Execution","limitImprovement","choice","A $100 buy limit fills at $99.50. Price improvement per share?",["$0.50","−$0.50","$99.50"],"$0.50","Buying below the limit saves $0.50 per share."),
        new("Execution","fillTime","choice","Does an unfilled order already have a first-fill timestamp?",["No","Yes","Always zero seconds"],"No","A first-fill timestamp needs a confirmed execution."),
        new("Quantitative analysis","microprice","choice","Bid 99 (30 shares), ask 101 (10 shares). Microprice?",["100.50","99.50","100.00"],"100.50","Weight the ask by bid quantity and the bid by ask quantity."),
        new("Quantitative analysis","referenceVwap","choice","Reference $102 and execution VWAP $100. Relative difference?",["+2%","−2%","+102%"],"+2%","Divide reference by VWAP, then subtract one."),
        new("Portfolio","basis","choice","Buy 2 shares at $100 and 3 at $110. Average cost?",["$106","$105","$110"],"$106","Total basis $530 divided by five shares."),
        new("Portfolio","unrealized","choice","10 shares bought at $100 and marked at $105. Unrealized P&L?",["+$50","+$5","+$1,050"],"+$50","Marked value less remaining basis is $50."),
        new("Portfolio","portfolioEquity","choice","Cash $9,400 plus options worth $900. Total equity?",["$10,300","$8,500","$9,400"],"$10,300","Add cash and all valid marked holdings once."),
        new("Risk and performance","allocation","choice","$2,000 in stocks out of $10,000 equity. Stock allocation?",["20%","2%","80%"],"20%","Divide marked stock value by equity."),
        new("Technical analysis","levels","choice","Does drawing a horizontal chart level place an order?",["No","Yes","Only at $100"],"No","A chart drawing is a reference, not an execution instruction."),
        new("Technical analysis","ema","choice","Compared with SMA, an EMA places more emphasis on?",["Recent observations","Old observations only","Future observations"],"Recent observations","Exponential weighting decays with observation age."),
        new("Technical analysis","bands","choice","Do Bollinger Bands guarantee that price stays within them?",["No","Yes","Only during crises"],"No","Bands summarize rolling dispersion; prices can leave them."),
        new("Technical analysis","vwap","choice","One share at $100 and three at $104. VWAP?",["$103","$102","$104"],"$103","Quantity-weighted average is (100+312)/4."),
        new("Technical analysis","macd","choice","MACD line is commonly computed from?",["Fast EMA minus slow EMA","High minus low","Best ask minus best bid"],"Fast EMA minus slow EMA","MACD compares exponential averages at different horizons."),
        new("Technical analysis","atr","choice","What does Average True Range primarily measure?",["Magnitude of price movement","Expected return direction","Order queue priority"],"Magnitude of price movement","True range accounts for trading range and gaps; ATR smooths it."),
        new("Technical analysis","stochastic","choice","Stochastic %K compares the close to what?",["Recent high-low range","Annual coupon","Company assets"],"Recent high-low range","It locates the close within a selected recent price range."),
        new("Risk and performance","riskReward","choice","Entry $100, stop $99, target $102. Reward/risk?",["2:1","1:2","1:1"],"2:1","Reward per share $2, planned risk $1; fills are not guaranteed."),
        new("Options","options","choice","A long option provides?",["A contractual right","An obligation to exercise","Guaranteed profit"],"A contractual right","An option buyer has the contractual right defined by the contract."),
        new("Options","premium","choice","2 contracts, multiplier 100, premium $3. Total premium?",["$600","$6","$300"],"$600","Multiply contracts by multiplier and premium per unit."),
        new("Options","moneyness","choice","Call strike $100 and spot $110. Moneyness?",["In the money","Out of the money","At the money"],"In the money","A call is in the money when spot exceeds strike."),
        new("Options","timeValue","choice","Call premium $6 and intrinsic value $4. Time value?",["$2","$10","$6"],"$2","Premium minus intrinsic value is $2 under this example."),
        new("Options","breakeven","choice","Long call strike $100 and premium $5. Expiry break-even?",["$105","$95","$100"],"$105","At expiry the call payoff must cover the $5 premium."),
        new("Options","expiration","choice","Long European call strike $100 expires at spot $90. Payoff?",["$0","−$10","$10"],"$0","Payoff is max(S−K,0); premium affects profit separately."),
        new("Options","optionMark","choice","2 contracts, multiplier 100, mark $4.50. Value?",["$900","$450","$9"],"$900","Multiply contract count, multiplier and mark."),
        new("Quantitative analysis","logReturn","choice","What is the log return between positive prices P0 and P1?",["ln(P1/P0)","P1−P0","P0/P1"],"ln(P1/P0)","Log return is the natural logarithm of the price ratio."),
        new("Quantitative analysis","rateChange","choice","Reference price 100 to 105. Rate of change?",["+5%","+105%","−5%"],"+5%","Final divided by initial, minus one."),
        new("Quantitative analysis","histogram","choice","What does a return histogram count?",["Observations in return intervals","Only losing trades","Future prices"],"Observations in return intervals","A histogram shows the frequency of observed values in bins."),
        new("Quantitative analysis","skew","choice","Positive skew generally indicates?",["A longer or heavier right tail","A perfectly symmetric distribution","Guaranteed positive return"],"A longer or heavier right tail","Skewness describes asymmetry, not guaranteed profitability."),
        new("Quantitative analysis","kurtosis","choice","Normal distribution theoretical excess kurtosis?",["0","3","1"],"0","Excess kurtosis subtracts three from standardized fourth moment."),
        new("Quantitative analysis","autocorrelation","choice","Lag-one autocorrelation compares?",["A series with its one-period lag","Two different companies only","Prices with future unknown data"],"A series with its one-period lag","It measures linear dependence across adjacent periods."),
        new("Trading","preview","choice","Does an execution preview reserve funds?",["No","Yes","Only when fully matched"],"No","A preview is a local estimate; admission and reservation occur later."),
        new("Execution","previewRatio","choice","Request 10 shares, estimated fill 4. Preview fill ratio?",["40%","60%","25%"],"40%","Estimated fill divided by requested quantity."),
        new("Trading","exit","choice","Own 10 shares, 5 reserved for sales. Available shares?",["5","10","15"],"5","Owned minus reserved equals available shares."),
        new("Trading","bulkCancel","choice","10-share buy limit at $90, 3 filled. Cancel remaining reservation?",["$630","$900","$270"],"$630","Seven unfilled shares at the limit reserve $630."),
        new("Technical analysis","overlay","choice","Does applying a moving average overlay create an order?",["No","Yes","Only for buy orders"],"No","An overlay is a visual analytical tool, not an instruction to trade."),
        new("Technical analysis","lower","choice","Can indicators be unavailable before enough bars accumulate?",["Yes","No","Only for daily bars"],"Yes","Indicators require sufficient observed history, not invented warm-up data."),
        new("Trading","rules","choice","Private duel starts at $25,000 each for two players. Total virtual funding?",["$50,000","$25,000","$75,000"],"$50,000","Two separate starting allocations of $25,000 each."),
        new("Portfolio","isolation","choice","Does an Arena trade automatically alter a personal account?",["No","Yes","Only on a sale"],"No","Accounts are isolated; confirmed trades settle in their own account."),
        new("Options","optionReservations","choice","Own two contracts, one reserved for sale. Available contracts?",["1","2","3"],"1","The reserved contract is unavailable for new sell orders."),
        ];
        var random=new Random(seed);
        return lessonIds.Select(id=>authored.Single(q=>q.Lesson==id)).Select(q=>q with {Options=q.Options.OrderBy(_=>random.Next()).ToArray()}).ToArray();
    }
    public static AcademyQuestion Video(string id)=>id switch {
        "bonds-v1"=>new("Fixed income","bondPricing","choice","Holding cash flows constant, what does a higher discount yield do to a bond price?",["Raises it","Lowers it","Always unchanged"],"Lowers it","Present value falls when the discount rate rises."),
        "stocks-bonds-v1"=>new("Fixed income","bondPricing","choice","Which is an ownership claim?",["A share of stock","A conventional bond"],"A share of stock","Equity is ownership; a bond is a debt claim."),
        _=>throw new ArgumentException("Unknown video.")};
}
