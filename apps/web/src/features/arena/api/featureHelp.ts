// Educational descriptions of the actual workstation formulas; no execution logic.
export const featureHelp = {
  "bulkCancel": {
    "title": "Bulk cancellation and replacement",
    "meaning": "Cancel your selected accepted working orders, one at a time. A reconciled cancellation releases only the unfilled remainder. Prepare replacement copies that remainder into a fresh ticket without placing an order.",
    "formula": "Unfilled quantity = original quantity − executed quantity; released BUY cash = unfilled quantity × original limit; released SELL shares = unfilled quantity.",
    "example": "A 10-share BUY at $90 has filled 3 shares. Cancelling its remaining 7 releases $630 of reserved cash. A replacement draft starts with 7 shares; review before confirming.",
    "limits": "Not atomic. Orders may fill during cancellation. Unknown outcomes stop the batch and retain the command ID. A replacement is a new order, with new price-time priority and asset checks. No automatic replacement or rollback of fills."
  },
  "depth": {
    "title": "Market depth",
    "meaning": "Depth adds displayed shares from the best quote outward. Midpoint is the central quoted price; spread measures the gap between best ask and bid; imbalance compares displayed bid and ask quantities.",
    "formula": "Dₖ = q₁ + … + qₖ; M = (bid + ask)/2; spread (bps) = 10,000 × (ask − bid)/M; imbalance (%) = 100 × (B − A)/(B + A)",
    "example": "Bid $100.08 and ask $100.18 give midpoint $100.13 and spread 9.99 bps. With 40 displayed shares per side, imbalance is 0%.",
    "limits": "Up to ten levels per side. Midpoint/spread require both sides; imbalance is undefined when both sides are empty. These are snapshot measures, not fill guarantees or price forecasts."
  },
  "midpoint": {
    "title": "Midpoint",
    "meaning": "The central quoted price between the highest bid and lowest ask.",
    "formula": "M = (best bid + best ask) / 2",
    "example": "Bid $100.08 and ask $100.18 give midpoint $100.13.",
    "limits": "Requires both sides. Not an executable quote or the synthetic reference mark."
  },
  "spread": {
    "title": "Bid–ask spread",
    "meaning": "Difference between the best selling and buying prices. The relative spread expresses trading friction in basis points.",
    "formula": "Spread = ask − bid; spread (bps) = 10,000 × spread / midpoint",
    "example": "A $0.10 spread at midpoint $100.13 is 9.99 bps (about 0.0999%). 1 bp = 0.01%.",
    "limits": "Quoted spread only; actual trading cost also depends on depth, price moves and execution."
  },
  "imbalance": {
    "title": "Displayed depth imbalance",
    "meaning": "Compares total displayed bid shares B with total displayed ask shares A.",
    "formula": "Imbalance (%) = 100 × (B − A) / (B + A)",
    "example": "B = 60, A = 40 gives +20%; B = A gives 0%.",
    "limits": "Undefined if both sides are empty. Measures resting displayed orders, not trade flow or a prediction."
  },
  "riskReward": {
    "title": "Long-position risk / reward",
    "meaning": "For a hypothetical buy at the ticket limit E, choose a stop S below entry and a target T above entry; q is the requested quantity.",
    "formula": "Risk = q × (E − S); reward = q × (T − E); reward/risk = reward ÷ risk",
    "example": "40 shares at $100, stop $99.50, target $101: $20 risk, $40 reward, 2:1 reward/risk.",
    "limits": "Planning only; no stop or target orders are placed. Assumes full fills at these prices, no fees or slippage. Does not estimate probability or guarantee maximum loss."
  },
  "preview": {
    "title": "Execution preview",
    "meaning": "Compatible liquidity is the sum of displayed opposite-side shares at prices satisfying your limit, capped at the requested quantity. The full requested order must pass the local cash or share checks.",
    "formula": "Eligible = compatible quantity if local account checks pass; otherwise 0. Potential resting = requested − eligible (only when eligible for admission).",
    "example": "BUY 40 at the best ask with 20 displayed there: 20 may execute and 20 may rest, if the full order is affordable.",
    "limits": "Snapshot estimate, not an execution or reservation. Liquidity and account state may change; backend decides."
  },
  "notional": {
    "title": "Order notional and available assets",
    "meaning": "The ticket estimates requested quantity times limit price, not actual execution cost or proceeds.",
    "formula": "Notional = q × limit; available cash = total cash − reserved cash; available shares = owned − reserved",
    "example": "BUY 40 at $99.93 has $3,997.20 limit notional.",
    "limits": "A buy reserves at the limit; actual fills may improve the price. Sell orders require owned unreserved shares."
  },
  "position": {
    "title": "Indicative position values",
    "meaning": "Uses all owned shares, actual remaining acquisition cost basis C and the reference mark S.",
    "formula": "Average entry = C / q; reference value = q × S; unrealized P&L = q × S − C",
    "example": "10 shares with $1,000 cost basis at $102 reference mark: average $100, value $1,020, unrealized +$20.",
    "limits": "Average undefined at zero shares; missing basis is unavailable. Marked value is not guaranteed liquidation proceeds."
  },
  "equity": {
    "title": "Indicative equity and total P&L",
    "meaning": "Cash balance plus marked value of all owned shares. Reservations do not reduce total cash.",
    "formula": "Equity = cash balance + Σ(q × S); total P&L = equity − starting capital",
    "example": "Cash $998.80 + 40 × $100.12 = $5,003.60 equity; with $5,000 start, P&L +$3.60.",
    "limits": "Uses reference marks, not live exit proceeds. Official scoring uses the authoritative final mark and reconciled fills. A forfeiture can decide the outcome independently of equity."
  },
  "orders": {
    "title": "Order status filters",
    "meaning": "Working / pending shows active reservations or unreconciled submission or cancellation. Terminal shows the remaining orders.",
    "formula": "Filled quantity / requested quantity; remaining = requested − filled (before release)",
    "example": "A 40-share order with 20 filled can remain open for 20.",
    "limits": "Accepted does not mean filled. Released or cancelled quantities are no longer executable."
  },
  "exit": {
    "title": "Prepare exit",
    "meaning": "Prepares a sell limit ticket for available owned shares, using the current best bid.",
    "formula": "Available shares = owned − reserved",
    "example": "10 owned and 5 reserved means up to 5 shares can be prepared.",
    "limits": "Does not submit an order. Review and confirm SELL. Requires valid quote, fresh state and no unresolved command; execution is not guaranteed."
  },
  "chart": {
    "title": "Chart source, bars and volume",
    "meaning": "Reference OHLC summarizes observed synthetic reference prices. Trade OHLC summarizes verified executions. Open/close are first/last, high/low are extremes.",
    "formula": "O = first; H = max; L = min; C = last; volume = Σ matched shares",
    "example": "A 15-second bar groups observations within that interval.",
    "limits": "Reference bars are not trade prices; volume counts each fill once. Missing bars are not fabricated; current bar may be incomplete."
  },
  "overlay": {
    "title": "Chart overlays",
    "meaning": "Choose SMA, EMA, Bollinger bands or execution VWAP to view the calculation on the price chart.",
    "formula": "Each selected overlay has its own information control.",
    "example": "Use 5-second intervals for more observed bars in a short competition.",
    "limits": "Indicators describe history, not guaranteed future price movements."
  },
  "lower": {
    "title": "Lower indicator panel",
    "meaning": "Choose RSI, MACD, ATR or Stochastic %K for a separate indicator chart.",
    "formula": "Each selected indicator has its own information control.",
    "example": "Periods count observed bars, not seconds.",
    "limits": "No fabricated warm-up data. Indicators may be unavailable until enough bars accumulate."
  },
  "sma": {
    "title": "Simple moving average (SMA)",
    "meaning": "Arithmetic mean of the last n observed closing prices.",
    "formula": "SMAₜ = Σ Cᵢ / n (last n closes)",
    "example": "Closes 100, 101, 102 give SMA₃ = 101.",
    "limits": "Needs n bars. Smooths history and lags price changes."
  },
  "ema": {
    "title": "Exponential moving average (EMA)",
    "meaning": "Weights recent closes more heavily; seeded with the first n-bar SMA.",
    "formula": "α = 2/(n+1); EMAₜ = EMAₜ₋₁ + α × (Cₜ − EMAₜ₋₁)",
    "example": "For n=3, previous EMA=101 and close=103, new EMA=102.",
    "limits": "Needs n observed bars for initialization. Not a forecast."
  },
  "bands": {
    "title": "Bollinger bands",
    "meaning": "A moving average with upper and lower bands two population standard deviations away.",
    "formula": "μ = SMAₙ; σ = √[Σ(Cᵢ − μ)²/n]; bands = μ ± 2σ",
    "example": "Closes 100, 102 give μ=101, σ=1, bands 99 and 103.",
    "limits": "Needs n bars; bands are not confidence intervals or guaranteed support/resistance."
  },
  "vwap": {
    "title": "Execution VWAP",
    "meaning": "Average of actual settled execution prices weighted by matched shares. The chart is match-anchored; the quantitative workspace uses the selected observation window.",
    "formula": "VWAP = Σ(pᵢ × qᵢ) / Σ qᵢ",
    "example": "10 shares at $100 and 30 at $102 give VWAP $101.50.",
    "limits": "Verified fills only, counted once. Undefined before any fills. Not an OHLC approximation or future quote."
  },
  "rsi": {
    "title": "Relative strength index (RSI 14)",
    "meaning": "Compares smoothed positive and negative close changes over 14 observations using Wilder smoothing.",
    "formula": "g=max(ΔC,0); l=max(−ΔC,0); G=(13Gprev+g)/14; L=(13Lprev+l)/14; RSI=100−100/(1+G/L)",
    "example": "Equal average gain and loss gives RSI 50. First averages use 14 changes.",
    "limits": "Needs 15 closes. Flat series = 50; gains only = 100; losses only = 0. Not a reversal guarantee."
  },
  "macd": {
    "title": "MACD 12/26/9",
    "meaning": "Difference of fast and slow EMAs, with a smoothed signal and histogram.",
    "formula": "MACD=EMA₁₂−EMA₂₆; signal=EMA₉(MACD); histogram=MACD−signal",
    "example": "Fast EMA 101, slow EMA 100 and signal 0.5 give MACD 1 and histogram 0.5.",
    "limits": "MACD needs 26 closes; signal needs 34. EMAs seeded by SMA. Historical momentum, not a trade signal guarantee."
  },
  "atr": {
    "title": "Average true range (ATR 14)",
    "meaning": "Measures typical bar range including gaps from previous close. Uses Wilder smoothing.",
    "formula": "TR=max(H−L, |H−Cprev|, |L−Cprev|); ATR=(13ATRprev+TR)/14",
    "example": "High 103, low 101, previous close 100 gives TR 3.",
    "limits": "First TR uses H−L; first ATR averages 14 TRs. Dollar volatility measure, not direction."
  },
  "stochastic": {
    "title": "Stochastic %K 14",
    "meaning": "Locates the current close within the high-low range of the last 14 observed bars.",
    "formula": "%K = 100 × (C−lowest low)/(highest high−lowest low)",
    "example": "Close 104 within 100–110 gives 40%.",
    "limits": "Needs 14 bars; undefined if range is zero. Not a probability or reversal guarantee."
  },
  "levels": {
    "title": "Horizontal chart levels",
    "meaning": "A user-entered price reference line on the chart.",
    "formula": "y corresponds to the entered price; no indicator calculation.",
    "example": "Add $100 as a visual reference.",
    "limits": "Local drawing only. Does not create alerts, support/resistance predictions or orders."
  },
  "rules": {
    "title": "Private competition configuration",
    "meaning": "Choose the duration and virtual starting capital for a private duel. Both players accept the same settings before starting.",
    "formula": "Total player funding = 2 × per-player starting capital; final equity determines normal winner.",
    "example": "15 minutes and $25,000 per player gives $50,000 total player funding.",
    "limits": "Private presets only; public queue terms remain fixed. Virtual funds, not personal portfolio money."
  }
} as const
export type FeatureTopic = keyof typeof featureHelp
