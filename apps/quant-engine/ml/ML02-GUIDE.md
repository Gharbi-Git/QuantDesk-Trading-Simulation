# ML02 — Classical portfolio optimization

Run from `apps/quant-engine`, with the existing ML01 virtual environment.
No extra libraries are required. The Python-only installer is deliberate: it avoids
the prior Windows PowerShell JSON-array parsing problem.

```
python -m unittest discover -s ml/tests -v
python -m ml.experiments.optimize --dataset kaggle
```

Open `ml/notebooks/02_classical_optimization.ipynb` with the existing .venv kernel.
The experiment uses the ML00 hash-verified snapshot, ML01 calendar audit and audited
one-session returns. It recalculates moments instead of reading stale ML01 CSV outputs.
It never modifies Q01, ML00, ML01 or raw data.

## Objectives
- Equal Weight: comparison, no optimization.
- Global Minimum Variance: minimize w'Σw.
- Maximum Return: maximize w'μ; resolve return ties using minimum variance.
- Target Return: minimize variance subject to mean >= target. Default target is the
  midpoint between GMV and maximum feasible mean.
- Mean-Variance: maximize w'μ - λ/2 w'Σw. Default λ=3.
- Maximum Sharpe: positive-excess convex transformation, then recover normalized weights.
  All-nonpositive attainable excess and undefined zero-risk cases are reported unavailable.
- Efficient frontier: sample the upper efficient branch with 41 targets.

All weights sum to one, nonnegative, capped at 40% by default. Units are annual decimals,
risk-free assumption defaults to 0.03. Constraints and numerical first-order
optimality certificates are checked. The equal weight baseline is not a solved objective.
The certificates are scaled numerical gap checks (tolerance 2e-6), not guarantees
about estimated moments or future market behavior.

## Parameter experiments
```
python -m ml.experiments.optimize --dataset kaggle --risk-aversion 20
python -m ml.experiments.optimize --dataset kaggle --cap 0.25
python -m ml.experiments.optimize --dataset kaggle --risk-free 0.05
python -m ml.experiments.optimize --dataset synthetic
```
Reports overwrite previous ML02 generated files for the selected dataset; archive
a run first if comparing settings. `--points` selects 2–201 frontier points.
`--no-figures` generates tables only. Cap must allow full investment.
No other application services are needed.

## Outputs
`ml/outputs/ml02/<dataset>/`: summary.json (parameters, provenance, audit,
metrics, weights, unavailable objectives and warnings), strategy_comparison.csv,
weights.csv, risk_shares.csv, efficient_frontier.csv, risk_aversion.csv,
cap_sensitivity.csv, covariance.csv, expected_returns.csv, and six PNG figures.
Numeric reports use decimal fractions (0.10 = 10%). Risk contributions can be signed.

## Scientific boundary
These are in-sample estimates, not a trading backtest or personal financial advice.
No look-ahead-safe strategy evaluation, costs, turnover, point-in-time universe,
corporate-action independent validation or ML models yet. More constraints are
not necessarily better, and a wider feasible set need not generalize.
