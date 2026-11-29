# M13.1 — Arena domain foundation

Status: candidate, pure domain + unit tests. No schema, API, UI, engine or D1 changes. Basis: QuantDesk Arena Vision and M06 D1 handoff. Baseline regression: ed57afae50a821c29d00fb91398da71cba5facb7 (21/21 stages, test environment only).

## Model

- `ArenaMatch`: explicit match/session GUIDs, mode, immutable rules, two participant slots, UTC timestamps, state transitions.
- `ArenaRules`: version, identical virtual starting cash in USD, warmup/countdown/trading durations supplied by caller. No default competition length or capital is chosen. Positive cent-based starting cash fits decimal(20,4). Warmup can be zero; countdown and trading must be positive. The test numbers (USD 10,000, 5s, 3s, 10min) are fixtures, not approved rules.
- `ArenaCompetitor`: human P00 user ID or bot runtime instance ID with strategy ID. Two different instances may use one strategy. Bot identity ownership and strategy existence are future trusted service checks.
- `ArenaParticipant`: immutable snapshot, slot 1/2, optional M07 account reference and readiness. Each participant needs an account before ready. No account replacement, duplicate competitor ID or duplicate account within a match. PvBot permits either join order; modes enforce exact human/bot counts. Public collection is read-only; internal mutation replaces immutable snapshots.

## Lifecycle

Waiting -> Ready (both slots funded/account references and ready flags; actual funding is not verified here) -> Warmup -> Countdown -> Running -> Finalizing. Completed is reserved for future verified drain and result persistence; no method can enter it yet. Cancelled is terminal and may be reached only before Running. No disconnect/forfeit/ranked/tie rules yet. Caller supplies UTC server timestamps; mutations cannot regress. Late scheduler start uses actual start and grants full duration. New-order time predicate is [StartedAtUtc, TradingEndsAtUtc); equality at end is closed even before finalization runs. Cancel/reconcile after end is a future distinct operation. No auto timer or scheduler yet. Aggregate methods reject invalid repeats; application command idempotency, concurrency and persistence are next-stage requirements.

## Boundaries

`AttachTradingAccount` records an ID, it does not create an account or verify M07 owner, Arena account type, opening inventory/cash, isolation across matches or funding. `IsTradingWindowOpen` is only a necessary time predicate, never order authorization. Match/session uniqueness across aggregates, global account exclusivity, actual P00 authentication, trusted time, D1 shared session registration, M08 approval and M07 reservation remain application/persistence responsibilities. No EF model discovery changes. No bots or liquidity agents run. No result calculation, fund transfer or player endpoint. Do not expose these methods directly via HTTP.

## Test and install

Run from repository root, after creating `feat/m13-arena` from the validated baseline and committing prior tracked changes. Installer only adds five files; verifies hashes, checks branch and baseline ancestry, refuses overwrites. No DB password, Docker, C++ or new dependencies required for the focused unit tests.

`dotnet test .\apps\api\tests\QuantDesk.UnitTests\QuantDesk.UnitTests.csproj --filter FullyQualifiedName~QuantDesk.UnitTests.Arena --verbosity normal`

Then run the complete existing unit suite without filter. Next: durable persistence + concurrency and uniqueness, followed by M07 account provisioning (shared reviewed migration) and application lifecycle. Before enabling trading, complete D1 contract review and two-player acceptance gate. M12 ownership follows the Arena vision (D1); existing older ModuleCatalog not changed here.
