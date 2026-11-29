# M06.14 — D1/D2 integration handoff and release gate

Status: D2 test implementation validated in the successive Windows smoke runs; consolidated regression pending. Proposed application contract, **not a signed shared interface or production approval**. Source basis: the M06 operational, multi-epoch, authenticated rotation, API composition and provisioning packages, M07 reservation and snapshot packages, V2 Protobuf, and Arena vision. D1's latest source was not available for review. Do not change M05/M08/M01/M12 or freeze new shared DTOs until both developers review their actual code. No production enablement in this patch.

## Current integration surface (existing code, not player-facing)

- `contracts/proto/quantdesk/v2/exchange_outcomes.proto` imports V1 `exchange.proto` and exposes GetStatus, RegisterBook, SubmitOrder, CancelOrder, GetCommandReceipt, GetDeliveryBatch. V4 journal format is distinct from V2 protocol and SQL schema version 2. The API backend owns the authenticated mTLS connection. Players/bots never connect to gRPC directly.
- `apps/api/src/QuantDesk.Exchange.Operational/OperationalTradingFlow.cs`: `PrepareRegistrationAsync(Guid id, W.BookKey book, CancellationToken ct)`, `PrepareSubmissionAsync(Guid owner, Guid id, W.EquityLimitOrder request, string admission, string riskVersion, CancellationToken ct)`, `PrepareCancellationAsync(Guid owner, Guid id, Guid targetSubmission, CancellationToken ct)`, `DispatchAsync(Guid id, CancellationToken ct)` returns V2 `CommandReceipt`. `ProcessNextAsync` returns `OperationalProgress(LastCommandSequence, HighWatermark, AppliedCommand)`. `RecoverOneAsync(bool resumePreparedTestCommands=false, ...)` reconciles existing journal decisions; new dispatch is test-only opt-in. Current flow rejects DB names other than `quantdesk_test`. Admission strings are fixtures, not proof of M08 authorization. Do not expose these trusted primitives directly as HTTP endpoints or pass strings provided by a player.
- `OperationalCommandStore` persists exact request/decision bytes, global command IDs, epoch, owner, order ID, target submission, admission reference, risk version, phase and decision sequence. `ReadAsync` is a trusted internal read; owner-scoped public projection is not implemented. Do not update these tables directly from D1 modules. `JournalBinding(Epoch, ObservedHead, Cursor)` gates recovery; retired epochs are read-only. A decision sequence identifies a command within its epoch, not a unique execution or global order sequence.
- M07 `IPortfolioSnapshotReader.ReadOwnedAsync(Guid ownerUserId, Guid accountId, CancellationToken)` is an account-wide owned read model, not session authorization. Snapshot fields include CashBalance, ReservedCash, AvailableCash, Version, AsOfUtc, nullable Nav/MarketValue, MissingMarkInstruments and per-position Quantity, ReservedShares, AvailableShares, MarkPrice and MarkAsOfUtc. Accounting version does not prove price freshness. Verify latest interface with D1 before freezing.
- M07 `PortfolioReservationService.ReserveAsync(ownerUserId, orderId, accountId, sessionId, instrumentId, side, quantity, limitPrice, ct)` and `ReleaseConfirmedAsync` are invoked by the trusted coordinator; M05 must not call a second reserve/release/settle path. M07 settlement is the authority for cash and holdings. No internal infrastructure imports between modules in final shared architecture; existing test composition is not the final boundary.
- `OperationalExchangeApi` is disabled by default; explicitly enabled only in Development on local `quantdesk_test`, schema 2 and mTLS. `GET /api/admin/exchange/recovery-health` requires AdminOnly and reports ready/unavailable only. No player routes. Recovery health is not equivalent to M08 admission readiness. Provisioning and rotation are separate maintenance actions, not API endpoints.

## Proposed shared application responsibilities

