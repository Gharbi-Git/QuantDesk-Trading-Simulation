// Original expanded explanations based on the existing event catalogue and its institutional sources.
export type ChronologyPoint={date:string;title:string;detail:string;lesson:string}
export const chronology:Record<string,ChronologyPoint[]> = {
  "crash-1929": [
    {
      "date": "1920s",
      "title": "Equity-market boom",
      "detail": "Broker credit and widening stock ownership increased demand for equities. Margin borrowing allowed investors to control larger positions than their own capital could fund.",
      "lesson": "Leverage magnifies losses as well as gains; a fall in collateral value can force a sale."
    },
    {
      "date": "October 1929",
      "title": "The market breaks",
      "detail": "After the Dow peaked at 381.17 on 3 September, the daily losses on 28 and 29 October were approximately 13% and 12%. Selling pressure and collateral demands intensified the decline.",
      "lesson": "A quoted asset value is not the same as available cash. Forced selling can make liquidity worse."
    },
    {
      "date": "1930s",
      "title": "A prolonged depression",
      "detail": "The Dow closed at 41.22 on 8 July 1932, around 89% below its 1929 peak. The broader Depression had multiple causes; the index did not regain the nominal peak until November 1954.",
      "lesson": "Recovery time matters as much as the initial loss. Nominal index recovery excludes dividends and inflation."
    }
  ],
  "black-monday-1987": [
    {
      "date": "Before 19 Oct",
      "title": "Rising uncertainty",
      "detail": "Portfolio insurance and electronic execution changed how institutions reacted to falling prices. Many similar selling rules could produce aggregate order imbalance.",
      "lesson": "Individual hedging strategies can create collective feedback."
    },
    {
      "date": "19 Oct 1987",
      "title": "Black Monday",
      "detail": "The Dow fell 508 points, or 22.6%, in one trading session. Trading capacity and market depth came under pressure. No single cause explains every aspect of the crash.",
      "lesson": "A large market order may execute at several price levels, not just the best quote."
    },
    {
      "date": "After the crash",
      "title": "Liquidity support",
      "detail": "The Federal Reserve signaled its willingness to support financial-system liquidity. The Dow recovered 288 points over the following two sessions. Later reforms addressed trading mechanisms and coordinated halts.",
      "lesson": "A rebound does not undo an earlier drawdown or restore all lost capital."
    }
  ],
  "asia-1997": [
    {
      "date": "July 1997",
      "title": "Thailand floats the baht",
      "detail": "Pressure on reserves led Thailand to float its currency. Borrowers with foreign-currency liabilities faced higher repayment costs as domestic currency weakened.",
      "lesson": "Match the currency of assets, revenue and liabilities."
    },
    {
      "date": "Late 1997",
      "title": "Regional contagion",
      "detail": "Stress spread to other economies, including Korea and Indonesia. Refinancing difficulties and weaker asset values exposed bank vulnerabilities.",
      "lesson": "Funding and currency risk can transmit losses across markets."
    },
    {
      "date": "1998",
      "title": "Economic contraction",
      "detail": "The 1999 IMF working paper estimated real GDP changes of −13.7% in Indonesia, −9.4% in Thailand, −6.7% in Malaysia and −5.8% in Korea.",
      "lesson": "GDP growth measures economic output, not stock-market returns."
    }
  ],
  "argentina-2001": [
    {
      "date": "1999–2001",
      "title": "Recession deepens",
      "detail": "The peso-dollar currency board constrained monetary flexibility while debt vulnerabilities grew. A fixed exchange rate did not remove the risk of a regime change.",
      "lesson": "Currency stability does not eliminate sovereign or funding risk."
    },
    {
      "date": "Late 2001",
      "title": "Sovereign default",
      "detail": "Argentina defaulted on sovereign obligations as economic and financial disruption intensified. Access to deposits and financial asset values came under pressure.",
      "lesson": "A bond promise is not the same as certain repayment or cash on hand."
    },
    {
      "date": "Early 2002",
      "title": "Currency board ends",
      "detail": "The currency arrangement was abandoned. The IMF’s later historical data vintage recorded a 10.9% real GDP contraction in 2002 and a debt-to-GDP ratio of 181.2%.",
      "lesson": "Exchange-rate changes and a shrinking GDP denominator can sharply affect debt ratios."
    },
    {
      "date": "2003",
      "title": "Economic rebound",
      "detail": "The IMF’s 2006 consultation reported 8.8% real GDP growth in 2003 after the deep contraction.",
      "lesson": "Positive growth after a loss does not automatically restore the starting level."
    }
  ],
  "credit-2008": [
    {
      "date": "2007",
      "title": "Housing and funding stress",
      "detail": "Weakening housing values exposed mortgage-related securities to correlated credit losses. Dependence on short-term refinancing increased vulnerability.",
      "lesson": "Securitization transfers risk; it does not eliminate it."
    },
    {
      "date": "September 2008",
      "title": "Acute financial crisis",
      "detail": "Lehman Brothers failed as uncertainty and refinancing pressure intensified. Credit losses and funding liquidity problems reinforced one another.",
      "lesson": "An asset may retain economic value while being difficult to sell or finance."
    },
    {
      "date": "June 2009",
      "title": "Recession ends",
      "detail": "The US recession ended in June after beginning in December 2007. Unemployment was 9.5% at the end and reached 10% in October 2009.",
      "lesson": "Economic recovery and labor-market recovery need not occur simultaneously."
    }
  ],
  "tunisia-2011": [
    {
      "date": "January 2011",
      "title": "Political transition",
      "detail": "Domestic and regional developments disrupted normal activity. Tourism and external investment were important channels through which uncertainty affected the economy.",
      "lesson": "Political uncertainty can translate into operating cash-flow and credit risk."
    },
    {
      "date": "2011",
      "title": "Receipts and investment decline",
      "detail": "The IMF’s 2012 consultation estimated real GDP contracted 1.8%, tourism receipts fell 33%, and the current-account deficit reached 7.3% of GDP.",
      "lesson": "Lower operating receipts can impair a firm’s ability to pay wages and service debt."
    },
    {
      "date": "2012",
      "title": "IMF assesses the impact",
      "detail": "The consultation reported official reserves of $7.5 billion at end-2011, down from $9.5 billion at end-2010. These figures are from that historical data vintage.",
      "lesson": "External reserves and company liquidity are different buffers; neither is a stock-market return."
    }
  ],
  "pandemic-2020": [
    {
      "date": "Early 2020",
      "title": "Health uncertainty",
      "detail": "Disruptions to travel, consumption and production changed expectations of corporate cash flows and risk premia before published accounts reflected the shock.",
      "lesson": "Market valuation responds to expected future cash flows, not just current financial statements."
    },
    {
      "date": "March 2020",
      "title": "Market turmoil",
      "detail": "The Federal Reserve’s June 2020 report described an equity decline of as much as 34% peak to trough. Demand for cash and deleveraging impaired market functioning.",
      "lesson": "Liquidity can deteriorate even in normally active markets."
    },
    {
      "date": "Subsequent months",
      "title": "Policy and recovery",
      "detail": "Monetary and fiscal measures supported financial conditions. Risky assets recovered part of their losses, but the recovery was uncertain when decisions were made.",
      "lesson": "Cash reserves may protect capital while reducing participation in a rebound."
    }
  ],
  "rates-2022": [
    {
      "date": "3 Jan 2022",
      "title": "Starting yield: 1.63%",
      "detail": "The US Treasury published a 10-year par yield of 1.63%. This is a benchmark par yield rather than a zero-coupon spot rate.",
      "lesson": "Fixed future cash flows have greater present value at lower discount rates."
    },
    {
      "date": "During 2022",
      "title": "Monetary tightening",
      "detail": "The 10-year par yield reached 3.15% on 10 June. Rising discount rates lowered the value of fixed cash flows even without a default.",
      "lesson": "Duration measures first-order bond price sensitivity to yield changes."
    },
    {
      "date": "24 Oct 2022",
      "title": "Yield reaches 4.25%",
      "detail": "The published 10-year par yield was 4.25%, an increase of 262 basis points from 3 January. These are selected observations, not a complete daily series.",
      "lesson": "Convexity matters for large yield changes; a par yield is only a proxy in the zero-coupon exercise."
    }
  ],
  "uk-gilts-2022": [
    {
      "date": "23 Sep 2022",
      "title": "Fiscal announcement",
      "detail": "Long-maturity gilt yields moved sharply higher following the fiscal announcement. Leveraged LDI arrangements faced additional collateral demands.",
      "lesson": "Funding liquidity can be strained even by positions designed to hedge pension liabilities."
    },
    {
      "date": "28 Sep 2022",
      "title": "Temporary purchases begin",
      "detail": "The Bank of England reported a 130-basis-point rise in 30-year gilt yields over three trading days by 28 September. Collateral-driven sales contributed to market pressure.",
      "lesson": "Forced selling can create a feedback loop between prices and collateral requirements."
    },
    {
      "date": "14 Oct 2022",
      "title": "Intervention ends",
      "detail": "Temporary purchases totaled £19.3 billion: £12.1 billion conventional gilts and £7.2 billion index-linked gilts.",
      "lesson": "An intervention to restore market functioning is distinct from a permanent investment allocation."
    },
    {
      "date": "January 2023",
      "title": "Portfolio unwind completed",
      "detail": "The temporary gilt purchase portfolio was subsequently unwound, as described in the existing historical chronology.",
      "lesson": "Liquidity support can be temporary; longer-term asset and liability risk still needs management."
    }
  ],
  "banking-2023": [
    {
      "date": "2022",
      "title": "Rising rate pressure",
      "detail": "Higher yields reduced the market value of fixed-rate securities. A bank holding long-term assets while owing deposits on demand faced maturity transformation risk.",
      "lesson": "Unrealized losses can become realized if assets must be sold to meet withdrawals."
    },
    {
      "date": "March 2023",
      "title": "SVB fails",
      "detail": "SVB announced a securities sale with a $1.8 billion after-tax loss on 8 March. Withdrawals reached $42 billion on 9 March; another $100 billion was expected or scheduled for 10 March, not completed. Authorities closed the bank on 10 March.",
      "lesson": "Cash availability and economic solvency are related but separate tests."
    },
    {
      "date": "April 2023",
      "title": "Supervisory review",
      "detail": "The Federal Reserve review highlighted shortcomings in risk management and supervision following the failure.",
      "lesson": "Assess asset valuation and the timing of liabilities together."
    }
  ]
}
