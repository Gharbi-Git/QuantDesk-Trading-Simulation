import {lessons} from './catalog'
import type {LessonId} from './catalog'
export type Course={id:string;title:string;level:string;description:string;art:string;units:{title:string;ids:LessonId[]}[]}
export const courses:Course[]=[
  {
    "id": "markets",
    "title": "Financial Markets Fundamentals",
    "level": "Beginner",
    "description": "Understand the instruments and institutions behind financial markets.",
    "art": "market",
    "units": [
      {
        "title": "Market foundations",
        "ids": [
          "marketBasics",
          "stocks",
          "etfBasics"
        ]
      },
      {
        "title": "Valuation and ownership",
        "ids": [
          "position",
          "marks",
          "equity"
        ]
      }
    ]
  },
  {
    "id": "trading",
    "title": "Trading & Market Mechanics",
    "level": "Beginner",
    "description": "Read an order book and understand what actually happens when you trade.",
    "art": "trade",
    "units": [
      {
        "title": "Quotes and liquidity",
        "ids": [
          "orderBook",
          "spread",
          "midpoint",
          "depth",
          "imbalance"
        ]
      },
      {
        "title": "Orders and execution",
        "ids": [
          "marketOrder",
          "limitOrder",
          "notional",
          "estimatedFill",
          "fillRatio",
          "slippage",
          "limitImprovement",
          "fillTime",
          "microprice",
          "referenceVwap"
        ]
      }
    ]
  },
  {
    "id": "math",
    "title": "Financial Mathematics",
    "level": "Beginner",
    "description": "Build intuition for interest, discounting and recurring cash flows.",
    "art": "math",
    "units": [
      {
        "title": "Growth and time",
        "ids": [
          "simpleInterest",
          "compoundInterest"
        ]
      },
      {
        "title": "Discounting cash flows",
        "ids": [
          "presentValue",
          "annuities"
        ]
      }
    ]
  },
  {
    "id": "portfolio",
    "title": "Portfolio Management",
    "level": "Intermediate",
    "description": "Track capital, cost basis and portfolio performance.",
    "art": "pie",
    "units": [
      {
        "title": "Managing holdings",
        "ids": [
          "cash",
          "basis",
          "realized",
          "unrealized",
          "portfolioEquity"
        ]
      },
      {
        "title": "Portfolio construction",
        "ids": [
          "return",
          "allocation",
          "portfolioDiversification"
        ]
      }
    ]
  },
  {
    "id": "technical",
    "title": "Technical Analysis",
    "level": "Intermediate",
    "description": "Understand price charts and technical indicators without treating them as guarantees.",
    "art": "trade",
    "units": [
      {
        "title": "Reading the chart",
        "ids": [
          "chart",
          "levels",
          "sma",
          "ema"
        ]
      },
      {
        "title": "Indicators and signals",
        "ids": [
          "bands",
          "vwap",
          "rsi",
          "macd",
          "atr",
          "stochastic"
        ]
      }
    ]
  },
  {
    "id": "fixed",
    "title": "Fixed Income",
    "level": "Intermediate",
    "description": "Value bonds and understand yield and interest-rate risk.",
    "art": "bond",
    "units": [
      {
        "title": "Bond valuation",
        "ids": [
          "bondBasics",
          "bondPricing",
          "couponYield",
          "yieldMaturity"
        ]
      },
      {
        "title": "Rate risk",
        "ids": [
          "duration",
          "convexity",
          "yieldCurve"
        ]
      }
    ]
  },
  {
    "id": "risk",
    "title": "Financial Risk Management",
    "level": "Intermediate",
    "description": "Measure uncertainty, losses and risk-adjusted performance.",
    "art": "risk",
    "units": [
      {
        "title": "Measuring risk",
        "ids": [
          "volatility",
          "drawdown",
          "sharpe",
          "riskReward"
        ]
      },
      {
        "title": "Tail risk",
        "ids": [
          "valueAtRisk"
        ]
      }
    ]
  },
  {
    "id": "options",
    "title": "Options & Derivatives",
    "level": "Advanced",
    "description": "Understand rights, premiums, expiry and nonlinear payoffs.",
    "art": "options",
    "units": [
      {
        "title": "Contracts and payoffs",
        "ids": [
          "options",
          "call",
          "put",
          "premium",
          "moneyness"
        ]
      },
      {
        "title": "Valuation and settlement",
        "ids": [
          "timeValue",
          "breakeven",
          "expiration",
          "optionMark"
        ]
      }
    ]
  },
  {
    "id": "quant",
    "title": "Quantitative Finance",
    "level": "Advanced",
    "description": "Analyze return distributions, dependence and simulated outcomes.",
    "art": "quant",
    "units": [
      {
        "title": "Return statistics",
        "ids": [
          "logReturn",
          "rateChange",
          "variance",
          "zScore",
          "histogram"
        ]
      },
      {
        "title": "Dependence and simulation",
        "ids": [
          "skew",
          "kurtosis",
          "autocorrelation",
          "covariance",
          "monteCarlo"
        ]
      }
    ]
  },
  {
    "id": "guide",
    "title": "QuantDesk Trading Guide",
    "level": "Reference",
    "description": "Learn platform-specific order controls, account isolation and reconciliation.",
    "art": "guide",
    "units": [
      {
        "title": "Trading workstation",
        "ids": [
          "orders",
          "preview",
          "previewRatio",
          "exit",
          "bulkCancel",
          "overlay",
          "lower",
          "rules"
        ]
      },
      {
        "title": "Account and settlement",
        "ids": [
          "isolation",
          "journal",
          "optionReservations"
        ]
      }
    ]
  }
]
export const courseLessons=(c:Course)=>c.units.flatMap(u=>u.ids)
export const courseFor=(id:LessonId)=>courses.find(c=>courseLessons(c).includes(id))
export type Check={prompt:string;options:string[];answer:string;explanation:string}
export const checks:Partial<Record<LessonId,Check>>={
  "marketBasics": {
    "prompt": "Who receives the proceeds of an ordinary secondary-market stock sale?",
    "options": [
      "The selling investor",
      "The issuing company automatically",
      "The central bank"
    ],
    "answer": "The selling investor",
    "explanation": "The issuing company receives funds when it issues securities in the primary market. A secondary-market sale transfers proceeds to the selling investor."
  },
  "bondBasics": {
    "prompt": "What does a bond normally represent?",
    "options": [
      "A debt claim",
      "An ownership share",
      "A guaranteed risk-free investment"
    ],
    "answer": "A debt claim",
    "explanation": "A bond is a debt claim: the issuer promises specified payments. It does not convey ordinary equity ownership, and repayment is not guaranteed."
  },
  "etfBasics": {
    "prompt": "Which measure divides fund net assets by shares outstanding?",
    "options": [
      "NAV per share",
      "Bid–ask spread",
      "Coupon rate"
    ],
    "answer": "NAV per share",
    "explanation": "Net asset value per share divides fund net assets by outstanding shares. Market price may differ from NAV."
  },
  "simpleInterest": {
    "prompt": "$1,000 at 5% simple interest for 3 years grows to?",
    "options": [
      "$1,150",
      "$1,157.63",
      "$1,050"
    ],
    "answer": "$1,150",
    "explanation": "$1,000 at 5% for 3 years grows to $1,150. Assumes a constant simple rate and no reinvestment."
  },
  "compoundInterest": {
    "prompt": "$1,000 at 10% compounded annually for 2 years grows to?",
    "options": [
      "$1,210",
      "$1,200",
      "$1,100"
    ],
    "answer": "$1,210",
    "explanation": "Reinvest interest after each year: $1,000 × 1.10 × 1.10 = $1,210, assuming annual compounding and no fees."
  },
  "presentValue": {
    "prompt": "$1,210 in two years discounted at 10% is worth?",
    "options": [
      "$1,000",
      "$1,100",
      "$1,210"
    ],
    "answer": "$1,000",
    "explanation": "$1,210 due in 2 years at 10% is worth $1,000 today. Discount rate should reflect horizon, currency and risk."
  },
  "annuities": {
    "prompt": "When does an ordinary annuity pay?",
    "options": [
      "At the end of each period",
      "At the start of each period",
      "Only at maturity"
    ],
    "answer": "At the end of each period",
    "explanation": "An ordinary annuity pays at the end of each period. An annuity due instead pays at the beginning."
  },
  "couponYield": {
    "prompt": "A $50 annual coupon on a $1,000 face value bond priced at $800 has current yield?",
    "options": [
      "6.25%",
      "5%",
      "8%"
    ],
    "answer": "6.25%",
    "explanation": "Current yield is $50 / $800 = 6.25%. The coupon rate is $50 / $1,000 = 5%."
  },
  "yieldMaturity": {
    "prompt": "A $900 zero coupon bond pays $1,000 in one year. YTM?",
    "options": [
      "11.11%",
      "10%",
      "9%"
    ],
    "answer": "11.11%",
    "explanation": "A zero-coupon bond priced at $900 paying $1,000 in one year has YTM 11.11%. YTM assumes promised payments; realized return may differ."
  },
  "duration": {
    "prompt": "Modified duration 5, yield rises 1 percentage point. Approximate price change?",
    "options": [
      "−5%",
      "+5%",
      "−1%"
    ],
    "answer": "−5%",
    "explanation": "Duration 5 and a yield increase of 1 percentage point imply about a 5% price decline. Local approximation; large changes require convexity or full revaluation."
  },
  "convexity": {
    "prompt": "What does convexity improve?",
    "options": [
      "Approximation for larger yield changes",
      "Coupon payment certainty",
      "Order execution speed"
    ],
    "answer": "Approximation for larger yield changes",
    "explanation": "Duration captures first-order price sensitivity; convexity adds curvature, improving the approximation for larger changes."
  },
  "yieldCurve": {
    "prompt": "When short yields exceed long yields, the segment is called?",
    "options": [
      "Inverted",
      "Flat",
      "Always upward sloping"
    ],
    "answer": "Inverted",
    "explanation": "A two-year yield of 4% and ten-year yield of 3% describe an inverted segment. Par, spot and forward curves are distinct; inversion is not a certain recession signal."
  },
  "covariance": {
    "prompt": "What is the range of a defined correlation?",
    "options": [
      "−1 to +1",
      "0 to 100",
      "Any positive value"
    ],
    "answer": "−1 to +1",
    "explanation": "Correlation is standardized covariance, bounded between −1 and +1 when both standard deviations are positive."
  },
  "portfolioDiversification": {
    "prompt": "Holding volatilities and positive weights fixed, lower correlation generally does what?",
    "options": [
      "Reduces portfolio variance",
      "Raises portfolio variance",
      "Guarantees positive return"
    ],
    "answer": "Reduces portfolio variance",
    "explanation": "With positive weights and fixed positive volatilities, lowering correlation reduces the covariance term 2w₁w₂ρσ₁σ₂ and therefore portfolio variance."
  },
  "valueAtRisk": {
    "prompt": "Does a 95% VaR of $1,000 cap losses at $1,000?",
    "options": [
      "No",
      "Yes",
      "Only for equities"
    ],
    "answer": "No",
    "explanation": "A 95% one-day VaR of $1,000 means the modeled loss exceeds $1,000 on about 5% of days for a continuous calibrated distribution. VaR is not a maximum loss; model and horizon matter."
  },
  "monteCarlo": {
    "prompt": "80 losses in 1,000 simulations gives estimated loss probability?",
    "options": [
      "8%",
      "80%",
      "0.8%"
    ],
    "answer": "8%",
    "explanation": "If 80 of 1,000 simulations lose money, estimated loss probability is 8%. Simulation error and model error are separate; assumptions are not facts."
  },
  "stocks": {
    "prompt": "A stock represents what?",
    "options": [
      "Ownership in a company",
      "A bank deposit",
      "A fixed coupon promise"
    ],
    "answer": "Ownership in a company",
    "explanation": "Shares represent equity ownership."
  },
  "spread": {
    "prompt": "Best bid $99.90 and ask $100.10. What is the spread?",
    "options": [
      "$0.20",
      "$100",
      "$0.10"
    ],
    "answer": "$0.20",
    "explanation": "Subtract bid from ask."
  },
  "orderBook": {
    "prompt": "Which quote is the highest displayed buy price?",
    "options": [
      "Best bid",
      "Best ask",
      "Last trade"
    ],
    "answer": "Best bid",
    "explanation": "The best bid is the highest resting buy quote."
  },
  "marketOrder": {
    "prompt": "Does a market order guarantee the last traded price?",
    "options": [
      "No",
      "Yes",
      "Only if large"
    ],
    "answer": "No",
    "explanation": "Execution depends on available eligible liquidity."
  },
  "limitOrder": {
    "prompt": "A buy limit at $100 can execute at which price?",
    "options": [
      "$99.90",
      "$100.10",
      "$101"
    ],
    "answer": "$99.90",
    "explanation": "A buy limit caps the execution price."
  },
  "fillRatio": {
    "prompt": "40 of 100 shares fill. What is the fill ratio?",
    "options": [
      "40%",
      "60%",
      "2.5%"
    ],
    "answer": "40%",
    "explanation": "Executed quantity divided by requested quantity."
  },
  "cash": {
    "prompt": "$10,000 cash with $800 reserved. Available cash?",
    "options": [
      "$9,200",
      "$10,800",
      "$10,000"
    ],
    "answer": "$9,200",
    "explanation": "Reserved cash is not available to new orders."
  },
  "realized": {
    "prompt": "Sell 5 shares at $110 with basis $100 each. Realized P&L before fees?",
    "options": [
      "$50",
      "$550",
      "$500"
    ],
    "answer": "$50",
    "explanation": "Proceeds minus removed basis."
  },
  "return": {
    "prompt": "Price increases from $100 to $110. Simple return?",
    "options": [
      "10%",
      "110%",
      "9.09%"
    ],
    "answer": "10%",
    "explanation": "Divide the change by the initial value."
  },
  "chart": {
    "prompt": "Trades 100, 102, 99, 101. Candle high?",
    "options": [
      "102",
      "101",
      "99"
    ],
    "answer": "102",
    "explanation": "The high is the maximum observed trade price."
  },
  "sma": {
    "prompt": "Closes 100, 102, 104. Three-period SMA?",
    "options": [
      "102",
      "104",
      "306"
    ],
    "answer": "102",
    "explanation": "The arithmetic mean is 102."
  },
  "rsi": {
    "prompt": "Does an RSI reading guarantee a reversal?",
    "options": [
      "No",
      "Yes",
      "Only above 70"
    ],
    "answer": "No",
    "explanation": "Indicators summarize data; they cannot guarantee future returns."
  },
  "bondPricing": {
    "prompt": "A $1,000 zero coupon payment in 2 years at 10% has value approximately?",
    "options": [
      "$826.45",
      "$907.03",
      "$1,100"
    ],
    "answer": "$826.45",
    "explanation": "Discount both years: 1000/1.1²."
  },
  "volatility": {
    "prompt": "Does higher historical volatility guarantee higher returns?",
    "options": [
      "No",
      "Yes",
      "Only for stocks"
    ],
    "answer": "No",
    "explanation": "Volatility measures dispersion, not expected return."
  },
  "drawdown": {
    "prompt": "A portfolio peaks at $120,000 then falls to $90,000. Drawdown magnitude?",
    "options": [
      "25%",
      "33.33%",
      "30%"
    ],
    "answer": "25%",
    "explanation": "Divide the decline by the peak."
  },
  "sharpe": {
    "prompt": "What is in the numerator of the Sharpe ratio?",
    "options": [
      "Return minus risk-free return",
      "Volatility",
      "Maximum drawdown"
    ],
    "answer": "Return minus risk-free return",
    "explanation": "Excess return is scaled by volatility."
  },
  "call": {
    "prompt": "A long call strike $100 expires at spot $115. Payoff per share?",
    "options": [
      "$15",
      "$0",
      "$115"
    ],
    "answer": "$15",
    "explanation": "Payoff is max(S−K,0), before premium."
  },
  "put": {
    "prompt": "A long put strike $100 expires at spot $85. Payoff per share?",
    "options": [
      "$15",
      "$0",
      "$85"
    ],
    "answer": "$15",
    "explanation": "Payoff is max(K−S,0), before premium."
  },
  "variance": {
    "prompt": "Can variance be negative?",
    "options": [
      "No",
      "Yes",
      "Only for negative returns"
    ],
    "answer": "No",
    "explanation": "It is an average of squared deviations."
  },
  "zScore": {
    "prompt": "Observation equals its mean, with positive standard deviation. Z-score?",
    "options": [
      "0",
      "1",
      "−1"
    ],
    "answer": "0",
    "explanation": "The numerator x−mean equals zero."
  },
  "orders": {
    "prompt": "Does an accepted working order necessarily mean shares were acquired?",
    "options": [
      "No",
      "Yes",
      "Only a limit order"
    ],
    "answer": "No",
    "explanation": "Only confirmed executions change holdings."
  },
  "journal": {
    "prompt": "Is a cash reservation itself a settled cash movement?",
    "options": [
      "No",
      "Yes",
      "Only on a buy"
    ],
    "answer": "No",
    "explanation": "A reservation is a commitment rather than a debit."
  },
  "position": {
    "prompt": "10 shares marked at $102 have value?",
    "options": [
      "$1,020",
      "$102",
      "$10,200"
    ],
    "answer": "$1,020",
    "explanation": "Multiply number of shares by the valuation mark."
  },
  "marks": {
    "prompt": "Is a valuation mark guaranteed to be executable?",
    "options": [
      "No",
      "Yes",
      "Only when it is the last price"
    ],
    "answer": "No",
    "explanation": "A mark estimates value; execution depends on available orders."
  },
  "equity": {
    "prompt": "Cash $900 and marked holdings $100. Indicative equity?",
    "options": [
      "$1,000",
      "$900",
      "$800"
    ],
    "answer": "$1,000",
    "explanation": "Add total cash and marked holdings."
  },
  "midpoint": {
    "prompt": "Bid $99 and ask $101. Midpoint?",
    "options": [
      "$100",
      "$99",
      "$101"
    ],
    "answer": "$100",
    "explanation": "Take the average of the best quotes."
  },
  "depth": {
    "prompt": "What does displayed market depth measure?",
    "options": [
      "Quantity available at quoted prices",
      "Guaranteed future volume",
      "Company revenue"
    ],
    "answer": "Quantity available at quoted prices",
    "explanation": "Depth describes resting displayed liquidity, not future fills."
  },
  "imbalance": {
    "prompt": "Bid quantity 60 and ask quantity 40. Displayed imbalance?",
    "options": [
      "+20%",
      "−20%",
      "+50%"
    ],
    "answer": "+20%",
    "explanation": "100 × (60−40)/(60+40)."
  },
  "notional": {
    "prompt": "Buy 10 shares at a $90 limit. Maximum order notional before fees?",
    "options": [
      "$900",
      "$90",
      "$9"
    ],
    "answer": "$900",
    "explanation": "Multiply price by quantity."
  },
  "estimatedFill": {
    "prompt": "Is a compatible-liquidity preview a confirmed execution?",
    "options": [
      "No",
      "Yes",
      "Only for market orders"
    ],
    "answer": "No",
    "explanation": "A preview is based on a snapshot; matching confirms executions."
  },
  "slippage": {
    "prompt": "Buy at $101 against a $100 reference. Execution is?",
    "options": [
      "$1 per share worse",
      "$1 per share better",
      "Identical"
    ],
    "answer": "$1 per share worse",
    "explanation": "A higher buy execution price is less favorable than the reference."
  },
  "limitImprovement": {
    "prompt": "A $100 buy limit fills at $99.50. Price improvement per share?",
    "options": [
      "$0.50",
      "−$0.50",
      "$99.50"
    ],
    "answer": "$0.50",
    "explanation": "Buying below the limit saves $0.50 per share."
  },
  "fillTime": {
    "prompt": "Does an unfilled order already have a first-fill timestamp?",
    "options": [
      "No",
      "Yes",
      "Always zero seconds"
    ],
    "answer": "No",
    "explanation": "A first-fill timestamp needs a confirmed execution."
  },
  "microprice": {
    "prompt": "Bid 99 (30 shares), ask 101 (10 shares). Microprice?",
    "options": [
      "100.50",
      "99.50",
      "100.00"
    ],
    "answer": "100.50",
    "explanation": "Weight the ask by bid quantity and the bid by ask quantity."
  },
  "referenceVwap": {
    "prompt": "Reference $102 and execution VWAP $100. Relative difference?",
    "options": [
      "+2%",
      "−2%",
      "+102%"
    ],
    "answer": "+2%",
    "explanation": "Divide reference by VWAP, then subtract one."
  },
  "basis": {
    "prompt": "Buy 2 shares at $100 and 3 at $110. Average cost?",
    "options": [
      "$106",
      "$105",
      "$110"
    ],
    "answer": "$106",
    "explanation": "Total basis $530 divided by five shares."
  },
  "unrealized": {
    "prompt": "10 shares bought at $100 and marked at $105. Unrealized P&L?",
    "options": [
      "+$50",
      "+$5",
      "+$1,050"
    ],
    "answer": "+$50",
    "explanation": "Marked value less remaining basis is $50."
  },
  "portfolioEquity": {
    "prompt": "Cash $9,400 plus options worth $900. Total equity?",
    "options": [
      "$10,300",
      "$8,500",
      "$9,400"
    ],
    "answer": "$10,300",
    "explanation": "Add cash and all valid marked holdings once."
  },
  "allocation": {
    "prompt": "$2,000 in stocks out of $10,000 equity. Stock allocation?",
    "options": [
      "20%",
      "2%",
      "80%"
    ],
    "answer": "20%",
    "explanation": "Divide marked stock value by equity."
  },
  "levels": {
    "prompt": "Does drawing a horizontal chart level place an order?",
    "options": [
      "No",
      "Yes",
      "Only at $100"
    ],
    "answer": "No",
    "explanation": "A chart drawing is a reference, not an execution instruction."
  },
  "ema": {
    "prompt": "Compared with SMA, an EMA places more emphasis on?",
    "options": [
      "Recent observations",
      "Old observations only",
      "Future observations"
    ],
    "answer": "Recent observations",
    "explanation": "Exponential weighting decays with observation age."
  },
  "bands": {
    "prompt": "Do Bollinger Bands guarantee that price stays within them?",
    "options": [
      "No",
      "Yes",
      "Only during crises"
    ],
    "answer": "No",
    "explanation": "Bands summarize rolling dispersion; prices can leave them."
  },
  "vwap": {
    "prompt": "One share at $100 and three at $104. VWAP?",
    "options": [
      "$103",
      "$102",
      "$104"
    ],
    "answer": "$103",
    "explanation": "Quantity-weighted average is (100+312)/4."
  },
  "macd": {
    "prompt": "MACD line is commonly computed from?",
    "options": [
      "Fast EMA minus slow EMA",
      "High minus low",
      "Best ask minus best bid"
    ],
    "answer": "Fast EMA minus slow EMA",
    "explanation": "MACD compares exponential averages at different horizons."
  },
  "atr": {
    "prompt": "What does Average True Range primarily measure?",
    "options": [
      "Magnitude of price movement",
      "Expected return direction",
      "Order queue priority"
    ],
    "answer": "Magnitude of price movement",
    "explanation": "True range accounts for trading range and gaps; ATR smooths it."
  },
  "stochastic": {
    "prompt": "Stochastic %K compares the close to what?",
    "options": [
      "Recent high-low range",
      "Annual coupon",
      "Company assets"
    ],
    "answer": "Recent high-low range",
    "explanation": "It locates the close within a selected recent price range."
  },
  "riskReward": {
    "prompt": "Entry $100, stop $99, target $102. Reward/risk?",
    "options": [
      "2:1",
      "1:2",
      "1:1"
    ],
    "answer": "2:1",
    "explanation": "Reward per share $2, planned risk $1; fills are not guaranteed."
  },
  "options": {
    "prompt": "A long option provides?",
    "options": [
      "A contractual right",
      "An obligation to exercise",
      "Guaranteed profit"
    ],
    "answer": "A contractual right",
    "explanation": "An option buyer has the contractual right defined by the contract."
  },
  "premium": {
    "prompt": "2 contracts, multiplier 100, premium $3. Total premium?",
    "options": [
      "$600",
      "$6",
      "$300"
    ],
    "answer": "$600",
    "explanation": "Multiply contracts by multiplier and premium per unit."
  },
  "moneyness": {
    "prompt": "Call strike $100 and spot $110. Moneyness?",
    "options": [
      "In the money",
      "Out of the money",
      "At the money"
    ],
    "answer": "In the money",
    "explanation": "A call is in the money when spot exceeds strike."
  },
  "timeValue": {
    "prompt": "Call premium $6 and intrinsic value $4. Time value?",
    "options": [
      "$2",
      "$10",
      "$6"
    ],
    "answer": "$2",
    "explanation": "Premium minus intrinsic value is $2 under this example."
  },
  "breakeven": {
    "prompt": "Long call strike $100 and premium $5. Expiry break-even?",
    "options": [
      "$105",
      "$95",
      "$100"
    ],
    "answer": "$105",
    "explanation": "At expiry the call payoff must cover the $5 premium."
  },
  "expiration": {
    "prompt": "Long European call strike $100 expires at spot $90. Payoff?",
    "options": [
      "$0",
      "−$10",
      "$10"
    ],
    "answer": "$0",
    "explanation": "Payoff is max(S−K,0); premium affects profit separately."
  },
  "optionMark": {
    "prompt": "2 contracts, multiplier 100, mark $4.50. Value?",
    "options": [
      "$900",
      "$450",
      "$9"
    ],
    "answer": "$900",
    "explanation": "Multiply contract count, multiplier and mark."
  },
  "logReturn": {
    "prompt": "What is the log return between positive prices P0 and P1?",
    "options": [
      "ln(P1/P0)",
      "P1−P0",
      "P0/P1"
    ],
    "answer": "ln(P1/P0)",
    "explanation": "Log return is the natural logarithm of the price ratio."
  },
  "rateChange": {
    "prompt": "Reference price 100 to 105. Rate of change?",
    "options": [
      "+5%",
      "+105%",
      "−5%"
    ],
    "answer": "+5%",
    "explanation": "Final divided by initial, minus one."
  },
  "histogram": {
    "prompt": "What does a return histogram count?",
    "options": [
      "Observations in return intervals",
      "Only losing trades",
      "Future prices"
    ],
    "answer": "Observations in return intervals",
    "explanation": "A histogram shows the frequency of observed values in bins."
  },
  "skew": {
    "prompt": "Positive skew generally indicates?",
    "options": [
      "A longer or heavier right tail",
      "A perfectly symmetric distribution",
      "Guaranteed positive return"
    ],
    "answer": "A longer or heavier right tail",
    "explanation": "Skewness describes asymmetry, not guaranteed profitability."
  },
  "kurtosis": {
    "prompt": "Normal distribution theoretical excess kurtosis?",
    "options": [
      "0",
      "3",
      "1"
    ],
    "answer": "0",
    "explanation": "Excess kurtosis subtracts three from standardized fourth moment."
  },
  "autocorrelation": {
    "prompt": "Lag-one autocorrelation compares?",
    "options": [
      "A series with its one-period lag",
      "Two different companies only",
      "Prices with future unknown data"
    ],
    "answer": "A series with its one-period lag",
    "explanation": "It measures linear dependence across adjacent periods."
  },
  "preview": {
    "prompt": "Does an execution preview reserve funds?",
    "options": [
      "No",
      "Yes",
      "Only when fully matched"
    ],
    "answer": "No",
    "explanation": "A preview is a local estimate; admission and reservation occur later."
  },
  "previewRatio": {
    "prompt": "Request 10 shares, estimated fill 4. Preview fill ratio?",
    "options": [
      "40%",
      "60%",
      "25%"
    ],
    "answer": "40%",
    "explanation": "Estimated fill divided by requested quantity."
  },
  "exit": {
    "prompt": "Own 10 shares, 5 reserved for sales. Available shares?",
    "options": [
      "5",
      "10",
      "15"
    ],
    "answer": "5",
    "explanation": "Owned minus reserved equals available shares."
  },
  "bulkCancel": {
    "prompt": "10-share buy limit at $90, 3 filled. Cancel remaining reservation?",
    "options": [
      "$630",
      "$900",
      "$270"
    ],
    "answer": "$630",
    "explanation": "Seven unfilled shares at the limit reserve $630."
  },
  "overlay": {
    "prompt": "Does applying a moving average overlay create an order?",
    "options": [
      "No",
      "Yes",
      "Only for buy orders"
    ],
    "answer": "No",
    "explanation": "An overlay is a visual analytical tool, not an instruction to trade."
  },
  "lower": {
    "prompt": "Can indicators be unavailable before enough bars accumulate?",
    "options": [
      "Yes",
      "No",
      "Only for daily bars"
    ],
    "answer": "Yes",
    "explanation": "Indicators require sufficient observed history, not invented warm-up data."
  },
  "rules": {
    "prompt": "Private duel starts at $25,000 each for two players. Total virtual funding?",
    "options": [
      "$50,000",
      "$25,000",
      "$75,000"
    ],
    "answer": "$50,000",
    "explanation": "Two separate starting allocations of $25,000 each."
  },
  "isolation": {
    "prompt": "Does an Arena trade automatically alter a personal account?",
    "options": [
      "No",
      "Yes",
      "Only on a sale"
    ],
    "answer": "No",
    "explanation": "Accounts are isolated; confirmed trades settle in their own account."
  },
  "optionReservations": {
    "prompt": "Own two contracts, one reserved for sale. Available contracts?",
    "options": [
      "1",
      "2",
      "3"
    ],
    "answer": "1",
    "explanation": "The reserved contract is unavailable for new sell orders."
  }
}
export const orderedOptions=(id:LessonId,q:Check)=>{const n=[...id].reduce((s,c)=>s+c.charCodeAt(0),0)%q.options.length;return [...q.options.slice(n),...q.options.slice(0,n)]}
export const due=(rating:{rating:boolean;updatedAtUtc?:string}|undefined,now=Date.now())=>!rating||!rating.updatedAtUtc||!Number.isFinite(Date.parse(rating.updatedAtUtc))||Date.parse(rating.updatedAtUtc)+(rating.rating?4:1)*86400000<=now
export const cardFor=(id:LessonId)=>{const l=lessons[id],q=checks[id];return q?{prompt:q.prompt,answer:q.answer,detail:q.explanation}:{prompt:`Recall the financial relationship for ${l.title.toLowerCase()}.`,answer:l.formula,detail:l.example}}
export const bondValue=(face:number,yieldPercent:number,years:number)=>face/Math.pow(1+yieldPercent/100,years)
export const compoundValue=(principal:number,rate:number,years:number)=>principal*Math.pow(1+rate/100,years)
export const pairVol=(weight:number,correlation:number)=>Math.sqrt(Math.max(0,weight**2*.2**2+(1-weight)**2*.2**2+2*weight*(1-weight)*correlation*.2**2))

// Seeded educational experiment: independent uniform outcomes, not a fitted market model.
export function lossExperiment(seed:number,trials:number,lossProbability:number){let state=seed>>>0,losses=0;for(let i=0;i<trials;i++){state=(Math.imul(1664525,state)+1013904223)>>>0;if(state/4294967296<lossProbability)losses++}return {losses,estimate:losses/trials}}