| Boundary | Producer / consumer | Required semantics (review with D1) |
|---|---|---|
| Admission | M05 -> trusted trading coordinator | Authenticate caller; establish owner/account/session membership; validate instrument, lifecycle, side, integer quantity, limit price; issue immutable order and command IDs; get M08 verdict before prepare. |
| Risk | M08 -> M05/coordinator | Server-side durable approval or rejection, reference and version, exact immutable order/account/session binding, validity and expiry, rejection category. Define risk snapshot inputs, revalidation and concurrency policy. No client-supplied authorization strings. |
| Portfolio availability | M07 -> M08/M05 | Owner-scoped available cash/shares, position and accounting version; M07 atomically enforces hold even if prior read is stale. |
| Cancellation | M05 -> coordinator | New cancellation command ID references the accepted owned submission. Session/risk policy for cancellation must not strand protected reservations. Reconcile unknown outcomes before retry. |
| Outcomes | M06/M07 -> M05 | Read/projection of durable accepted/rejected command, order remaining quantity, execution IDs and financial processing watermark; design durable projection/outbox, consumer idempotency and authorization. |
| Market observations | M01 -> M07/M08/M13 | Canonical instrument and currency, price, authoritative timestamp/sequence, source, validity/freshness, shared observation policy. No fabricated mark when unavailable. |
| Simulation | M12 <-> M13 | Shared session ID, authorized instruments, simulation clock, lifecycle transitions, stop-admission/drain signal, common final mark. Liquidity agents use owned funded accounts and same admission path. |
| Strategy runtime | D1 -> M13/M05 | Signals through identical admission pipeline, bound participant/account and rate budget. No direct engine or ledger mutation. |

### Proposed immutable submission envelope (logical fields only)

`commandId`, `orderId`, `ownerUserId`, `accountId`, `sessionId`, `instrumentId`, `side`, `quantity`, `limitPrice`, `admissionReference`, `riskPolicyVersion`. Add authorization time, expiry, exact payload binding and correlation metadata in the shared admission design. Owner/account derive from server identity; public client request must not assert authority. Use GUIDs for owned identities in C# and the existing canonical wire ID format, and retain the same IDs and payload on retry. Long-only USD equity limits; integer shares, 4-decimal exact price scale (1 USD = 10000 native units), checked notional. No options multiplier, shorting, fees, market order or leverage contract assumed. M11 is a later separately reviewed extension.

### Lifecycle and recovery semantics

1. M05 authenticates and validates the requested session/instrument. M08 approves the exact order with a persisted decision. Rejection before dispatch creates no engine decision or hold.
2. Trusted coordinator durably stores intent; M07 reserves cash at limit or available shares; only a confirmed reservation can be dispatched. If reservation fails after intent creation, the unresolved intent must be reconciled explicitly; do not blindly replay or release. Real admission recovery/revalidation still needs design.
3. Dispatch the original command to the authenticated active journal. Definitive accepted/rejected receipt is persisted. Timeout, transport failure or missing receipt is **unknown**, not a business rejection. Keep the hold until authoritative reconciliation. Never retry with a new ID simply because the response was lost.
4. Consume in order and verify exact recorded decision. For an accepted submit, settle executions by unique execution IDs; an accepted resting order can have zero fills. Definitive rejected submit releases its own unfilled hold. Rejected cancellation does not release a hold; accepted cancel releases only the remaining amount. M07 effects must finish before advancing cursor. Unknown/unreconciled commands block progress. Never advance past an error.
5. M05 status projection is a separate shared design: distinguish pending admission, reserved, accepted/resting, partial, filled, rejected, cancel pending, cancelled, reconciliation required. These are proposed external states, not the current DB `phase` enum (pending/reserved/accepted/rejected). A receipt alone is not a completed financial settlement. Replayed fills and outcomes must not double-debit or double-credit.
6. Finalize Arena: fence new admission including bots, stop liquidity/strategy producers, cancel resting orders, consume all authorized outcomes, resolve reservations, take common final marks, persist result once. Missing prices or unresolved settlement block finalization. NAV = cash including holds + all owned shares times agreed marks. Do not subtract reserved assets twice. Exact ranked rules/tie-break/disconnect/timeouts are not approved.

