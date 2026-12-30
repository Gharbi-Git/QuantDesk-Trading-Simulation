# ML08 — Continuous walk-forward portfolio evaluation

## Research question and design
Can risk forecasts improve minimum-variance allocation when positions drift, trading is delayed and fees are charged? This is an exploratory comparison on a previously examined holdout, **not a new untouched out-of-sample test**. RF architecture and hyperparameters are fixed from ML05; expanding training uses only targets whose ending date strictly precedes the decision. We do not select a winner using the evaluation period. Default first signal 2015-10-06 for Kaggle (the earlier ML05 test boundary); synthetic 2013-01-02. All strategies share the same fixed 21-session signal schedule, first signal on or after the requested date, execution at the following close; final partial holding window is included, no last-close liquidation. A decision is never made conditional on a future target being present. If any evaluation session lacks complete returns, fail closed rather than splice wealth across gaps. The input is the audited expected-session return grid from ML01, not a broker order book.

Six strategies: equal weight; sample covariance minimum variance; 21- and 63-session RMS persistence with 63-session historical correlation; expanding-window RF forecast with the same correlation; and single-linkage capped HRP (Euclidean projection, not standard HRP). Historical estimates use 63 sessions. RF features are the eight ML05 inputs; fixed RF architecture (150 trees, depth 5, min leaf 8, seed 42), log target and exponential inverse. Minimum 30 matured training origins is a research safeguard, not proof of adequacy. No feature or hyperparameter tuning. All weights are long-only, fully invested, capped at 40% **at rebalancing only**; holdings may drift outside cap between trades.

## Equations and notation
- Simple return `r[t,i] = P[t,i]/P[t-1,i]-1`. P is adjusted closing price, not necessarily executable raw quote.
- Signal at close t, execution at t+1. Mark the old position with `h[i] <- h[i]*(1+r[t+1,i])` before trading; initial capital remains cash through the first execution.
- V = sum(h) + cash, value before trading. w is target weight, f = bps/10000 is the proportional fee per unit of gross traded value. Solve for post-fee value V' by bisection:
  `V' = V - f*sum_i |V'*w[i] - h[i]|`.
  The right-side cost is charged on purchases AND sales. Since f<1 and sum(w)=1 the root is unique. New asset holdings equal V'*w[i]. No leverage or borrowing; no extra capital used to pay fees.
- Gross traded notional G = sum_i |V'*w[i]-h[i]|; gross turnover = G/V. This is **not** ML03's half-L1 one-way target turnover; it uses actual drifted holdings and includes initial purchases. Subsequent average gross turnover excludes inception.
- Net daily return R[d] = wealth[d]/wealth[d-1]-1. Initial execution fee is included in wealth and drawdown but excluded from daily risk metrics because there is no elapsed invested session.
- Net cumulative return = W_final/W_initial-1. Annualized geometric return = (W_final/W_initial)^(252/N)-1, where N is elapsed invested-session count. Sample annualized volatility = std(R,ddof=1)*sqrt(252). RMS also exported: sqrt(252*mean(R^2)), not the same as centered volatility.
- Sharpe = 252*(mean(R)-r_f_daily)/annualized_volatility, where r_f_daily=(1+r_f_annual)^(1/252)-1. Default annual risk-free assumption 3%, not realized historical cash rates; no interest credited. Sharpe undefined at zero volatility.
- Drawdown = W[d]/max(W_initial,W[0],...,W[d])-1; maximum drawdown is its minimum (negative convention).
- All percentages expressed in decimals internally. Wealth denominated in virtual USD. All results include modeled initial and ongoing fees, no liquidation fees at final close.

## Why these choices?
21 sessions approximates monthly rebalancing, and 252 annualizes daily risk on the current US equity calendar. A 63-session correlation estimate is a short, backward-looking compromise inherited from ML07. Delay of one closing price avoids claiming a fill at the close used for signal construction. Expanding estimation is a reproducible first walk-forward protocol rather than a tuned rolling lookback. 10 bps per side is an explicit illustrative cost assumption, not a broker quote; test 0/25 bps as predeclared sensitivity and disclose all results. A cap controls individual target concentration, not realized losses or ETF overlap.

## Commands
From apps/quant-engine:
```
python -m unittest discover -s ml/tests -q
python -m ml.experiments.backtest --dataset kaggle
python -m ml.experiments.backtest --dataset kaggle --fee-bps 0
python -m ml.experiments.backtest --dataset kaggle --fee-bps 25
python -m ml.experiments.backtest --dataset synthetic
```
Each report is saved separately in ml/outputs/ml08/<dataset>/backtest-*. CSVs include daily wealth, trades, target weights, asset forecasts, decision audit, comparison; JSON includes provenance and settings. Five charts cover wealth, drawdown, fees, turnover, annualized risk and return. `--start`, `--capital`, `--cap`, `--risk-free`, `--no-figures` are available. Changing the start changes the evaluation experiment; do not cherry-pick favorable periods. The first signal must have 30 matured origins and 63 complete trailing sessions.

## References and limitations
Reuse REPORT-METHODOLOGY.md and ML07-GUIDE.md. Markowitz (1952), Portfolio Selection, doi:10.1111/j.1540-6261.1952.tb01525.x; Breiman (2001), Random Forests, doi:10.1023/A:1010933404324; Corsi (2009), A Simple Approximate Long-Memory Model of Realized Volatility, doi:10.1093/jjfinec/nbp001. These motivate underlying methods, not our exact fee, schedule or hyperparameters. This simplified ledger is our engineering design, not a reproduction of a published execution model. Historical adjusted-price proxies, fixed selected universe, survivorship/selection bias, limited period, previously inspected holdout, no spreads, impact, taxes, integer lots, liquidity, currency conversion, or broker reconciliation. No statistical significance or superiority claim. All parameters and data must be revalidated for D1 integration. In particular an independent fresh time interval or universe is needed for stronger evidence. SHAP explains forecasts, not causality or the economic success of allocations.
