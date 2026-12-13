# ML01 — Financial Mathematics & EDA

**Research only.** No trades, network requests, model training, API/UI changes or database access. The inputs are your existing ML00 `prices.csv` and `manifest.json`; the 515 MB raw archive is not copied or modified. All output stays in `ml/outputs/ml01/` (already ignored by ML00).

## Start from apps/quant-engine

Activate the existing `.venv` if necessary. Install the research-only requirements once:

```powershell
python -m pip install -r ml/requirements-research.txt
python -m unittest discover -s ml/tests -v
python -m ml.experiments.eda --dataset kaggle
```

Expected: 23 research tests, then a concise calendar/asset/portfolio summary and 12 PNG files. `--dataset synthetic` checks the same pipeline without any market claims; `--no-figures` skips figure generation. Install the VS Code Python and Jupyter extensions if absent, open `ml/notebooks/01_financial_mathematics.ipynb`, select `.venv/Scripts/python.exe` as kernel, then run the cells in order. It defaults to Kaggle; change `DATASET` to `synthetic` for practice. Notebook execution regenerates the selected report.

## Read these files in order

1. `data_quality.py`: hash, schema, chronological validation and exchange-session masking. NYSE (XNYS) is a reference calendar for these US stocks/ETFs, not a source of prices. It does not establish corporate-action correctness or validate every instrument's listing history. If Tuesday is missing, exclude Monday→Tuesday and Tuesday→Wednesday from daily statistics; do not turn Monday→Wednesday into one daily return. No forward fill. Rolling 63-session windows retain gaps.
2. `financial_math.py`: returns, sample covariance, risk and compounding. Read the notebook alongside the functions; compare hand calculations to NumPy. `moments` uses the centered matrix directly, not a portfolio library.
3. `experiments/eda.py`: orchestrates the math and generates reports. Calls the unchanged Q01 `calculate` function to reproduce the original full-sample 40%-cap solution; **does not re-optimize it on the cleaned daily return matrix**. That will be a task for ML02. Evaluates the same weights on valid one-session returns so the effect of calendar filtering is visible.
4. `visualizations.py`: 12 figures, from actual selected data only. Closing-price basis is publisher-declared adjusted, not independently verified raw or split-adjusted prices. No fake real-market chart.
5. `tests/test_ml01.py`: known covariance and compounding examples, gap and holiday checks, negative and zero risk contributions, hash tampering, Q01 reconciliation.

## Output map

`ml/outputs/ml01/kaggle/` contains:

- `summary.json`: compact audit, inputs, provenance, versions, weights, portfolio metrics and limitations (no thousands of path values).
- `calendar_audit.json`: exact missing/unexpected session dates and excluded interval end dates.
- `asset_statistics.csv`: annualized arithmetic mean/volatility, observed cumulative price return, elapsed-calendar CAGR, observed max drawdown, daily log mean, skewness, excess kurtosis, Jarque–Bera p-value.
- `covariance.csv`, `correlation.csv`: matrices estimated using complete one-session returns. Undefined correlations are blank, not zero.
- `session_returns.csv`, `session_log_returns.csv`: daily grids with blank invalid intervals, no imputation.
- `portfolio_comparison.csv`, `risk_contributions.csv`, `observed_portfolio_wealth.csv`: original versus audited estimates, signed contributions, observed-close illustrations.
- `figures/`: 12 PNGs. Source prices, normalized performance, distributions, correlation, covariance, rolling volatility/correlation, drawdown, risk-return scatter, capital vs risk, portfolio wealth/drawdown.

## Mathematics to defend

Let P be T+1 prices by N assets, R the T by N return matrix. Simple r = P_t/P_(t-1)-1; log g = ln(1+r). Sample mean m = sum(r)/T. For centered C = R-m, covariance S = C^T C/(T-1). Annual estimates mu = 252 m and Sigma = 252 S assume session-based scaling, not exact geometric compounding or guaranteed future returns. Correlation is S_ij/(sd_i sd_j); zero standard deviation makes it undefined. Portfolio mean = w^T mu; variance = w^T Sigma w; volatility sigma is its square root. Volatility contribution RC_i = w_i (Sigma w)_i / sigma, shares = RC_i/sigma; sum of contributions is sigma. Negative contributions are possible. Zero total volatility makes shares undefined. Drawdown = value/running maximum-1. CAGR = (last/first)^(1/elapsed calendar years)-1, not 252 times daily mean. Excess kurtosis measures tail/heaviness relative to a normal reference but is not a complete description; Jarque–Bera assumes conditions that may not hold for dependent financial returns.

## Scientific boundaries

Asset growth uses observed adjusted-price endpoints; intermediate missing closes may hide drawdown. Portfolio wealth uses fixed weights reset at each observed close (over a missing session it spans a longer holding interval), with no costs; the weights were chosen with the full sample. It is **not a historical decision replay, backtest or prediction**. Annualized moments exclude missing endpoints rather than fabricating prices. The fixed universe and retrospective adjusted prices can contain selection/survivorship/point-in-time bias. Validate source rights and methodology before redistribution. An illustrative 3% risk-free assumption is not a historical cash-rate series.

ML02 will solve additional objectives and evaluate them with chronological splits. Feature engineering/ML are later milestones. The data is a research placeholder until D1's service is ready.
