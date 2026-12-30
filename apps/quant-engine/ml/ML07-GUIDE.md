# ML07 — Forecast-risk portfolio allocation (research)

## Research question
Does the forecast selected on ML05 validation produce lower realized portfolio risk than simple historical estimators, when the optimizer, long-only budget, cap, universe and decision dates are identical? This patch focuses on minimum variance (not return forecasting). ML06 SHAP explains the asset-level risk forecast; it does not directly attribute portfolio weights. No new model families or dependencies.

## Commands
From apps/quant-engine with the existing virtual environment active:
```
python -m unittest discover -s ml/tests -v
python -m ml.experiments.hybrid --dataset kaggle
python -m ml.experiments.hybrid --dataset synthetic
```
The optional `--cap 0.25` is a concentration sensitivity parameter; do not choose it based on test performance. `--no-figures` skips plots. Reports are written to separate `ml/outputs/ml07/<dataset>/hybrid-*` directories.

## Method and notation for the report
At decision date t, let r_(t,i) be the simple one-session return of asset i. H=21 is the forecast horizon (approximately one trading month), L=63 is the trailing correlation window (approximately one trading quarter) and A=252 is the annualization convention for this daily US equity/ETF calendar. They are research assumptions; L=63 is a matching window for the strongest persistence baseline, not a proven optimal window. The ML05 target is sqrt(A/H * sum from k=1 to H of r_(t+k,i)^2). The selected forecast s_i is the positive prediction of this RMS measure. Correlation C_t is the sample Pearson correlation of the last L complete daily returns through t. Let D_t=diag(s_1,...,s_n).

Risk proxy Sigma_hat = D_t C_t D_t. Thus entry (i,j) = s_i s_j rho_(i,j).
The symmetric matrix is PSD because v' D C D v=(Dv)' C (Dv)>=0. This is a plug-in covariance approximation, not a forecast of correlations, and mixes uncentered RMS scale with centered correlations. Classical centered sample covariance is included separately. The model optimizes w' Sigma_hat w under sum(w)=1 and 0<=w_i<=cap, using the ML02 solver and its convex certificate. No expected-return forecast is involved. Estimated risk = sqrt(w' Sigma_hat w).

For evaluation only, given the H future daily return vectors, compute realized RMS = sqrt(A/H * sum (w' r_(t+k))^2). This is the risk of an idealized constant-weight daily portfolio (not a buy-and-hold execution simulation). Across m equal-length complete windows report pooled RMS = sqrt(mean(realized RMS squared)), mean realized RMS, mean estimate, MAE and bias of the strategy-specific risk estimate. The latter errors have different portfolio targets across strategies and must not be treated as same-target model ranking. Paired realized-risk comparison uses the same dates for all methods.

## Five strategies
- Equal Weight: fixed 1/n weights; risk estimate based on RV63 and C_t.
- Historical GMV: centered sample covariance of the last 63 sessions times 252.
- Persistence21 GMV: RV21 risk scale and C_t.
- Persistence63 GMV: RV63 risk scale and C_t.
- Selected forecast GMV: validation-selected ML05 method and C_t. If a persistence model wins validation, this strategy is explicitly not ML. Compare this against persistence63 to isolate the volatility forecast while keeping the same correlation and optimizer.

## Timing and scientific limits
The ML05 complete-window retrospective panel and purged chronological split are reused. Selection is frozen using validation MAE; models are refitted using matured pre-test labels only and held fixed during the test. Each decision uses history through t; future returns evaluate it afterward. This is an already-inspected historical holdout, not a pristine final test. Eligibility for complete retrospective targets can depend on future missingness. No orders, trading costs, drift, execution lag, turnover or wealth backtest. No guarantee of better risk or return. ML08 must use a predeclared walk-forward protocol, implement execution and costs, and use additional fresh data for confirmatory evaluation. The 2017 end date and fixed retrospective universe remain important limitations.

## References
- Markowitz, H. (1952). Portfolio Selection. Journal of Finance 7(1), 77–91. https://doi.org/10.1111/j.1540-6261.1952.tb01525.x (quadratic risk allocation).
- Andersen, Bollerslev, Diebold & Labys (2003). Modeling and Forecasting Realized Volatility. Econometrica 71(2), 579–625. https://doi.org/10.1111/1468-0262.00418 (realized variation forecasting; our daily RMS is an adaptation).
- Corsi (2009). A Simple Approximate Long-Memory Model of Realized Volatility. Journal of Financial Econometrics 7(2), 174–196. https://doi.org/10.1093/jjfinec/nbp001 (multi-horizon motivation, not our exact estimator).
The covariance factorization is a mathematical identity for standard deviations and correlations; substituting predicted RMS scales is our experimental design. See the existing ML06 report methodology for more references.

## Outputs
`summary.json`, `comparison.csv`, `window_risk.csv`, `weights.csv`, `asset_forecasts.csv`, and three PNG charts. Forecasts and target observations use decimal annualized risk, not percentages. Multiply by 100 for percent or percentage points. No production API or model serialization is added.
