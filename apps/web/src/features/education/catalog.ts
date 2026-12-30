import {featureHelp} from '../arena/api/featureHelp'
import type {FeatureTopic} from '../arena/api/featureHelp'
export const groups = ['Portfolio','Trading','Technical analysis','Quantitative analysis','Execution','Risk and performance','Options','Fixed income','Financial mathematics'] as const
export type Group = typeof groups[number]
export type Lesson = {group:Group;title:string;meaning:string;formula:string;example:string;limits:string;availability:string}
const existingGroups: Record<FeatureTopic,Group> = {bulkCancel:'Trading',depth:'Trading',midpoint:'Trading',spread:'Trading',imbalance:'Trading',riskReward:'Risk and performance',preview:'Trading',notional:'Trading',position:'Portfolio',equity:'Portfolio',orders:'Trading',exit:'Trading',chart:'Technical analysis',overlay:'Technical analysis',lower:'Technical analysis',sma:'Technical analysis',ema:'Technical analysis',bands:'Technical analysis',vwap:'Technical analysis',rsi:'Technical analysis',macd:'Technical analysis',atr:'Technical analysis',stochastic:'Technical analysis',levels:'Technical analysis',rules:'Trading'}
const additions = {
  marketBasics: {"group": "Trading", "title": "How financial markets work", "meaning": "Primary markets issue new securities; secondary markets transfer existing securities between investors.", "formula": "Primary = issuance; secondary = trading", "example": "A company issues new shares; investors later trade them on an exchange.", "limits": "Issuance and secondary trading have different cash-flow recipients.", "availability": "Concept only"},
  bondBasics: {"group": "Fixed income", "title": "What is a bond?", "meaning": "A bond is a debt contract with promised payments of principal and, for coupon bonds, interest.", "formula": "Cash flows = coupons + principal repayment", "example": "A $1,000 bond with a 5% annual coupon pays $50 per year before repayment.", "limits": "Promised payments can be missed; market price can differ from face value.", "availability": "Concept only"},
  etfBasics: {"group": "Portfolio", "title": "Funds and ETFs", "meaning": "A fund pools assets; an ETF is a fund whose shares trade on an exchange.", "formula": "NAV per share = net assets / shares outstanding", "example": "A fund with $1m net assets and 100,000 shares has NAV $10.", "limits": "ETF price may differ from NAV; diversification depends on holdings.", "availability": "Concept only"},
  simpleInterest: {"group": "Financial mathematics", "title": "Simple interest", "meaning": "Interest is earned on the original principal only.", "formula": "FV = P × (1 + r × n)", "example": "$1,000 at 5% for 3 years grows to $1,150.", "limits": "Assumes a constant simple rate and no reinvestment.", "availability": "Concept only"},
  compoundInterest: {"group": "Financial mathematics", "title": "Compound interest", "meaning": "Reinvested interest itself earns interest in subsequent periods.", "formula": "FV = P × (1 + r)^n", "example": "$1,000 at 5% annually for 3 years grows to $1,157.63.", "limits": "Constant annual rate; no fees or additional contributions.", "availability": "Concept only"},
  presentValue: {"group": "Financial mathematics", "title": "Present value and discounting", "meaning": "Discounting converts future cash flows into their equivalent value today at a specified rate.", "formula": "PV = FV / (1 + r)^n", "example": "$1,210 due in 2 years at 10% is worth $1,000 today.", "limits": "Discount rate should reflect horizon, currency and risk.", "availability": "Concept only"},
  annuities: {"group": "Financial mathematics", "title": "Ordinary annuities", "meaning": "An ordinary annuity pays equal cash flows at the end of each period.", "formula": "PV = C × [1 − (1 + r)^(-n)] / r", "example": "Two $100 year-end payments discounted at 10% are worth $173.55.", "limits": "For r = 0, PV = nC; beginning-of-period payments differ.", "availability": "Concept only"},
  couponYield: {"group": "Fixed income", "title": "Coupon rate and current yield", "meaning": "The coupon rate is based on face value; current yield divides annual coupon by market price.", "formula": "Current yield = annual coupon / market price", "example": "A $50 coupon on a bond priced at $950 gives 5.26% current yield.", "limits": "Current yield ignores principal gains or losses and timing.", "availability": "Concept only"},
  yieldMaturity: {"group": "Fixed income", "title": "Yield to maturity", "meaning": "YTM is the constant discount rate equating promised cash flows to market price.", "formula": "P = Σ CF_t / (1 + y)^t", "example": "A zero-coupon bond priced at $900 paying $1,000 in one year has YTM 11.11%.", "limits": "YTM assumes promised payments; realized return may differ.", "availability": "Concept only"},
  duration: {"group": "Fixed income", "title": "Duration and interest-rate risk", "meaning": "Modified duration approximates percentage price sensitivity to small yield changes.", "formula": "ΔP / P ≈ −D_mod × Δy", "example": "Duration 5 and a yield increase of 1 percentage point imply about a 5% price decline.", "limits": "Local approximation; large changes require convexity or full revaluation.", "availability": "Concept only"},
  convexity: {"group": "Fixed income", "title": "Convexity", "meaning": "Convexity captures curvature in the relationship between price and yield.", "formula": "ΔP/P ≈ −D_mod Δy + ½ C (Δy)^2", "example": "For D=5, C=30 and Δy=0.01, estimated change is −4.85%.", "limits": "Assumes consistent yield conventions; some callable bonds have negative convexity.", "availability": "Concept only"},
  yieldCurve: {"group": "Fixed income", "title": "The yield curve", "meaning": "A yield curve plots comparable interest rates against maturity at a particular date.", "formula": "Horizontal axis = maturity; vertical axis = yield", "example": "A two-year yield of 4% and ten-year yield of 3% describe an inverted segment.", "limits": "Par, spot and forward curves are distinct; inversion is not a certain recession signal.", "availability": "Concept only"},
  covariance: {"group": "Quantitative analysis", "title": "Covariance and correlation", "meaning": "Covariance measures joint deviations; correlation standardizes by both standard deviations.", "formula": "ρ = Cov(X,Y)/(σ_X σ_Y)", "example": "Correlation of −1 means perfect opposite linear movement for nonconstant variables.", "limits": "Correlation is not causality; estimates change and can be undefined.", "availability": "Concept only"},
  portfolioDiversification: {"group": "Risk and performance", "title": "Diversification and portfolio variance", "meaning": "Portfolio risk depends on individual volatilities and correlations, not only the number of assets.", "formula": "σ_p² = w₁²σ₁² + w₂²σ₂² + 2w₁w₂ρσ₁σ₂", "example": "Two equally weighted assets with 20% volatility and zero correlation give about 14.14% volatility.", "limits": "Illustrative estimates; diversification does not remove systematic risk.", "availability": "Concept only"},
  valueAtRisk: {"group": "Risk and performance", "title": "Value at Risk and Expected Shortfall", "meaning": "VaR is a loss quantile; Expected Shortfall averages the adverse tail beyond that quantile under a consistent definition.", "formula": "VaR_α = loss quantile at α", "example": "A 95% one-day VaR of $1,000 means the modeled loss exceeds $1,000 on about 5% of days for a continuous calibrated distribution.", "limits": "VaR is not a maximum loss; model and horizon matter.", "availability": "Concept only"},
  monteCarlo: {"group": "Quantitative analysis", "title": "Monte Carlo simulation", "meaning": "Monte Carlo estimates quantities using repeated random draws from an assumed model.", "formula": "Estimated probability = event count / number of trials", "example": "If 80 of 1,000 simulations lose money, estimated loss probability is 8%.", "limits": "Simulation error and model error are separate; assumptions are not facts.", "availability": "Concept only"},
  bondPricing: {group:'Fixed income',title:'Bond prices and yields',meaning:'A bond is a debt claim. Its theoretical value is the discounted value of promised cash flows.',formula:'PV = Σ CFₜ / (1 + y)ᵗ',example:'A cash flow of $1,100 due in one year discounted at 10% is worth $1,000.',limits:'Yield is a simplified discount rate; credit, liquidity, curve shape and compounding conventions matter.',availability:'Concept only'},
  "stocks": {
    "group": "Portfolio",
    "title": "Stocks and ownership",
    "meaning": "A stock represents a share of ownership in a company. QuantDesk records whole shares after confirmed trades.",
    "formula": "Position value = shares × mark",
    "example": "10 shares marked at $102 are worth $1,020.",
    "limits": "Prices can fall; ownership is not a guaranteed return. Arena accounts and personal accounts are separate.",
    "availability": "Arena"
  },
  "cash": {
    "group": "Portfolio",
    "title": "Cash and buying power",
    "meaning": "Total cash includes funds reserved for pending purchases. Available cash is what remains for new orders.",
    "formula": "Available cash = total cash − reserved cash",
    "example": "$10,000 cash with $800 reserved leaves $9,200 available.",
    "limits": "A reservation is not a debit. The server checks affordability; fees or external banking may change future conventions.",
    "availability": "Arena and portfolio"
  },
  "realized": {
    "group": "Portfolio",
    "title": "Realized profit and loss",
    "meaning": "Profit or loss recognized when a holding is sold or settled, relative to the acquisition cost removed.",
    "formula": "Realized P&L = proceeds − removed cost basis",
    "example": "Sell one share at $105 with $100 basis: +$5 before fees.",
    "limits": "A cash deposit is not trading profit. Options expiration can also realize a loss.",
    "availability": "Arena and portfolio"
  },
  "unrealized": {
    "group": "Portfolio",
    "title": "Unrealized profit and loss",
    "meaning": "Marked value of an open position minus its remaining acquisition cost.",
    "formula": "Unrealized P&L = marked value − remaining basis",
    "example": "10 shares bought at $100 and marked at $105: +$50.",
    "limits": "Missing marks make valuation unavailable, not zero. Marked profit is not guaranteed exit proceeds.",
    "availability": "Arena and portfolio"
  },
  "basis": {
    "group": "Portfolio",
    "title": "Weighted average acquisition cost",
    "meaning": "Cost basis is the remaining recorded acquisition cost. Average cost allocates that basis across owned units.",
    "formula": "Average cost = basis / quantity; new basis = old basis + purchase cost",
    "example": "Buy 2 shares at $100 and 3 at $110: basis $530, average $106. Sell 1: remove $106 of basis.",
    "limits": "Do not divide by zero. For options, premium per underlying unit = basis / (contracts × multiplier).",
    "availability": "Arena and portfolio"
  },
  "marks": {
    "group": "Portfolio",
    "title": "Reference prices and market marks",
    "meaning": "A mark is a price used for valuation, which may differ from an executable bid or ask. Arena uses a simulated reference price; personal stock valuation uses recent verified trade marks.",
    "formula": "Marked equity = cash + marked holdings",
    "example": "10 shares marked at $102 contribute $1,020 to equity.",
    "limits": "A stale or missing price must not be silently invented. A zero verified option premium can be a valid mark.",
    "availability": "Arena and portfolio"
  },
  "portfolioEquity": {
    "group": "Portfolio",
    "title": "Portfolio equity and total return",
    "meaning": "Equity combines total cash and marked stocks and options when all required marks are available.",
    "formula": "Equity = cash + stock value + option value",
    "example": "$9,400 cash + $900 options = $10,300 equity.",
    "limits": "Reserved cash is already part of total cash; do not subtract it twice. Current Arena indicative scoring is stock-only until options integration.",
    "availability": "Arena and portfolio"
  },
  "isolation": {
    "group": "Portfolio",
    "title": "Virtual accounts and settlement",
    "meaning": "Personal and competition accounts are separate. Confirmed executions update the appropriate account and cash journal; the Arena begins with its own starting capital.",
    "formula": "Cash after settlement = previous cash + credits − debits",
    "example": "A $500 Arena purchase reduces Arena cash only.",
    "limits": "No real money is traded. Competition gains do not transfer to the personal portfolio. The external bank adapter is a separate integration.",
    "availability": "Arena and portfolio"
  },
  "orderBook": {
    "group": "Trading",
    "title": "Order book, bid and ask",
    "meaning": "The book lists outstanding buy and sell interest for an instrument. Best bid is the highest buy quote; best ask is the lowest sell quote.",
    "formula": "Spread = best ask − best bid",
    "example": "Bid $99.90, ask $100.10: spread $0.20.",
    "limits": "Displayed orders may disappear or fill. Reference price is not an executable quote.",
    "availability": "Arena"
  },
  "limitOrder": {
    "group": "Trading",
    "title": "Limit orders and partial execution",
    "meaning": "A buy limit sets the maximum price; a sell limit sets the minimum. A compatible order can execute partially and leave the remainder resting.",
    "formula": "Remaining = requested − executed (before cancellation)",
    "example": "Buy 10 at limit $100 with only 4 compatible shares: up to 4 may fill and 6 may rest.",
    "limits": "An accepted order is not a completed trade. Only owned unreserved shares can be sold; current Arena ticket is limit-only.",
    "availability": "Arena"
  },
  "marketOrder": {
    "group": "Trading",
    "title": "Market orders",
    "meaning": "A market order seeks immediate execution against available opposing liquidity rather than specifying an ordinary limit price.",
    "formula": "Average fill = Σ(price × quantity) / filled quantity",
    "example": "Buy 3 at $100 and 2 at $101: average $100.40.",
    "limits": "Market orders can encounter slippage and insufficient liquidity. Live market-order admission is not enabled by this education patch.",
    "availability": "Concept only"
  },
  "logReturn": {
    "group": "Quantitative analysis",
    "title": "Logarithmic returns",
    "meaning": "Measures a multiplicative price change in logarithmic units between consecutive observations.",
    "formula": "rₜ = ln(Sₜ / Sₜ₋₁)",
    "example": "100 to 102 gives ln(1.02) ≈ 1.9803%.",
    "limits": "Requires positive prices and consecutive reference steps. Not a simple percentage return.",
    "availability": "Arena"
  },
  "volatility": {
    "group": "Quantitative analysis",
    "title": "Rolling volatility",
    "meaning": "Sample standard deviation of log returns within a complete observation window.",
    "formula": "s = √[Σ(rᵢ − mean r)² / (n − 1)]",
    "example": "Returns −1%, 0%, +1% have sample volatility 1%.",
    "limits": "Per simulated market step, not annualized. Missing steps restart the window.",
    "availability": "Arena"
  },
  "zScore": {
    "group": "Quantitative analysis",
    "title": "Price Z-score",
    "meaning": "Distance of the latest reference price from its recent mean in sample standard deviations.",
    "formula": "z = (latest price − mean price) / sample standard deviation",
    "example": "Prices 100, 101, 102: mean 101, sample deviation 1, latest Z-score +1.",
    "limits": "Undefined for constant prices; a high Z-score is not a reversal guarantee.",
    "availability": "Arena"
  },
  "rateChange": {
    "group": "Quantitative analysis",
    "title": "Rate of change",
    "meaning": "Simple fractional change over the selected complete market-step window.",
    "formula": "ROC = Sₜ / Sₜ₋ₙ − 1",
    "example": "100 to 105 gives +5%.",
    "limits": "Reference prices are not necessarily trade prices. Historical change is not a prediction.",
    "availability": "Arena"
  },
  "variance": {
    "group": "Quantitative analysis",
    "title": "Realized variance",
    "meaning": "Sum of squared log returns over the complete observed window.",
    "formula": "RV = Σ rᵢ²",
    "example": "Returns 0.01 and −0.02 give RV 0.0005.",
    "limits": "Not sample variance about a mean; not annualized. Depends on sampling interval.",
    "availability": "Arena"
  },
  "skew": {
    "group": "Quantitative analysis",
    "title": "Skewness",
    "meaning": "Describes asymmetry of the observed return distribution using central moments.",
    "formula": "mₖ = mean((r − mean r)ᵏ); skew = m₃ / m₂^(3/2)",
    "example": "Positive skew indicates a longer or heavier right tail in a typical asymmetric distribution.",
    "limits": "Descriptive, not bias corrected; requires a full window of at least 20 returns and positive variance.",
    "availability": "Arena"
  },
  "kurtosis": {
    "group": "Quantitative analysis",
    "title": "Excess kurtosis",
    "meaning": "Standardized fourth central moment minus three, sensitive to extreme observations.",
    "formula": "Excess kurtosis = m₄ / m₂² − 3",
    "example": "A theoretical normal distribution has excess kurtosis zero.",
    "limits": "At least 20 returns in a full window and positive variance; short samples are unstable.",
    "availability": "Arena"
  },
  "autocorrelation": {
    "group": "Quantitative analysis",
    "title": "Lag-1 autocorrelation",
    "meaning": "Pearson correlation of adjacent log returns, comparing one-step-lagged return vectors.",
    "formula": "ρ₁ = corr((r₁,…,rₙ₋₁), (r₂,…,rₙ))",
    "example": "Alternating +1%, −1% returns can have correlation −1.",
    "limits": "At least 10 returns and nonconstant paired vectors; not evidence of a reliable trading signal.",
    "availability": "Arena"
  },
  "histogram": {
    "group": "Quantitative analysis",
    "title": "Return distribution",
    "meaning": "A histogram groups observed log returns into intervals and counts their frequency.",
    "formula": "Bin count = number of observations in the interval",
    "example": "Three returns in one interval yield a bin count of 3.",
    "limits": "Observed sample only, not a fitted probability model.",
    "availability": "Arena"
  },
  "referenceVwap": {
    "group": "Quantitative analysis",
    "title": "Reference price versus execution VWAP",
    "meaning": "Compares the current reference mark with quantity-weighted settled trade prices in the selected window.",
    "formula": "Relative difference = reference / trade VWAP − 1",
    "example": "Reference $102 and VWAP $100 give +2%.",
    "limits": "Requires a complete window and verified prints. Not an actual fill or execution slippage.",
    "availability": "Arena"
  },
  "microprice": {
    "group": "Quantitative analysis",
    "title": "Microprice",
    "meaning": "Weights the best ask by bid quantity and best bid by ask quantity, reflecting displayed top-level pressure.",
    "formula": "Microprice = (ask × bid qty + bid × ask qty) / (bid qty + ask qty)",
    "example": "Bid 99 (30 shares), ask 101 (10 shares): microprice 100.50.",
    "limits": "Requires both sides; not an executable price or forecast.",
    "availability": "Arena"
  },
  "estimatedFill": {
    "group": "Execution",
    "title": "Estimated average fill and notional",
    "meaning": "The depth preview walks compatible opposing displayed levels without sending an order.",
    "formula": "Notional = Σ(price × filled shares); average = notional / filled shares",
    "example": "2 shares at $100 and 3 at $101 give $503 notional and $100.60 average.",
    "limits": "Snapshot only; does not reserve assets or guarantee fills. Fees excluded.",
    "availability": "Arena"
  },
  "previewRatio": {
    "group": "Execution",
    "title": "Estimated fill ratio and depth consumed",
    "meaning": "Measures what fraction of the hypothetical request could fill and what fraction of visible opposing depth it would consume.",
    "formula": "Fill ratio = estimated filled / requested; depth consumed = estimated filled / opposing displayed qty",
    "example": "Request 10, fill 4 out of 8 displayed: 40% fill and 50% depth consumed.",
    "limits": "No execution occurs; price constraints and future book changes matter.",
    "availability": "Arena"
  },
  "slippage": {
    "group": "Execution",
    "title": "Estimated slippage and midpoint cost",
    "meaning": "Adverse signed difference between the estimated average execution price and a benchmark (best opposite quote or midpoint).",
    "formula": "Cost (bps) = 10,000 × side sign × (average − benchmark) / benchmark; Buy +1, Sell −1",
    "example": "Buy average $101 versus best ask $100: +100 bps estimated slippage.",
    "limits": "Snapshot estimate only. Actual historical arrival slippage and effective spread are unavailable in this Arena API.",
    "availability": "Arena"
  },
  "fillRatio": {
    "group": "Execution",
    "title": "Accepted-order fill ratio",
    "meaning": "Measures settled shares from the participant's accepted orders against their original requested quantities.",
    "formula": "Fill ratio = settled owned shares / accepted original quantity",
    "example": "5 settled shares from accepted orders totaling 55 shares: 9.09%.",
    "limits": "Includes accepted open and cancelled remainders; counts verified own fills, not market-wide volume.",
    "availability": "Arena"
  },
  "limitImprovement": {
    "group": "Execution",
    "title": "Limit price improvement",
    "meaning": "Measures favorable execution versus the participant's own limit, weighted by executed shares.",
    "formula": "Buy edge = limit − fill; sell edge = fill − limit; dollars = Σ(q × edge); bps = 10,000 × dollars / filled limit notional",
    "example": "10 bought at $99.98 with a $100 limit save $0.20 (2 bps).",
    "limits": "Not arrival-price slippage, causal market impact or effective spread.",
    "availability": "Arena"
  },
  "fillTime": {
    "group": "Execution",
    "title": "Admission-to-fill timing",
    "meaning": "Elapsed time from order admission to settled execution. The weighted metric weights elapsed milliseconds by filled shares; first-fill mean weights each filled order once.",
    "formula": "Weighted time = Σ(q × elapsed ms) / Σ q; mean first fill = mean(min elapsed per filled order)",
    "example": "2 shares at 100 ms and 3 at 200 ms: weighted time 160 ms.",
    "limits": "Includes resting time, not network latency. Unfilled orders do not contribute.",
    "availability": "Arena"
  },
  "return": {
    "group": "Risk and performance",
    "title": "Competition return",
    "meaning": "Fractional change in equity from the initial competition capital to final equity.",
    "formula": "Return = (final equity − initial equity) / initial equity",
    "example": "$10,000 to $10,900: +9%.",
    "limits": "Uses virtual capital. A forfeit can determine the winner independently of financial return.",
    "availability": "Arena"
  },
  "drawdown": {
    "group": "Risk and performance",
    "title": "Maximum drawdown",
    "meaning": "Largest peak-to-trough decline in sampled portfolio equity, expressed as a positive fraction.",
    "formula": "MDD = max((running peak − equity) / running peak)",
    "example": "Equity peaks at $110 then falls to $99: 10% drawdown.",
    "limits": "Sampled equity can miss intraperiod losses. Not a forecast of maximum future loss.",
    "availability": "Arena"
  },
  "sharpe": {
    "group": "Risk and performance",
    "title": "Period Sharpe ratio",
    "meaning": "Mean simple equity return divided by sample standard deviation of complete equally spaced periods, with zero risk-free rate in this simulation.",
    "formula": "Period Sharpe = mean(period returns) / sample SD",
    "example": "Mean 0.2% and standard deviation 0.4% gives 0.5.",
    "limits": "Not annualized; requires at least two complete periods and positive volatility. Short final interval excluded.",
    "availability": "Arena"
  },
  "options": {
    "group": "Options",
    "title": "Options fundamentals",
    "meaning": "An option gives its holder a right, not an obligation, under specified terms. A call benefits from an underlying price above its strike at expiry; a put from below.",
    "formula": "Contract cost = premium × multiplier × number of contracts",
    "example": "Two contracts at $3 per unit, multiplier 100, cost $600.",
    "limits": "Current accounting foundation is long-only, European and cash-settled. Live option trading needs integration; examples do not create holdings.",
    "availability": "Accounting foundation"
  },
  "call": {
    "group": "Options",
    "title": "Long call",
    "meaning": "A call has positive intrinsic value when the underlying settlement price exceeds the strike.",
    "formula": "Payoff = q × multiplier × max(Sₜ − K, 0); P&L = payoff − basis",
    "example": "One call, strike $100, premium $3, multiplier 100, expiry price $110: payoff $1,000, net +$700.",
    "limits": "At expiry at or below strike, payoff is zero; acquisition premium is lost. Before expiry the quoted price can differ from intrinsic value.",
    "availability": "Accounting foundation"
  },
  "put": {
    "group": "Options",
    "title": "Long put",
    "meaning": "A put has positive intrinsic value when the underlying settlement price is below the strike.",
    "formula": "Payoff = q × multiplier × max(K − Sₜ, 0); P&L = payoff − basis",
    "example": "One put, strike $100, premium $3, multiplier 100, expiry price $90: payoff $1,000, net +$700.",
    "limits": "At expiry at or above strike, payoff is zero. Long puts are not short-selling the underlying.",
    "availability": "Accounting foundation"
  },
  "premium": {
    "group": "Options",
    "title": "Premium, strike, multiplier and maturity",
    "meaning": "Premium is the contract price per underlying unit in this accounting convention; strike is the contractual price; multiplier defines units per contract; maturity defines expiry.",
    "formula": "Cost = contracts × multiplier × premium",
    "example": "2 contracts × 100 × $3 = $600; strike $100 is not the purchase price.",
    "limits": "Contract terms come from the authoritative instrument provider; multiplier need not be 100.",
    "availability": "Accounting foundation"
  },
  "optionMark": {
    "group": "Options",
    "title": "Option valuation and cost basis",
    "meaning": "Option mark is the supplied current premium, distinct from underlying price and strike. Average acquisition premium reflects remaining basis.",
    "formula": "Value = q × multiplier × mark; unrealized P&L = value − basis",
    "example": "2 contracts, multiplier 100, mark $4.50, basis $600: value $900, profit $300.",
    "limits": "No provider mark means unavailable, not a fabricated price. A verified zero mark differs from missing data.",
    "availability": "Accounting foundation"
  },
  "expiration": {
    "group": "Options",
    "title": "Expiration and cash settlement",
    "meaning": "At European maturity the authoritative settlement price determines payoff. The remaining position is closed and cash settlement recognized once.",
    "formula": "Call: max(Sₜ − K,0); put: max(K − Sₜ,0), multiplied by quantity and multiplier",
    "example": "A call at strike $100 and expiry price $90 settles at zero and realizes the remaining premium loss.",
    "limits": "Do not substitute a browser quote or wall-clock timestamp for authoritative settlement. No live option expiry activation in this patch.",
    "availability": "Accounting foundation"
  },
  "optionReservations": {
    "group": "Options",
    "title": "Contract reservations and no short selling",
    "meaning": "Sell reservations protect owned contracts while buys reserve cash at the permitted limit.",
    "formula": "Available contracts = owned − reserved; buy reserve = quantity × multiplier × limit premium",
    "example": "Own 2, reserve 1 for sale: only 1 remains available. Buy 2 at limit $4 and multiplier 100 reserves $800.",
    "limits": "Partial fills release only the reconciled portion; cancelling does not reverse fills. Cannot sell unowned contracts.",
    "availability": "Accounting foundation"
  },
  "moneyness": {
    "group": "Options",
    "title": "In, at and out of the money",
    "meaning": "Moneyness describes intrinsic value relative to strike. A call is in the money above strike; a put below strike. At the money means underlying price equals strike.",
    "formula": "Call intrinsic value = max(S − K, 0); put = max(K − S, 0)",
    "example": "At strike $100 and spot $105 the call has $5 intrinsic value per unit and the put has zero.",
    "limits": "Being in the money is not the same as being profitable after paying the premium.",
    "availability": "Accounting foundation"
  },
  "breakeven": {
    "group": "Options",
    "title": "Option break-even and maximum loss",
    "meaning": "At expiry, a long option breaks even when its payoff exactly equals its acquisition premium.",
    "formula": "Call break-even = K + p; put break-even = K − p; max loss = p × multiplier × quantity",
    "example": "Strike $100 and premium $3: call break-even $103, put $97. One contract of 100 units risks $300 before fees.",
    "limits": "Put break-even is attainable only if K − p is nonnegative. Assumes long positions, cash settlement and no fees.",
    "availability": "Accounting foundation"
  },
  "timeValue": {
    "group": "Options",
    "title": "Intrinsic value and time value",
    "meaning": "For a conventional option, its premium may differ from immediate intrinsic value because time remains and the price reflects contract terms, uncertainty, rates and other factors.",
    "formula": "Time value (conventional definition) = premium − intrinsic value",
    "example": "A call priced $6 with spot $104 and strike $100 has $4 intrinsic value and $2 time value.",
    "limits": "For European options this difference need not always be positive. This is an explanation, not a pricing model or a substitute for provider marks.",
    "availability": "Concept only"
  },
  "allocation": {
    "group": "Risk and performance",
    "title": "Allocation and concentration",
    "meaning": "Allocation describes the share of portfolio equity attributable to cash and each marked asset. Concentration describes dependence on a small number of exposures.",
    "formula": "Weight = asset value / total marked equity",
    "example": "With equity $10,000 and stocks worth $2,000, stock weight is 20%.",
    "limits": "Requires valid marks and positive equity. Options market value is not the same as underlying notional exposure. Diversification does not eliminate loss.",
    "availability": "Concept only"
  },
  "journal": {
    "group": "Portfolio",
    "title": "Financial transaction journal",
    "meaning": "A cash journal records settled credits and debits, including initial virtual funding. It provides evidence to reconcile the account cash balance.",
    "formula": "Closing cash = opening cash + sum of settled cash movements",
    "example": "A $10,000 funding credit followed by a $600 purchase debit leaves $9,400 cash.",
    "limits": "Reservations are commitments, not settled cash movements. A cash balance chart is not an equity performance chart.",
    "availability": "Arena and portfolio"
  }
} satisfies Record<string,Lesson>
export type LessonId = FeatureTopic | keyof typeof additions
export const lessons = {...Object.fromEntries(Object.entries(featureHelp).map(([id,lesson])=>[id,{...lesson,group:existingGroups[id as FeatureTopic],availability:'Arena'}])),...additions} as Record<LessonId,Lesson>
export const lessonIds = Object.keys(lessons) as LessonId[]
export function isLessonId(id:string):id is LessonId {return Object.prototype.hasOwnProperty.call(lessons,id)}
export function lessonHref(id:LessonId){return `#education/${id}`}
export function lessonFromHash(hash:string):LessonId|null {const match=/^#education\/([A-Za-z0-9]+)$/.exec(hash);return match&&isLessonId(match[1])?match[1]:null}
export function searchLessons(query:string,group:Group|'All'='All'){const terms=query.toLowerCase().trim().split(/\s+/).filter(Boolean);return lessonIds.filter(id=>{const l=lessons[id];const text=[id,l.group,l.title,l.meaning,l.formula,l.example,l.limits,l.availability].join(' ').toLowerCase();return (group==='All'||l.group===group)&&terms.every(t=>text.includes(t))})}