### D1 review request / required evidence

Provide latest branch/commit plus M05 services, DTOs and order state machine; M08 risk interface and decision persistence, concurrency/expiry policy; M01 instrument and mark contract; M12 session/clock/liquidity interface; bot strategy interface; current shared contracts/migrations. Agree server-to-server boundary, ownership checks, versioning, exact identifiers, cancellation authorization, outbox projection, and end-of-session coordination. D2 will adapt only its owned composition and ports with shared approval. Do not merge from old source exports blindly. V1/V2 wire schema is already reviewed separately; this does not approve the application contracts.

## Cross-developer acceptance matrix (not yet run)

| Case | Required result |
|---|---|
| Unauthenticated or wrong owner | No intent, reservation or dispatch |
| Wrong session/instrument or closed match | Reject before reservation |
| Risk rejected, expired, wrong order, or reused approval | No unauthorized dispatch |
| Two competing orders against limited funds/shares | M07 prevents overcommit; rejected hold path reconciled |
| Same command ID with same payload; different payload | Same outcome; conflict for changed payload |
| Loss of receipt, restart, settlement retry | No duplicate financial effects; recover original IDs |
| Partial fill and cancellation; rejected cancel | Actual fill settled; remaining released only on confirmed cancel |
| Rogue journal decision, retired epoch or unhealthy engine | Stop safely, preserve holds/checkpoint |
| Two authenticated players, authorized liquidity | Real M06 executions and M07 ledger with session isolation |
| Match end, missing mark or pending settlement | No premature scoring; immutable result after verified drain |
| Bot strategies / liquidity agents | Same authorized reservation pipeline, bounded rate |

## Final regression and handoff gate

Run `Test-ExchangeFinalRegression.ps1 -ConfirmStoppedWriters` from repository root in Visual Studio developer PowerShell with Docker PostgreSQL ready and M07 test migrations applied. Stop independently running writers; local `quantdesk_test` must have no operational schema and no active holds. The first rollback test verifies that. Do not drop an existing schema or data to satisfy the test. The runner extends the previously validated 13-stage regression to 21 stages, including both SQL rollback tests, persistence, flow, worker, v1 hosting, native archival and the combined v2 provisioning/API/rotation smoke. Password prompts: two psql prompts plus the managed-suite prompt; nested scripts may prompt if their implementation requires it. Reuses existing vcpkg, builds native and .NET tests, writes report/TRX under `$HOME/QuantDeskBuild/reports/m06-final-*`; no secrets in summary. Do not publish raw TRX without review. It stops on first failing stage and restores the selected environment variables. Expected final line `M06 FINAL REGRESSION PASSED (21/21 STAGES, TEST ENVIRONMENT ONLY)`. All stage counts include preflight and Git metadata; not a count of individual test cases. Commit prior provisioning changes first; review and commit this handoff patch before final regression for a stable tracked commit. Untracked sources still limit reproducibility; clean checkout verification remains required.

## Release decision and remaining limitations

D2 core implementation can be handed off for review after consolidated regression. **Not production-ready or end-to-end playable.** No D1 risk enforcement, player-facing order admission or status projection yet. Test-only database and Development gates remain. Cooperating advisory leases do not fence independent writers or lock-loss during separate M07 commits. Journal capacity is finite (configured 512–2048) and protected cancellation slots must remain available; agree match order-rate budget and maintenance scheduling. Rotation requires drained journal and reconciled SQL; filesystem/DB commit is not atomic, no crash-resumable rotation. Managed TLS lifecycle, production permissions, clean checkout/regression and reviewed migrations remain required. No manual persistent provisioning as part of final regression. No automatic upgrades or history deletion. M13 can begin independent domain/lifecycle and account-provisioning work, with trading disabled until shared contracts and two-player acceptance gate pass.
