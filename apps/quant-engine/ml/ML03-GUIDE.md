# ML03 | Educational Portfolio Recommendation Laboratory

**Research only.** No trained ML model, live investment recommendation, suitability assessment, trades or forecast.
The labels describe explicit objective presets, not verified personal risk categories.

## Run
From `apps/quant-engine` with `.venv` activated:
```
python -m unittest discover -s ml/tests -v
python -m ml.experiments.recommend --dataset kaggle
```
Each invocation creates a distinct run folder beneath `ml/outputs/ml03/kaggle/`. Open the printed folder. No dependency changes.

## Objective map

| Profile | Optimization objective | Relevant parameter |
|---|---|---|
| conservative | minimize variance | cap |
| balanced | maximize mean − lambda/2 * variance | risk-aversion (default 10) |
| growth | maximize mean under estimated volatility ceiling | max-volatility (default 0.20) |
| risk_adjusted | maximize positive-excess Sharpe | risk-free (default .03) |
| target | minimize variance with return floor | target-return (default feasible midpoint) |

All allocations are long-only and fully invested, with a uniform 40% cap by default. Equal weight is a benchmark, not an optimality claim.
The defaults are illustrative conventions, not calibrated risk tolerance. Growth does not imply guaranteed growth.
The volatility ceiling applies only to the growth objective; other profiles report estimated volatility but do not constrain it.
The target return is an estimated arithmetic annual return, not a promised or compounded return.
If an objective is infeasible or undefined, it is explicitly marked unavailable; no silent fallback.
Solver or input errors abort the run rather than returning uncertified weights.

## Experiments
```
python -m ml.experiments.recommend --dataset kaggle --profile growth --max-volatility 0.15
python -m ml.experiments.recommend --dataset kaggle --profile balanced --risk-aversion 20
python -m ml.experiments.recommend --dataset kaggle --profile target --target-return 0.12
python -m ml.experiments.recommend --dataset kaggle --as-of 2012-12-31 --lookback 504
python -m ml.experiments.recommend --dataset kaggle --symbols SPY,QQQ,GLD,TLT --cap 0.40
python -m ml.experiments.recommend --dataset kaggle --current-weights ml/examples/ml03_current_weights.json
```
Current weights are a JSON mapping of selected symbols to nonnegative decimal weights summing to 1. Missing selected symbols mean zero. Current holdings can exceed the model cap: flagged, not silently changed. Virtual capital defaults to 10000 USD; amounts are fractional-dollar illustrations, not orders or executable trades. No cash or leverage.

## Mathematics
Mean = w^T mu; variance = w^T Sigma w; Sharpe = (mean-rf)/volatility.
Growth: solve target-return convex QPs and bisect the return target until the feasible/infeasible bracket is <= 1e-7 in annual return units. The minimum variance and maximum-return solutions establish the bracket. A ceiling below the feasible minimum is rejected. The bracket is a numerical approximation, not a formal exact certificate; solver checks use ML02 tolerances.
Effective holdings = 1 / sum(w_i^2). This is a capital-concentration metric, not independent risk factors.
Risk share = w_i (Sigma w)_i / (w^T Sigma w). Shares can be negative.
One-way turnover = 0.5 * sum(abs(w_new - w_current)), assuming both are fully invested and before costs. No execution simulation.

## Historical cutoff
Use closes <= as-of; default is last observed close. A weekend cutoff uses the last available close. No cutoff beyond dataset coverage. Lookback is expected return sessions through that close, not count of complete observations. Missing returns remain missing until the window is selected. At least 126 complete returns required. Annual moments use 252 sessions. Full snapshot is hash-verified by ML01; report also records hash of selected return matrix.
The original snapshot was intersected across all eight assets. A selected subset cannot recover dropped source dates.
This is an as-of estimator, not a trading backtest: retrospective adjustments and universe selection may still use hindsight. Need point-in-time sources, execution timing, costs and walk-forward validation before claims about predictive performance.

## Outputs
`summary.json` (completion marker; window, configuration, metrics, source hashes, limitations), `profile_comparison.csv`, `positions.csv`, `covariance.csv`, `expected_returns.csv`, `figures/` (risk-return, capital allocation, risk shares, effective holdings, optional turnover). Runs never overwrite an earlier run.

## Next: ML04
PCA and clustering learn structure from returns. HRP uses that structure to allocate capital. Compare with the ML02/03 baselines on identical point-in-time windows, not only the full sample.
