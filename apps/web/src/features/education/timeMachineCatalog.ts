export type HistoricalEvent={id:string;year:string;title:string;topic:string;date:string;heading:string;concept:string;country:string;source:string;video:string;videoTitle:string;summary:string;timeline:string[];sections:{title:string;text:string}[];chart:{title:string;unit:string;points:{label:string;value:number}[];source:string;kind:string};missions:{title:string;role:string;brief:string}[];metrics:{label:string;value:string}[];figure?:string;archive?:string;archiveImage?:string;figureTitle?:string;figureCredit?:string}
export const eventCatalog:HistoricalEvent[] = [
  {
    "id": "crash-1929",
    "year": "1929",
    "title": "Wall Street breaks",
    "topic": "Speculation · market risk",
    "date": "October 1929",
    "source": "https://www.federalreservehistory.org/essays/stock-market-crash-of-1929",
    "heading": "The boom that became a collapse",
    "timeline": [
      "1920s: equity-market boom",
      "October 1929: abrupt sell-off",
      "1930s: broader economic depression"
    ],
    "concept": "Liquidity and concentration risk",
    "country": "United States",
    "video": "GCQfMWAikyU",
    "videoTitle": "Crash Course US History — The Great Depression",
    "summary": "A speculative boom collided with forced selling and a collapse in confidence.",
    "sections": [
      {
        "title": "The boom",
        "text": "In the 1920s, new industries, widening participation in equity markets and broker credit helped drive a substantial rise in stock prices. Investors could acquire exposure with only a fraction of the purchase funded by their own cash. The resulting leverage made an adverse move particularly dangerous."
      },
      {
        "title": "The turning point",
        "text": "The Dow reached 381.17 on 3 September 1929. On 28 and 29 October the daily losses were approximately 13% and 12%. Collateral demands and attempts to sell into a weak market magnified pressure. The crash itself did not explain every cause of the ensuing Depression."
      },
      {
        "title": "The long aftermath",
        "text": "On 8 July 1932 the index closed at 41.22, around 89% below its peak. It did not regain that price-index high until November 1954. This is a nominal index comparison, not a total-return measure including dividends."
      },
      {
        "title": "The decision problem",
        "text": "An investment manager must separate solvency from funding liquidity. A share may have a positive value but cannot meet a cash demand without sale or financing. Concentration, obligations and the time horizon determine how much exposure can be tolerated."
      }
    ],
    "chart": {
      "title": "Dow Jones Industrial Average — selected closes",
      "unit": "points",
      "points": [
        {
          "label": "3 Sep 1929",
          "value": 381.17
        },
        {
          "label": "8 Jul 1932",
          "value": 41.22
        }
      ],
      "source": "https://www.federalreservehistory.org/essays/stock-market-crash-of-1929",
      "kind": "bar"
    },
    "missions": [
      {
        "title": "Redemption wave",
        "role": "investment trust manager",
        "brief": "Clients are requesting cash; preserve liquidity while deciding how much equity to retain."
      },
      {
        "title": "Capital preservation",
        "role": "family investment adviser",
        "brief": "A family mandate imposes a tight drawdown budget after a long boom."
      },
      {
        "title": "Long-horizon mandate",
        "role": "endowment investment officer",
        "brief": "The institution needs continued market participation and a modest operating cash reserve."
      }
    ],
    "figure": "https://www.federalreservehistory.org/-/media/Project/FedHistory/FedHistory/Images/crash_of_1929_2.jpg?h=600&hash=288A31451ACAFD12F96CA06664B15FE3&w=600",
    "archive": "https://www.loc.gov/item/99471695/",
    "metrics": [
      {
        "label": "Peak close",
        "value": "381.17"
      },
      {
        "label": "July 1932 close",
        "value": "41.22"
      },
      {
        "label": "Peak-to-trough decline",
        "value": "≈ 89%"
      },
      {
        "label": "Peak regained",
        "value": "Nov 1954"
      }
    ],
    "archiveImage": "https://cdn.loc.gov/service/pnp/cph/3c20000/3c23000/3c23400/3c23429_150px.jpg"
  },
  {
    "id": "black-monday-1987",
    "year": "1987",
    "title": "Black Monday",
    "topic": "Market microstructure · execution",
    "date": "October 1987",
    "source": "https://www.federalreservehistory.org/essays/stock-market-crash-of-1987",
    "heading": "When selling feeds more selling",
    "timeline": [
      "Before October 19: rising uncertainty",
      "October 19: Dow falls 22.6%",
      "After the crash: liquidity support"
    ],
    "concept": "Execution and liquidity risk",
    "country": "United States / global",
    "video": "R3D722BDcfA",
    "videoTitle": "CNBC — NYSE traders recount Black Monday",
    "summary": "A collapse in market liquidity exposed the limits of mechanical hedging.",
    "sections": [
      {
        "title": "Before the crash",
        "text": "Electronic execution and portfolio insurance changed how institutions responded to declining prices. Selling when markets fall may reduce the risk of an individual portfolio but can amplify aggregate order imbalance when many investors follow similar rules."
      },
      {
        "title": "19 October 1987",
        "text": "The Dow fell 508 points, or 22.6%, in one session. Trading capacity and market depth came under intense pressure. The historical evidence does not establish a single universal cause; feedback between markets, order flow and liquidity mattered."
      },
      {
        "title": "The response",
        "text": "The Federal Reserve communicated its willingness to support financial-system liquidity. The episode later informed reforms to trading mechanisms and coordinated market halts. The index regained 288 of the 508 lost points in the following two sessions; the market shock did not turn into a recession."
      },
      {
        "title": "Execution versus valuation",
        "text": "A last quoted price cannot guarantee execution of a large position. The mission distinguishes a stressed valuation from a modeled execution discount and a separate immediate cash requirement."
      }
    ],
    "chart": {
      "title": "Dow daily returns on selected sessions",
      "unit": "%",
      "points": [
        {
          "label": "16 Oct",
          "value": -4.6
        },
        {
          "label": "19 Oct",
          "value": -22.6
        }
      ],
      "source": "https://www.federalreservehistory.org/essays/stock-market-crash-of-1987",
      "kind": "bar"
    },
    "missions": [
      {
        "title": "Urgent liquidation",
        "role": "institutional execution trader",
        "brief": "A redemption must be funded in a market with fragile depth; reserve cash to avoid a stressed sale."
      },
      {
        "title": "Execution risk limit",
        "role": "pension execution analyst",
        "brief": "The mandate limits modeled drawdown and exposure to stressed execution costs."
      },
      {
        "title": "Market participation",
        "role": "equity index manager",
        "brief": "Track the mandate through turmoil rather than abandoning all equity exposure."
      }
    ],
    "metrics": [
      {
        "label": "19 October decline",
        "value": "−22.6%"
      },
      {
        "label": "Dow points lost",
        "value": "508"
      },
      {
        "label": "Points regained in next two sessions",
        "value": "288"
      }
    ]
  },
  {
    "id": "asia-1997",
    "year": "1997",
    "title": "The Asian financial crisis",
    "topic": "Currency · external debt",
    "date": "1997–1998",
    "heading": "When a currency peg breaks",
    "concept": "FX mismatch and liquidity",
    "timeline": [
      "July 1997: Thailand floats the baht",
      "Late 1997: contagion reaches Korea and Indonesia",
      "1998: severe contractions across the region"
    ],
    "country": "Thailand / East Asia",
    "source": "https://www.elibrary.imf.org/view/journals/001/1999/138/article-A001-en.xml",
    "video": "ClhA5pjHjT0",
    "videoTitle": "Marginal Revolution University — Asian Financial Crisis of 1997",
    "summary": "Currency pressure, foreign-currency borrowing and bank fragility spread across the region.",
    "sections": [
      {
        "title": "The vulnerability",
        "text": "During rapid growth, firms and financial institutions borrowed abroad, including at short maturities. A stable exchange rate can encourage underestimation of currency mismatch. Foreign liabilities become more expensive in domestic currency when that currency weakens."
      },
      {
        "title": "The break",
        "text": "Thailand floated the baht in July 1997 after reserve pressure. Other currencies and financial markets experienced stress. Rollover difficulties and weakening asset values exposed banking-sector vulnerabilities."
      },
      {
        "title": "Measured impact",
        "text": "A 1999 IMF working paper estimated 1998 real GDP changes of −13.7% in Indonesia, −9.4% in Thailand, −6.7% in Malaysia and −5.8% in Korea. These are the paper’s estimates, not necessarily the latest revised national accounts."
      },
      {
        "title": "The decision problem",
        "text": "A fictional USD-valued pool of local securities is exposed to currency and asset-price stress. A local-currency decline can reduce USD asset value even when nominal local prices do not change. The simplified mission uses combined USD-value shocks rather than a full FX derivative or balance-sheet model."
      }
    ],
    "chart": {
      "title": "1998 real GDP change — IMF 1999 estimates",
      "unit": "%",
      "points": [
        {
          "label": "Indonesia",
          "value": -13.7
        },
        {
          "label": "Thailand",
          "value": -9.4
        },
        {
          "label": "Malaysia",
          "value": -6.7
        },
        {
          "label": "Korea",
          "value": -5.8
        }
      ],
      "source": "https://www.elibrary.imf.org/view/journals/001/1999/138/article-A001-en.xml",
      "kind": "bar"
    },
    "missions": [
      {
        "title": "Foreign debt payment",
        "role": "regional corporate treasury analyst",
        "brief": "A USD obligation is due while local assets face exchange-rate pressure."
      },
      {
        "title": "Currency-value loss",
        "role": "emerging-markets risk analyst",
        "brief": "Control the USD-valued pool’s loss under a combined asset and currency shock."
      },
      {
        "title": "Regional recovery",
        "role": "emerging-markets portfolio manager",
        "brief": "Maintain regional exposure while holding a cash reserve."
      }
    ],
    "metrics": [
      {
        "label": "Thai baht floated",
        "value": "2 Jul 1997"
      },
      {
        "label": "Indonesia 1998 GDP",
        "value": "−13.7%"
      },
      {
        "label": "Thailand 1998 GDP",
        "value": "−9.4%"
      }
    ]
  },
  {
    "id": "argentina-2001",
    "year": "2001",
    "title": "Argentina: default and devaluation",
    "topic": "Sovereign credit · currency",
    "date": "2001–2002",
    "heading": "The end of convertibility",
    "concept": "Sovereign concentration and funding",
    "timeline": [
      "1999–2001: recession deepens",
      "Late 2001: sovereign default",
      "Early 2002: currency board abandoned",
      "2003: economic rebound"
    ],
    "country": "Argentina",
    "source": "https://www.imf.org/en/News/Articles/2015/09/28/04/53/pn0693",
    "video": "vSvhE7dnBHw",
    "videoTitle": "History Latinoamérica — Argentina 2001 documentary (Spanish)",
    "summary": "A prolonged recession undermined the currency board and sovereign financing.",
    "sections": [
      {
        "title": "Convertibility",
        "text": "Argentina’s currency board arrangement linked the peso to the US dollar. It constrained monetary flexibility while public and external debt vulnerabilities grew. A fixed exchange rate does not eliminate the underlying risk of a change in regime."
      },
      {
        "title": "Default and devaluation",
        "text": "Late 2001 saw sovereign default and the currency arrangement ended early the next year. Economic and financial disruption affected access to deposits and the value of financial assets."
      },
      {
        "title": "Measured impact",
        "text": "The IMF’s 2006 consultation gives real GDP growth of −4.4% in 2001, −10.9% in 2002 and 8.8% in 2003. Debt as a share of GDP rose from 63.1% in 2001 to 181.2% in 2002, reflecting the changed economic and valuation environment."
      },
      {
        "title": "The decision problem",
        "text": "A manager of a fictional USD-marked sovereign-credit pool must consider funding, impairment and continued participation. The mission applies illustrative asset-value shocks; it does not reproduce historical default recoveries or exchange controls."
      }
    ],
    "chart": {
      "title": "Argentina real GDP growth — IMF 2006 vintage",
      "unit": "%",
      "points": [
        {
          "label": "2001",
          "value": -4.4
        },
        {
          "label": "2002",
          "value": -10.9
        },
        {
          "label": "2003",
          "value": 8.8
        },
        {
          "label": "2004",
          "value": 9
        }
      ],
      "source": "https://www.imf.org/en/News/Articles/2015/09/28/04/53/pn0693",
      "kind": "bar"
    },
    "missions": [
      {
        "title": "Dollar funding",
        "role": "corporate treasury manager",
        "brief": "Set aside cash for foreign-currency obligations before credit stress."
      },
      {
        "title": "Sovereign concentration",
        "role": "credit risk officer",
        "brief": "Limit losses on a pool concentrated in domestic sovereign credit."
      },
      {
        "title": "Restructuring horizon",
        "role": "institutional credit manager",
        "brief": "Maintain some participation while meeting current cash obligations."
      }
    ],
    "metrics": [
      {
        "label": "2001 GDP growth",
        "value": "−4.4%"
      },
      {
        "label": "2002 GDP growth",
        "value": "−10.9%"
      },
      {
        "label": "2002 debt/GDP",
        "value": "181.2%"
      }
    ]
  },
  {
    "id": "credit-2008",
    "year": "2008",
    "title": "The global financial crisis",
    "topic": "Credit · contagion",
    "date": "2007–2009",
    "source": "https://www.federalreservehistory.org/essays/great-recession-of-200709",
    "heading": "When credit becomes scarce",
    "timeline": [
      "2007: housing and funding stress",
      "September 2008: acute crisis",
      "2009: recession ends in June"
    ],
    "concept": "Credit and funding risk",
    "country": "United States / global",
    "video": "5sn8dqhPEg4",
    "videoTitle": "VICE / HBO — Panic: The Untold Story of the 2008 Financial Crisis",
    "summary": "Housing-related credit losses spread through funding networks and the real economy.",
    "sections": [
      {
        "title": "Credit expansion",
        "text": "Mortgage securitization distributed exposure to household payments across financial institutions. Dependence on collateral valuations, correlated defaults and short-term refinancing made some balance sheets vulnerable when housing weakened."
      },
      {
        "title": "Funding stress",
        "text": "As losses and uncertainty mounted, lenders became less willing to roll over short-term financing. Lehman Brothers failed in September 2008, intensifying the disruption. Credit and liquidity risk reinforced one another; they are not the same risk."
      },
      {
        "title": "Economic impact",
        "text": "The US recession lasted from December 2007 to June 2009. Unemployment increased from 5% at its start to 9.5% at its end, reaching 10% in October 2009. Policy measures included emergency liquidity and rate cuts."
      },
      {
        "title": "Credit decision",
        "text": "A manager facing a funding obligation must compare expected credit losses with cash available now. Retaining risk may participate in recovery, but assets valued on paper are not necessarily immediately spendable."
      }
    ],
    "chart": {
      "title": "US unemployment — selected observations",
      "unit": "%",
      "points": [
        {
          "label": "Dec 2007",
          "value": 5
        },
        {
          "label": "Jun 2009",
          "value": 9.5
        },
        {
          "label": "Oct 2009",
          "value": 10
        }
      ],
      "source": "https://www.federalreservehistory.org/essays/great-recession-of-200709",
      "kind": "line"
    },
    "missions": [
      {
        "title": "Funding freeze",
        "role": "credit portfolio manager",
        "brief": "Short-term lenders are reluctant to refinance; cover an unusually large cash requirement."
      },
      {
        "title": "Default stress",
        "role": "credit risk analyst",
        "brief": "Control a loss budget on a concentrated credit-securities pool."
      },
      {
        "title": "Recovery mandate",
        "role": "institutional credit investor",
        "brief": "Maintain a minimum credit allocation and meet obligations during a possible recovery."
      }
    ],
    "metrics": [
      {
        "label": "Recession",
        "value": "Dec 2007–Jun 2009"
      },
      {
        "label": "Initial unemployment",
        "value": "5%"
      },
      {
        "label": "Oct 2009 unemployment",
        "value": "10%"
      }
    ]
  },
  {
    "id": "tunisia-2011",
    "year": "2011",
    "title": "Tunisia: economic transition",
    "topic": "Tourism · external balances",
    "date": "2011–2012",
    "heading": "When external receipts disappear",
    "concept": "Working capital and sector concentration",
    "timeline": [
      "January 2011: political transition",
      "2011: tourism and investment receipts decline",
      "2012: IMF assesses the economic and financial consequences"
    ],
    "country": "Tunisia",
    "source": "https://www.elibrary.imf.org/view/journals/002/2012/255/article-A001-en.xml",
    "video": "4Y6AS4bYbIo",
    "videoTitle": "Al Jazeera English — Tunisia villagers unhappy with pace of change (2011 reporting)",
    "summary": "Political transition and regional disruptions reduced tourism receipts and investment.",
    "sections": [
      {
        "title": "Economic context",
        "text": "Tourism and external investment were important channels through which domestic and regional developments affected activity in 2011. Businesses dependent on foreign customers faced a decline in demand and cash receipts."
      },
      {
        "title": "Measured impact",
        "text": "The IMF’s 2012 consultation estimated a 1.8% contraction in real GDP, a 33% fall in tourism receipts and a current-account deficit of 7.3% of GDP. Reserves were reported at $9.5 billion at end-2010 and $7.5 billion at end-2011. Later data revisions may differ."
      },
      {
        "title": "Financial transmission",
        "text": "Lower operating receipts reduce firms’ ability to service debt and cover wages. Banks exposed to vulnerable borrowers face credit risk while the economy also confronts weaker external balances. These mechanisms are distinct from a stock-market crash."
      },
      {
        "title": "The decision problem",
        "text": "A fictional Tunisian-sector portfolio is marked in USD for consistency with the Academy engine. Its asset-value shock is a training input, not an observed BVMT return. The manager chooses between cash and sector exposure to meet working-capital needs."
      }
    ],
    "chart": {
      "title": "Official reserves — IMF 2012 consultation",
      "unit": "USD bn",
      "points": [
        {
          "label": "End 2010",
          "value": 9.5
        },
        {
          "label": "End 2011",
          "value": 7.5
        }
      ],
      "source": "https://www.elibrary.imf.org/view/journals/002/2012/255/article-A003-en.xml",
      "kind": "bar"
    },
    "missions": [
      {
        "title": "Working-capital squeeze",
        "role": "tourism-sector treasury analyst",
        "brief": "Cash receipts are slowing; ensure operating obligations can be covered."
      },
      {
        "title": "Sector credit exposure",
        "role": "Tunisian bank credit analyst",
        "brief": "Limit a modeled loss on a tourism-sensitive securities pool."
      },
      {
        "title": "Recovery strategy",
        "role": "Tunisian sector fund manager",
        "brief": "Retain strategic exposure while preserving a cash buffer."
      }
    ],
    "metrics": [
      {
        "label": "2011 real GDP",
        "value": "−1.8%"
      },
      {
        "label": "Tourism receipts",
        "value": "−33%"
      },
      {
        "label": "Current account deficit",
        "value": "7.3% of GDP"
      },
      {
        "label": "End-2011 reserves",
        "value": "$7.5bn"
      }
    ]
  },
  {
    "id": "pandemic-2020",
    "year": "2020",
    "title": "The pandemic shock",
    "topic": "Volatility · portfolio protection",
    "date": "March 2020",
    "source": "https://www.federalreserve.gov/monetarypolicy/2020-06-mpr-part1.htm",
    "heading": "A sudden stop in the real economy",
    "timeline": [
      "Early 2020: emerging health uncertainty",
      "March 2020: market turmoil",
      "Subsequent months: policy response and uneven recovery"
    ],
    "concept": "Drawdown and opportunity cost",
    "country": "Global / United States",
    "video": "TFfpsaV7VtU",
    "videoTitle": "CNBC — Economist on pricing recession risk, 13 March 2020",
    "summary": "An abrupt economic shutdown translated into a fast repricing of risky assets.",
    "sections": [
      {
        "title": "An external shock",
        "text": "The pandemic disrupted travel, consumption and production. Investors revised expected company cash flows and risk premia before financial statements could reflect the full disruption."
      },
      {
        "title": "Market dislocation",
        "text": "According to the June 2020 Federal Reserve monetary policy report, equities lost as much as 34% peak to trough. Demand for cash and deleveraging also impaired market functioning, including normally liquid instruments."
      },
      {
        "title": "Intervention and uncertainty",
        "text": "Monetary and fiscal measures supported financial conditions. Risky asset prices subsequently recovered part of their losses, but the trajectory was uncertain at the moment decisions had to be made."
      },
      {
        "title": "Portfolio management",
        "text": "Avoid treating the worst historical return as a forecast. A cash reserve can stabilize the portfolio while sacrificing some recovery participation. The mission varies both the stress and rebound instead of rewarding hindsight."
      }
    ],
    "chart": {
      "title": "Equity peak-to-trough decline reported by the Fed",
      "unit": "%",
      "points": [
        {
          "label": "Peak (normalized)",
          "value": 100
        },
        {
          "label": "Trough (approx.)",
          "value": 66
        }
      ],
      "source": "https://www.federalreserve.gov/monetarypolicy/2020-06-mpr-part1.htm",
      "kind": "bar"
    },
    "missions": [
      {
        "title": "Emergency spending",
        "role": "foundation investment officer",
        "brief": "The organization must fund emergency expenditure without relying on asset sales."
      },
      {
        "title": "Volatility limit",
        "role": "risk manager",
        "brief": "Keep snapshot drawdown within the committee’s loss budget."
      },
      {
        "title": "Recovery participation",
        "role": "long-horizon portfolio manager",
        "brief": "Maintain strategic exposure while providing enough operating liquidity."
      }
    ],
    "metrics": [
      {
        "label": "Equity peak-to-trough loss",
        "value": "Up to 34%"
      },
      {
        "label": "Peak normalized",
        "value": "100"
      },
      {
        "label": "Trough normalized",
        "value": "≈ 66"
      }
    ],
    "figure": "https://www.federalreserve.gov/monetarypolicy/images/MPR0620_F31.svg",
    "figureTitle": "Figure 31 — Equity prices",
    "figureCredit": "Federal Reserve, June 2020 Monetary Policy Report. See the source for underlying data attribution."
  },
  {
    "id": "rates-2022",
    "year": "2022",
    "title": "The interest-rate shock",
    "topic": "Fixed income · duration",
    "date": "2022",
    "source": "https://home.treasury.gov/resource-center/data-chart-center/interest-rates/TextView?field_tdr_date_value=2022&type=daily_treasury_yield_curve",
    "heading": "The cost of higher discount rates",
    "timeline": [
      "January 2022: 10Y yield 1.63%",
      "During 2022: monetary tightening",
      "October 24: 10Y yield 4.25%"
    ],
    "concept": "Duration and interest-rate risk",
    "country": "United States",
    "video": "N7M2fKroRRo",
    "videoTitle": "Aswath Damodaran — Interest Rates and Bond Returns in 2022",
    "summary": "Inflation and tightening repriced the discount rates used to value fixed income.",
    "sections": [
      {
        "title": "The starting point",
        "text": "A fixed-income instrument promises future cash flows. Its value is the present value of those payments. For a zero-coupon bond, the entire contractual payment arrives at maturity, making its value particularly sensitive to discount rates."
      },
      {
        "title": "Monetary tightening",
        "text": "In response to high inflation, the Federal Reserve raised its federal funds target range seven times in 2022, from 0–0.25% before the March decision to 4.25–4.50% in December. The overnight policy rate and ten-year Treasury par yield are distinct. Long-term yields reflect expectations, inflation compensation and other risk premiums."
      },
      {
        "title": "Observed yields",
        "text": "US Treasury published 10-year par yields of 1.63% on 3 January, 3.15% on 10 June and 4.25% on 24 October 2022. The difference between the first and last values is 262 basis points. Par yields are not zero-coupon spot rates."
      },
      {
        "title": "Financial transmission",
        "text": "As yields rise, fixed cash flows are discounted more heavily. Duration approximates first-order sensitivity; convexity becomes important for larger changes. The price effect does not require default."
      },
      {
        "title": "The laboratory",
        "text": "The mission uses a hypothetical fixed-maturity zero-coupon bond and a randomized yield shock, not actual returns. The separate historical Treasury lab retains three observed rates and rolls down remaining maturity."
      }
    ],
    "chart": {
      "title": "US 10-year Treasury par yield",
      "unit": "%",
      "points": [
        {
          "label": "3 Jan 2022",
          "value": 1.63
        },
        {
          "label": "10 Jun 2022",
          "value": 3.15
        },
        {
          "label": "24 Oct 2022",
          "value": 4.25
        }
      ],
      "source": "https://home.treasury.gov/resource-center/data-chart-center/interest-rates/TextView?field_tdr_date_value=2022&type=daily_treasury_yield_curve",
      "kind": "line"
    },
    "missions": [
      {
        "title": "Cash liabilities",
        "role": "insurance investment analyst",
        "brief": "Reserve cash to meet near-term payments during a yield shock."
      },
      {
        "title": "Duration budget",
        "role": "fixed-income risk analyst",
        "brief": "Keep modeled valuation losses within a strict risk budget."
      },
      {
        "title": "Income mandate",
        "role": "bond portfolio manager",
        "brief": "Preserve minimum bond participation while managing repricing risk."
      }
    ],
    "metrics": [
      {
        "label": "3 January 10Y yield",
        "value": "1.63%"
      },
      {
        "label": "24 October 10Y yield",
        "value": "4.25%"
      },
      {
        "label": "Increase",
        "value": "262 bp"
      }
    ]
  },
  {
    "id": "uk-gilts-2022",
    "year": "2022",
    "title": "United Kingdom: gilt crisis",
    "topic": "Pensions · collateral liquidity",
    "date": "September–October 2022",
    "heading": "A feedback loop in long-term bonds",
    "concept": "Duration and collateral liquidity",
    "timeline": [
      "23 September: fiscal announcement",
      "28 September: temporary gilt purchases begin",
      "14 October: intervention ends",
      "January 2023: portfolio unwind completed"
    ],
    "country": "United Kingdom",
    "source": "https://www.bankofengland.co.uk/quarterly-bulletin/2023/2023/financial-stability-buy-sell-tools-a-gilt-market-case-study",
    "video": "4KjI7tOqLXo",
    "videoTitle": "The Plain Bagel — Pounds, Pensions & Panic (2022 explainer)",
    "summary": "A rapid gilt repricing created collateral calls and a forced-selling feedback loop.",
    "sections": [
      {
        "title": "Liability-driven investment",
        "text": "Defined-benefit pension funds seek to manage the sensitivity of assets relative to future pension obligations. Some LDI arrangements used leverage and derivatives, requiring additional collateral when market values moved."
      },
      {
        "title": "The stress",
        "text": "After the September 2022 fiscal announcement, long-maturity gilt yields moved sharply higher. Collateral demands induced sales, creating a feedback loop between falling prices and liquidity pressure. The Bank reported a 130-basis-point rise in 30-year gilt yields over three trading days by 28 September."
      },
      {
        "title": "Intervention",
        "text": "The Bank of England bought £19.3 billion of gilts from 28 September to 14 October: £12.1 billion conventional and £7.2 billion index-linked. The temporary portfolio was subsequently unwound."
      },
      {
        "title": "The decision problem",
        "text": "A pension treasury manager must distinguish an immediate collateral need from the long-run value of liabilities. The fictional exercise uses unleveraged zero-coupon asset-side valuations and cash needs. It is not a complete leveraged LDI or pension funding model."
      }
    ],
    "chart": {
      "title": "Temporary gilt purchases — Bank of England",
      "unit": "GBP bn",
      "points": [
        {
          "label": "Conventional",
          "value": 12.1
        },
        {
          "label": "Index-linked",
          "value": 7.2
        }
      ],
      "source": "https://www.bankofengland.co.uk/news/2022/november/boe-demand-led-approach-to-unwind-recent-financial-stability-gilt-purchases",
      "kind": "bar"
    },
    "missions": [
      {
        "title": "Collateral call",
        "role": "pension treasury manager",
        "brief": "Reserve cash for a large immediate collateral requirement."
      },
      {
        "title": "Long-duration loss",
        "role": "pension risk analyst",
        "brief": "Stress the duration exposure against a maximum modeled drawdown."
      },
      {
        "title": "Hedging mandate",
        "role": "pension investment officer",
        "brief": "Retain minimum bond exposure while holding cash for obligations."
      }
    ],
    "metrics": [
      {
        "label": "Total purchases",
        "value": "£19.3bn"
      },
      {
        "label": "30Y yield increase in 3 trading days",
        "value": "130 bp"
      },
      {
        "label": "Purchases ended",
        "value": "14 Oct 2022"
      }
    ]
  },
  {
    "id": "banking-2023",
    "year": "2023",
    "title": "The banking crisis",
    "topic": "ALM · deposit liquidity",
    "date": "March 2023",
    "source": "https://www.federalreserve.gov/publications/2023-may-financial-stability-report-leverage.htm",
    "heading": "Assets, liabilities and the race for cash",
    "timeline": [
      "2022: rising rates and asset-value pressure",
      "March 2023: SVB fails",
      "April 2023: Federal Reserve review published"
    ],
    "concept": "Asset–liability and funding liquidity",
    "country": "United States",
    "video": "Iqp3zfrk2dk",
    "videoTitle": "CNBC — Why Do U.S. Banks Keep Failing?",
    "summary": "A concentrated deposit base and interest-rate exposure created acute funding pressure.",
    "sections": [
      {
        "title": "Maturity transformation",
        "text": "A bank can hold long-dated securities while owing depositors money on demand. Rising yields reduce the sale value of fixed-rate securities. A deposit outflow may therefore require realizing losses that were previously unrealized."
      },
      {
        "title": "SVB in March",
        "text": "On 8 March 2023 SVB announced a securities sale with an after-tax loss of $1.8 billion. Customers withdrew $42 billion on 9 March; another $100 billion was scheduled or anticipated for 10 March. The latter is not a completed withdrawal total."
      },
      {
        "title": "The response",
        "text": "California authorities closed the bank on 10 March and the FDIC became receiver. The Fed’s review highlighted shortcomings in risk management and supervision."
      },
      {
        "title": "Asset–liability lesson",
        "text": "A cash-gap test and a loss test measure different vulnerabilities. The fictional mission values a treasury asset pool, not a complete bank balance sheet, and does not model regulatory capital or deposit insurance."
      }
    ],
    "chart": {
      "title": "SVB withdrawal pressure",
      "unit": "USD bn",
      "points": [
        {
          "label": "9 Mar actual",
          "value": 42
        },
        {
          "label": "10 Mar expected",
          "value": 100
        }
      ],
      "source": "https://www.federalreserve.gov/publications/2023-may-financial-stability-report-leverage.htm",
      "kind": "bar"
    },
    "missions": [
      {
        "title": "Deposit run",
        "role": "bank treasury manager",
        "brief": "Maintain cash against an unusually large near-term withdrawal demand."
      },
      {
        "title": "Rate sensitivity",
        "role": "asset-liability risk analyst",
        "brief": "Test a long-duration asset pool against the stated drawdown budget."
      },
      {
        "title": "Treasury mandate",
        "role": "bank investment committee analyst",
        "brief": "Maintain a minimum securities allocation without missing liquidity needs."
      }
    ],
    "metrics": [
      {
        "label": "Sale loss (after tax)",
        "value": "$1.8bn"
      },
      {
        "label": "9 March withdrawals",
        "value": "$42bn"
      },
      {
        "label": "10 March expected withdrawals",
        "value": "$100bn"
      }
    ],
    "figure": "https://www.federalreserve.gov/publications/images/FSR0523_SVB_FA.svg",
    "figureTitle": "Figure A — Bank stock prices and stock indexes",
    "figureCredit": "Federal Reserve, May 2023 Financial Stability Report; underlying data sources CRSP/Compustat, WRDS and FRED."
  }
]
