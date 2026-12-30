# QuantDesk — Financial Cockpit (P00 / M07)

**Build target:** `feat/m07-trading-account-and-portfolio`, after the locally validated QD-057/QD-058 settlement patch (44 tests).

## Scope and integrity

This patch is based on the uploaded M07 context ZIP, the previously supplied Position Persistence patch, and the QD-057/QD-058 settlement patch. It adds **no new EF migration**. It overwrites just `Program.cs`, `App.tsx`, and `globals.css`; it adds four new C#/TS files. It does NOT overwrite settlement service, account/position entities, or DbContext.

### Behaviors delivered

- **QD-192:** Hash-linked Overview / Portfolio / Profile / Modules pages; browser back/forward support; user identity; loading/empty/error states; responsive cards.
- **QD-193:** Owned-account picker (populated from `/api/accounts`, never a hardcoded owner/account ID), immediate data reload on selection.
- **QD-198, stock slice:** Settled cash, stock holdings, weighted average cost, realized P&L, indicative NAV and unrealized P&L where an actual mark is present, journal and latest settled executions.
- **QD-054, stock slice:** Exact server-side decimal valuation. Reference mark = the selected account's latest verified settled stock execution within 24 hours. No fresh mark => market value and complete NAV are `null`, not guessed.
- **QD-056:** Owner-only `/valuation`, `/balance-history`, `/trades` read APIs. Cash history is journal-derived and exposes `reconciles` result. `/trades` is limited to 100 rows and never returns counterparty account IDs.
- **QD-208, UI slice only:** SignalR connectivity state, automatic reconnect (already in existing code), retry connection button, and refetch on player notification. **The full QD-208 requirement for account/session/order scoped subscriptions requires separate inspection and tests of server-side PlayerHub and publishers.**

**Not yet done:** full QD-053 options fees/multipliers, full QD-055 virtual-bank adapter, option positions, external exchange marks, market/session-aware pricing, tick sizes, journal pagination, pre-trade reservations, and M06 order matching. The PostgreSQL settlement service remains internal/trusted; no public fake trade endpoint is added.

**Important mark policy:** The current indicative valuation is based on a recent trade involving the current account, **not** a market-wide or external live quote. This provides a credible temporary calculation; it is not a substitute for a timestamped market-data source when M01/M12 are connected. Historical charts are **cash movements only**, not a fabricated equity/NAV curve. The 24h freshness limit is an explicit MVP policy.

## Install (PowerShell, from project root)

1. Ensure your prior settlement patch is present and its 44 tests passed. Review `git status --short` and preserve any local changes to the three files this patch replaces.
2. Download and extract:

   ```powershell
   Expand-Archive -LiteralPath "$HOME\Downloads\QuantDesk_Financial_Cockpit_Patch.zip" -DestinationPath . -Force
   ```

3. **No `dotnet ef migrations add` and no `dotnet ef database update`** are needed for this patch.
4. Run the supplied script (credentials are prompted locally and not written to disk):

   ```powershell
   .\scripts\test\Run-QuantDesk-FinancialCockpitTests.ps1
   ```

   If Windows blocks execution of your locally downloaded script, review its contents and run explicitly:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test\Run-QuantDesk-FinancialCockpitTests.ps1
   ```

   Expected **target:** 54 tests (the 44 previously passed, plus 10 valuation test cases), and a successful React production build. These totals are **not verified on your machine until you run them**.

5. Start API + frontend with your existing local settings. Inspect `http://127.0.0.1:5173/#portfolio`.

## Professor demo smoke test

1. Guest sees sign-in, not private account data.
2. Sign in as Player A; create an account if needed. Show real `$100,000` starting cash; cash-only NAV = cash; `balance-history.reconciles` is true.
3. Navigate `Overview -> Portfolio -> Profile`, use browser back/forward, test at narrow viewport. Account selector options must come only from server-owned `GET /api/accounts`.
4. The cash chart says it needs more movements until there are actual journal events. The trade tape says "No settled trades yet" until trusted executions exist.
5. For a settled stock position: average cost = cost basis / shares, and realized P&L is preserved. When the account has a recent own fill mark, market value = quantity * that price and indicative NAV = cash + marked stock market value. When any mark is missing/stale, the full NAV and unrealized P&L are unavailable, never silently partial.
6. As Player B, request Player A's `/api/accounts/{A}/valuation`, `/balance-history`, and `/trades` => **404**. Anonymous request => **401**.
7. Disable API/network: UI shows error. Re-enable: Refresh reloads. Observe SignalR status/retry; **do not claim verified private stream subscriptions without separate PlayerHub integration tests**.

## Commits and branch

After validation, stage only these files (no `.env` or temporary README files):

```powershell
git add -- apps/api/src/QuantDesk.Api/Program.cs `
  apps/api/src/QuantDesk.Api/Portfolio/PortfolioInsightsEndpoints.cs `
  apps/api/src/QuantDesk.Modules/Portfolio/Application/PortfolioValuationCalculator.cs `
  apps/api/tests/QuantDesk.IntegrationTests/PortfolioValuationDomainTests.cs `
  apps/web/src/app/App.tsx `
  apps/web/src/app/PortfolioInsights.tsx `
  apps/web/src/app/styles/globals.css `
  scripts/test/Run-QuantDesk-FinancialCockpitTests.ps1

git diff --cached --check
git diff --cached --stat
# Check review output, then commit and push.
```

## Why this is a good professor explanation

"Our backend is authoritative for account cash, long-only positions, and verified settlement. We calculate stock cost basis and realized P&L using exact .NET decimal arithmetic. The financial cockpit retrieves only the signed-in player's accounts. NAV is a mark-to-market quantity and is therefore shown only when every open holding has a usable recent mark. We explicitly label our current trade-based mark; real market feeds are a separate integration. Every cash movement is auditable, and the cash journal must reconcile exactly with the account balance. SignalR delivers notification-led refresh but cannot bypass owner-protected HTTP endpoints."
