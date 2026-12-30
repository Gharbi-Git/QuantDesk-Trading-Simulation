# ML09A — Native Portfolio Intelligence (local development)

This is the first native integration slice, not a live-market or production deployment. Existing ML00–ML08 remain unchanged.

## Architecture

React `#intelligence` → authenticated .NET `/api/portfolio-intelligence` → fixed loopback FastAPI `127.0.0.1:8072`. Existing Vite `/api` proxy is reused. The research service is separate from Q01 (8071). Never expose port 8072 or bind it to 0.0.0.0. No new database migrations, trading, Docker or market data dependencies. The service accepts only a fixed catalog of prepared snapshots. D1 adapter is a future implementation of `PriceProvider.load`, returning `MarketSnapshot(prices, metadata)`; no arbitrary URL is accepted. The current implementation supports daily USD research equities/ETFs on the XNYS reference calendar and synthetic weekdays. It deliberately rejects other currency/calendar/asset-class assumptions; generalized calendars/horizons require a subsequent implementation and revalidation.

## Methods and conventions

- ML01 daily simple returns r(t)=P(t)/P(t-1)-1, missing endpoints excluded on the expected session grid, no forward fill. ML02 annual arithmetic mean = 252 mean(r); sample covariance = 252 Cov(r). Historical variance = w'Σw. Long-only, fully invested risky sleeve, uniform cap. Infeasible objective/cap returns explicit error.
- ML03 objective profiles, equal-weight benchmark, and one-way turnover = 0.5 sum |w_new-w_current|. Optional account comparison is derived by .NET from the authenticated owner's Personal account's positive recent marks. Every stock must be covered; options, non-USD, missing marks, no eligible holdings and unknown symbols are rejected. No arbitrary symbol guessing. Cash excluded; virtual capital becomes marked stock value. Current stock weights evaluated with historical risk, not point-in-time historical account holdings or live quotes.
- ML04 capped HRP projection and correlation PCA; correlation heatmap, 21-point efficient frontier (or singleton if degenerate). Estimation window counts expected sessions before dropping missing rows. Minimum 126 valid daily returns.
- ML05/08 Random Forest fixed recipe (not automatically selected for deployment): 150 trees, depth 5, min leaf 8, seed 42, log target transformed back with exp. Predict annualized next-21-session RMS volatility; latest 63 complete daily returns provide features. All matured training targets strictly precede origin, minimum 30 complete origins. Forecast uses expanding past up to cutoff, independent of classical lookback setting. It is not a return or price forecast.
- ML06 exact finite-background interventional Shapley decomposition of annualized volatility in decimal units. Four evenly spaced complete training origins as reference, one selected asset per request. No causal interpretation or fresh independent holdout validation.
- ML07 hybrid covariance D C D, C from the latest 63 returns, D forecast RMS scales. It is a distinct risk estimate, not directly a centered sample volatility.
- Data and training fingerprints record as-of observations and matured training table; no serialized model registry yet. Refit per request; bounded to one concurrent analysis in this single-worker local service. Dataset hash is provenance of full prepared source, not cutoff fingerprint.

## Run

Keep existing PostgreSQL/Keycloak and .NET/React setup. Run `apps/quant-engine/Start-ML09.ps1` in a separate PowerShell window. Then restart existing API and web. Sign in as Player, choose **Portfolio Intelligence**. If no prepared dataset, run existing ML00 preparation; do not invent data. Historical dataset stops 2017-11-10. No live D1 adapter.

## Validation checklist

1. `python -m unittest discover -s ml/tests -q` from engine root (112 previous + 13 new tests = 125).
2. `Invoke-RestMethod http://127.0.0.1:8072/health` and `/catalog`.
3. `dotnet build apps/api/QuantDesk.sln`; existing test suites and `npm run build`, `npm test` in apps/web.
4. Sign in as Player; historical & synthetic runs. Change cap, risk budget, lookback, date and symbols. Infeasible cap/return floor must fail without stale result. Early cutoff should allow classical allocation when enough data and explicitly decline forecast if insufficient matured labels. For account comparison, ensure cash exclusion and rejection of unknown symbols/options/missing marks. Test signed-out/admin access, missing CSRF, foreign account ID, malformed request, concurrent request, engine offline; no account writes. Restart service and repeat deterministic same inputs.
5. Verify other workspaces remain unchanged. No new migrations. Check `git diff` for two surgical shared-file edits.

## Deferred

ML09B: historical strategy lab using ML08, richer model registry/diagnostics, live D1 adapter and parameter generalization after contract agreed. ML10: Financial Time Machine. No production authentication between service processes; local single-user development only. No real investment recommendation.
