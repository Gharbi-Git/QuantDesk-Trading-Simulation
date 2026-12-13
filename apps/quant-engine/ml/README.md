# ML00 — Data and classical baseline

This is offline research, not live Market Data or a trading/recommendation service.
Run commands from `apps/quant-engine` using the existing Q01 Python environment.

```powershell
& .\.venv\Scripts\python.exe -m unittest discover -s ml/tests -v
& .\.venv\Scripts\python.exe -m ml.prepare_data --synthetic
& .\.venv\Scripts\python.exe -m ml.experiments.baseline --dataset synthetic
& .\.venv\Scripts\python.exe -m ml.prepare_data --archive ".\ml\data\raw\market-history.zip"
& .\.venv\Scripts\python.exe -m ml.experiments.baseline --dataset kaggle
```

Download the original Kaggle ZIP (https://www.kaggle.com/borismarjanovic/price-volume-data-for-all-us-stocks-etfs/) manually and save it as `ml/data/raw/market-history.zip`. Do not extract it. The loader expects per-symbol CSV text files with Date and Close headers, commonly named `aapl.us.txt`. Publisher declares CC0 and adjusted prices; verify provenance and redistribution terms before product use. Actual archive has not been tested by the patch author. If members or coverage are missing, stop and inspect the reported error; do not silently switch sources or invent values.

## Read the code in this order
1. `prepare_data.py`: parse and validate observations; align dates across assets with set intersection. Review `manifest.json` for missing and dropped dates. Never treat gaps as guaranteed one-day intervals. Synthetic dates are weekdays, not a trading calendar.
2. `../app/analytics.py`: existing Q01 core. `r = p[1:] / p[:-1] - 1` computes simple returns. `mu = r.mean(axis=0)*252` estimates arithmetic annual mean. `cov = np.cov(r,rowvar=False,ddof=1)*252` estimates sample annual covariance. Annualization assumes comparable daily intervals; evaluate calendar and gaps before interpreting.
3. `experiments/baseline.py`: prepares the existing request model and invokes the existing calculation. Equal weight is the baseline. Minimize w^T Sigma w, subject to sum(w)=1 and 0<=w_i<=0.4. Feasible for at least 3 assets. Risk-free rate 3% is a fixed illustration, not a historical series. This is entirely in-sample: both estimates and illustrations use the same observations. No claims about future performance.

## Small manual example
Prices 100, 105, 102 yield returns 5% and -2.8571%, not 5% and -3%. Mean daily arithmetic return is 1.0714%. A 50/50 mix of two assets with returns 5% and -3% over the same period returns 1%. For annual volatilities 20% and 10% with correlation 0.2, the equal-weight variance is 0.25*0.04 + 0.25*0.01 + 2*0.5*0.5*0.2*0.2*0.1 = 0.0145, hence volatility about 12.04%. Try this by hand before reading Q01 code.

## Outputs and limits
`data/processed/{synthetic,kaggle}/prices.csv` uses the existing Q01 wide format: date, then symbols. Manifest includes source, date coverage, price basis, file hashes and alignment diagnostics. `outputs/*_baseline.json` includes all existing Q01 metrics. Raw data and generated artifacts are ignored by Git; do not commit datasets or credentials. Default historical interval 2007-01-01 to 2017-11-10; override with --start and --end. No ML training yet; no test/train split, no chronological evaluation, no new optimization formulas. Fixed research universe is not point-in-time, no guarantee against survivorship bias, no independent adjustment/calendar audit. The dataset is not suitable for current recommendations. D1's service will eventually supply the same validated price matrix with appropriate as-of and source metadata.
