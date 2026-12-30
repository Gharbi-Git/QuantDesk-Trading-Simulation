# M13.7c.3b — Liquidity financial integration (review candidate)

Local quantdesk_test only. Install after M13.7c.3a. Stop all independent identity, order and settlement writers. No live migration, public endpoints or scheduled worker. No C++ or RPC contract changes.

## Authorization

A fresh schema now gives each admission exactly one role: competitor_id (participant FK) or liquidity_owner_id (match-specific genesis FK). A generated owner_id provides a common read key. Cancellation binds the exact order, match and owner via a composite FK. The maker is not added to arena_participants. `ReserveAsync` remains the human-only path; the separate trusted `ReserveLiquidityAsync` accepts no user or account ID, deriving both from genesis. It requires the dedicated suspended identity, both active players, persisted readiness, the funded instrument and an open competition. M07 reserves actual cash or inventory in the admission transaction. Maker-enabled participant orders also use the funded instrument. Historical settlement can continue after cutoff.

## Exchange and accounting

Dispatch, settlement and cancellation derive the scope from stored match and maker genesis under the match lock; exact comparison with authenticated transport prevents a two-account downgrade or foreign maker binding. Old unfunded matches keep the original two-account scope. Both sides of a fill must have authorized admissions, holds and durable receipts. Existing M07 execution receipts keep settlement idempotent. Terminal reconciliation includes all three account IDs and refuses untracked reservations. Existing closure orchestration can cancel maker remainders and seal the journal. Unknown decisions still block scoring. Trusted callers must not bypass the dispatcher or modify genesis directly.

## Tests and limitations

The new smoke scenario provisions real virtual opening inventory (20 shares) and cash ($10,000), starts two players with $1,000 cash each, admits maker orders and tests over-reservation, duplicate retries, late rollback, incorrect owner/scope/instrument and cutoff. A journal double simulates both players buying a share at $90 then one reselling at $80. Expected cash: $990/$910/$10,100; shares: 0/1/19. Closure must release unused holds and seal at sequence 6. The prior two-player settlement, cancellation and closure smoke cases are retained. The double is not a real matching engine. .NET, PostgreSQL, PowerShell and gRPC runtime tests have not been executed in the packaging environment. Run accumulated tests, including the 90-case native suite and both mTLS regressions if not already validated. No new native tests in this package.

The maker remains a suspended local test identity, not a production service principal. The financial admission layer enforces available assets, not a finalized maker exposure cap or quote policy. Automatic market maker scheduling, quote generation/refresh, journal provisioning and live end-to-end validation are still needed. Explicit funding precedes activation. Single instrument only. No scoring or participant ranking is implemented here.
