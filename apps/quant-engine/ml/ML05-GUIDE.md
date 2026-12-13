# ML05 — One question: can ML forecast risk better than a simple baseline?
This research patch forecasts next-21-session realized volatility, not future stock prices.
At close t, features use only returns through t. The target is sqrt(252/21 * sum of squared
simple returns t+1 through t+21). This realized volatility measure is RMS, not the demeaned
sample standard deviation used for ML01 historical covariance. Missing sessions invalidate
windows; no forward fill. Origins are 21 sessions apart; all instruments share each split.
The 60/20/20 chronological split purges any prior labels reaching the next split. Ridge,
Random Forest and histogram gradient boosting use fixed research settings, fit log volatility,
and are compared to trailing 21- and 63-session RMS persistence. Select lowest validation MAE,
refit on matured pre-test labels, then score the held-out test. Do not select models by test
scores. Metrics are in decimal annual volatility units; terminal MAE is in percentage points.
No claims of profitable trading or statistical significance; this is a small fixed universe
with retrospective adjustments and one historical holdout. No portfolio weights are changed.
Run from apps/quant-engine with the ML04 environment active:
`python -m ml.experiments.forecast --dataset kaggle`
Outputs: unique folder in ml/outputs/ml05/kaggle; summary.json, feature_panel.csv,
predictions.csv, metrics.csv and two PNGs. Read metrics and inspect the test chart.
If the baseline wins, retain it. Next: explain the prediction models, then test whether
risk forecasts improve allocations on chronological unseen data.
