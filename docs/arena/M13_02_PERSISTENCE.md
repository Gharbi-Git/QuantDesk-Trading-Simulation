# M13.2 — Arena persistence review

Baseline: M13.1 `414b75f`, based on validated M06 `ed57afae50a821c29d00fb91398da71cba5facb7`.

This candidate uses an explicit SQL migration and an Npgsql repository in Arena's own `qd_arena` schema. It intentionally does not change the shared EF Core context, snapshot, migration history or API configuration; the available shared source predates later identity migrations. The migration is a review artifact, not an EF migration or production provisioning command.

- `arena_matches`: immutable ID/session/rules, lifecycle state, exact UTC .NET ticks and duration ticks, version.
- `arena_participants`: two slots per match, per-match unique competitor identity, globally unique non-null account references, bot strategy ID, readiness.
- `ArenaMatchRepository`: local `quantdesk_test` only, fresh-create, consistent read (one SQL statement), trusted synchronous domain mutations, atomic version compare-and-swap and participant updates in a transaction. Reload after version conflict or uncertain commit. No automatic retries or external effects in callbacks.
- Reconstruction replays retained state through domain methods and restores exact last-change time. It does not retain per-participant event timestamps or an audit event log. Invalid aggregate snapshots fail closed. Ticks avoid PostgreSQL microsecond rounding; 1 tick = 100 ns since 0001-01-01 UTC. Schema-level constraints are complementary to domain guards, not a complete defense against privileged direct SQL writes.
- Account IDs are still references only; no FK to M07/P00 yet, no verification of real ownership, account type, eligibility or funding. M13 account provisioning must introduce these checks and coordinate shared migrations before use. No order admission, result completion, matchmaking, API endpoints or production schema deployment.

Run from repository root with Docker/Postgres running and all independent writers stopped:

`& '.\scripts\test\Test-ArenaPersistence.ps1' -ConfirmStoppedWriters`

The smoke refuses an existing `qd_arena` schema, obtains a cooperating advisory lease, installs the schema in one transaction, tests committed state with new connections and competing writers, then removes only its own newly created schema. No existing user, portfolio or exchange rows are touched. If interrupted by process termination/unknown commit, the schema can remain; do not blindly drop it. Inspect and reconcile before retrying. The SQL migration is not automatically applied by any API or EF command.
