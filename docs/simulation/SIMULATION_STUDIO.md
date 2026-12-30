# QuantDesk Simulation Studio — UX patch

## Scope
This is a frontend-only upgrade against `QuantDesk_Full_Project_Audit.zip`. It is compatible with the previous Markets Workspace patch (no overlapping files). It changes the Simulation page plus the shell Refresh visibility on Simulation only. No database, API, native matcher, order-entry, portfolio settlement, identity, Arena, Learning, Market Data or Python changes. Existing case IDs and persisted sessions remain valid.

## Workflow
- `#simulation`: Studio landing page with real counts from the authenticated session list, three recent sessions, compact objective rows, shared market creation and join.
- `#simulation/history`: filterable paginated session history (latest update first, 8 per page).
- `#simulation/reports`: completed sessions only. Selecting a completed session opens a dedicated report at the existing `#simulation/<UUID>` route. The full trading record remains accessible.
- New simulation opens a native modal with four steps: Objective, Market setup, Workspace, Review. Next validates the applicable step. Create still calls the original API with a fresh request ID; it opens a waiting session rather than automatically starting the matcher.
- All sessions use SIM-EQ, USD and synthetic prices. Historical replay, leverage, real execution, multiple tradable instruments and fee modeling are not added. Starting holdings are empty.
- Duplicate setup copies the persisted session's current clock, seed, cash, model, case and duration into the wizard; it does not duplicate balances, executions or membership. Chart settings use current local preferences, not historical persisted preferences. Changing the objective resets duration to the case default.
- List auto-syncs every 15 seconds while visible and idle, on window focus, and after commands. Live session polling remains every second until completion. A completed session does not poll. The normal Refresh buttons are removed for Simulation only; error reconciliation and engine check remain accessible. No change to global refresh elsewhere.
- Join accepts a full UUID; server remains authoritative on invitation ownership, capacity, session state and membership. Clipboard access can be denied; manual input/copy remains possible.
- Reports display existing account values, real executed trades and the recorded synthetic reference path, not estimated equity history. JSON export is a local download of the visible user's report and personal executions. No fabricated score, drawdown or benchmark.

## Financial objective mapping
| Existing ID | New name | Real metrics |
| --- | --- | --- |
| directional | Portfolio growth | Final reference-marked equity, total return and P&L; single tradable instrument |
| inventory | Risk & inventory control | Peak holdings versus the configured illustrative 25-share objective; final P&L; no automatic penalty |
| execution | Execution quality | Gross purchase completion (30-share target in current engine, capped at 100%), average buy price minus $100 opening reference; gross purchases are not net holdings |

## Installation and rollback
Stop the dev backend and Vite before installation. Run `Install-QuantDesk-SimulationStudio.ps1 -RepoRoot <path>`. Installer checks normalized SHA-256 for all source and destination files before writes, skips already installed files, backs up replacements and reverts attempted writes on a copy error. If a local file differs from the audited snapshot, it refuses before changing anything; do not bypass this protection. Backup path is printed. `Restore-QuantDesk-SimulationStudio.ps1 -RepoRoot <path> -BackupRoot <printed path>` reverses only files installed by that run, after confirming all still match the installed hashes. Backup source must still exist. Keep the ZIP and backup until validation passes. No dependencies or settings changed.

## Local validation commands
From the repository root, after stopping all application writers but leaving PostgreSQL/Docker up:

```powershell
Push-Location .\apps\web
npm run build
npm test
Pop-Location
# Optional full repository non-regression validation, with dedicated test database configuration:
& '.\scripts\test\Invoke-QuantDeskValidation.ps1' -ConfirmStoppedWriters
```

The previous frontend baseline before the Markets patch was 202 tests. This patch adds 11 Vitest cases. Use the actual post-Markets count as your baseline (do not assume a fixed count across local changes). Do not set the test connection string to a production/development database or run a destructive reset. The existing validation script supplies its dedicated test database configuration.

### Manual acceptance checklist
1. Launch Simulation. Landing should be flat, no nested cards or full history table; gold accent and transparent native background; no shell/desk Refresh. Other pages keep their original refresh.
2. New simulation: Objective > Market setup > Workspace > Review. Back/Continue preserves values. Esc/Cancel creates nothing and returns focus. Try all three cases. Verify names/explanations against the actual engine rules.
3. Enter invalid cash ($99), invalid steps (61), fractional or out-of-range seed. Continue must be blocked. Restore valid input, change clock to manual and verify duration label. Change chart preference; chart preview is labelled illustrative.
4. Create valid Solo session. Existing Waiting lobby opens; no orders until Start session. Start, submit a protected/limit order, pause, resume, advance manually, finish; financial results and hold release use original engine.
5. Open history using View history and URL `#simulation/history`. Refresh the browser; history route should survive. Search by old/new scenario names and session ID, filter status and mode, use pagination if enough sessions. Open paused/waiting/running desk without automatically resuming. Browser Back returns to previous view.
6. Complete a session. Dedicated report opens. Check cash, equity, total P&L, return and personal executions against the full trading record. Recorded reference path must not be interpreted as equity curve. Export JSON and verify owner-visible figures. Duplicate setup: review values, cancel (no new session); then create and verify new session starts empty.
7. Shared: select Create shared session, confirm Shared in Review. Copy host invitation, sign in on a separate browser as another Player and paste code. Invalid UUID cannot submit. Host cannot start until both participants have joined. Guest never gets host controls. Verify existing authorization and common order book.
8. Simulate network failure. List displays error rather than claiming no records; retry works. Uncertain command keeps original request ID for safe retry. Existing active-desk polling and stale version handling remain.
9. Check at desktop, narrow and short viewport, keyboard tab navigation, modal scroll/footer, report layout and clipboard denial fallback. Check Arena, Markets, Learning and other pages for no CSS or refresh regressions.

## Evidence from build environment
- `studioModel.ts` and `simulationApi.ts` strict TypeScript compile using TypeScript 5.8.3.
- All 11 new Vitest test bodies executed via an isolated Node assert-compatible test harness (not actual Vitest), passed.
- 7 TS/TSX files syntax transpilation passed; CSS stylesheet parsed without syntax errors.
- Full project TypeScript 6 / React / Vite / Vitest and real browser tests were not run: dependencies are not installed in this environment. Windows PowerShell installer not executed here. No live API/database validation performed. No claim of a verified screenshot.
