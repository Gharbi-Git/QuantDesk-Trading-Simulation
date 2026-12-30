# PvP A+B workstation increment

This candidate builds on Private Competition Rules. It does not complete all of A+B. No native protocol, trading command or financial settlement changes. Preserve journals, active match safety, and the normal database.

## Implemented
- Separate keyboard-accessible duration and capital radio groups, mapped to server-approved immutable presets. Public matchmaking remains fixed.
- Development launcher aligns API and Vite on port 5144 and checks `/health` before launching Vite. It does not restart or kill existing processes. Docker/Keycloak must be started separately. A healthy bootstrap endpoint is not a full trading-readiness guarantee.
- SMA, SMA-seeded EMA, Bollinger bands (population standard deviation, 2 sigma), Wilder RSI (flat=50) and ATR, MACD 12/26/9, stochastic %K, and match-anchored execution VWAP. Periods are observed chart bars; no backfilled prices. Current bars may be incomplete. VWAP is exact price*quantity weighted over verified executions, not reference-bar approximation. Indicator selections and horizontal levels are local to the chart instance.
- Cumulative displayed depth, midpoint, spread in basis points, and displayed quantity imbalance; up to 10 levels per side. Not entire market liquidity.
- Reference-mark position market value and unrealized P&L from owned quantity and actual cost basis (unavailable if basis absent). This is indicative, not liquidation value. Order filters and hypothetical long risk/reward calculator; no protective orders are submitted by the calculator.

## Release gates not completed
A: durable surrender/early cutoff, automatic forfeiture, durable presence/restart recovery, mutual rematch, opponent avatar consent, full unknown-command recovery. B: genuine market/IOC/FOK orders, stop/stop-limit/take-profit/trailing/bracket/OCO, atomic replace, bulk cancel and close, fee accounting and execution quality, self-trade prevention, chart-based order placement, trendline/Fibonacci tools, alerts and notifications, advanced watchlists/multi-asset. Do not advance to C on the strength of this patch alone. Existing native deadline prevents premature closure and is intentionally unchanged. Do not substitute marketable limit orders for genuine market orders.

## Acceptance
Run `scripts/test/Invoke-QuantDeskValidation.ps1 -ConfirmStoppedWriters` with Docker running and API stopped. Start `scripts/Start-QuantDeskDev.ps1` from repo root. Confirm public terms unchanged; private choices show correct rule ID and both players see same rules. Test all nine combinations at creation, one 15-minute match to completion, disconnect/recover, chart sources and zoom, indicator warmup, no VWAP before fills, depth/position values, and unchanged BUY/SELL/CANCEL behavior. Stop on unexplained conflicts. Native settlement and full browser validation remain required.
