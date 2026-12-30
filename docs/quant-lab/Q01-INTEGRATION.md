# Q01 — integration gate (not yet implemented)

The public repository overview confirms ASP.NET Core and React, but the current local source was not available when this patch was generated. Do not apply guessed edits to Program.cs, App.tsx, DbContext, routing, market data, or trading services. This overlay adds isolated files only. The local preview runs without changing trading state.

## Q01-B: integration after reviewing the actual source

1. Inspect the current backend bootstrap, dependency injection, auth policies, market data contracts, historical bar quality, portfolio/account query services and research persistence conventions. Inspect current React routes, navigation and API client. Confirm whether the repository already implements risk/backtesting modules; reuse rather than duplicate them.
2. Add an authenticated .NET QuantResearch orchestration module. The .NET service builds the Python input using allowed assets and market data, validates ownership for imported account portfolios, and sends a private loopback/internal request using HttpClient with bounded request and response sizes, cancellation and timeouts. Return structured errors for upstream unavailability. Never accept arbitrary upstream URLs. Do not expose raw Python endpoints publicly. The current local-only middleware must be adapted for a verified internal deployment configuration, with an explicit service authentication mechanism and private network policy.
3. Convert positions and cash to current portfolio weights using consistent as-of prices, currency and valuation rules. Q01-A only supports fully invested risky assets, so either clearly exclude cash and label normalized risky sleeve or explicitly extend the math to include cash before claiming account-wide analytics. Reject unsupported options, negative positions or mixed currency until models support them.
4. Map historical adjusted daily prices as of the simulation clock (not wall clock). Use intersected date sets and a documented calendar. Record provider, adjustment type, currency and dataset fingerprint. Validate data gaps and coverage before analysis.
5. Add React Quant Lab route with native design components. Reuse the current authenticated API client; do not embed an unauthenticated localhost iframe into the production app. Port controls and output tables/charts from the local preview. Render incomplete tabs only when implemented.
6. Persist immutable research input snapshot, source metadata, results, model version, request hash and owner using existing database patterns; enforce owner access. Add migrations only after inspecting schema. No orders or position changes in Q01.
7. Run existing .NET unit/integration tests, frontend build/test, ownership tests, migration smoke and a read-only trading regression. Verify unavailable engine behavior and simulation clock fencing. Only then mark Q01 integration complete and proceed to Q02.

## Scope ledger

Implemented in Q01-A: standalone Python/FastAPI, CSV/manual research, daily return estimates, covariance/correlation, equal weight and constrained long-only minimum variance, performance/risk analytics, local preview, browser history and JSON export, Python tests, Windows scripts.

Pending Q01-B: .NET orchestration, historical data adapter, account import, authenticated React navigation, durable server history, integrated CI and regression validation. Q02: Markowitz/target return/maximum Sharpe/efficient frontier. Q03: advanced risk. Q04: chronological backtesting. Q05+: ML.
