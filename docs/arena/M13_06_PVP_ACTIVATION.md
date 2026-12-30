# M13.6 — PvP readiness and timed activation (review candidate)

Baseline: `3e119fb` (`feat/m13-arena`). This slice remains restricted to local `quantdesk_test`, with all API, trading, settlement and Arena writers stopped. No production migration, public endpoint, worker, UI, bot activation, market-session creation or actual order admission.

## Protocol

- `ArenaPvpActivationService.ConfirmAsync(matchId, userId, expectedVersion)` is a trusted internal seam. A full human PvP match and an active local participant identity are required. The supplied ID must be bound to an authenticated principal at a future endpoint; this service does not authenticate anyone.
- A first confirmation is persisted separately from aggregate readiness. It changes the match version but leaves its domain lifecycle timestamps, account references and readiness flags unchanged. A replay by the same active participant returns current state, including subsequent cancellation, without mutation. A new request with stale version fails and requires reload/retry.
- When the second participant confirms, both local identities are rechecked under share locks. Missing M07 accounts are created with the exact same immutable ruleset capital in USD; existing M13.4 attachments must satisfy the existing pristine account verification. Both readiness flags and the transition to Warmup commit with the second confirmation, account/portfolio/journal graph and match version in one transaction. On the normal queue path, neither account exists before this transaction. A previously separately funded account is not re-funded or removed on failure. Do not invoke standalone M13.4 funding in the coordinated flow.
- `AdvanceAsync(matchId, expectedVersion, target)` is a trusted scheduler seam only. Explicit target Countdown or Running must follow the current phase and its deadline; both persisted consents, active users and pristine ready accounts are checked before advancing. A replay of the current target is read-only; other stale requests fail. Late scheduler calls use the actual UTC clock, not backdated timestamps. There is no automatic scheduler in this package.
- A fixed **five-minute readiness window from match creation** is an unapproved local review default. At the exact deadline new consent is refused; explicit `AdvanceAsync(..., Cancelled)` cancels expired full Waiting matches. After Warmup begins, the consent deadline does not truncate warmup/countdown. Existing domain pre-start cancellation is terminal; no participant cancel/disconnect policy or funded-account cleanup policy is introduced. Suspended users block further pre-start progression; a trusted operator may cancel through the existing review seam. A waiting match is not automatically expired without a caller.
- Running establishes the domain trading-time predicate only. M13.7 must introduce durable admission fencing, account/session/actor authorization, M05/M08/M07 execution integration and cutoff coordination. No orders should be submitted using these review accounts. A persistent FK tying Arena accounts to M07 and production-grade writer fencing are still future work.

## Persistence

Adds `qd_arena.readiness_confirmations` (one consent per participant, composite FK to Arena participant), to the existing **fresh-schema review script** only. Schema version remains 1 to match prior ephemeral smoke stages. Do not apply this SQL to an existing schema. Match row lock + CAS serialize cooperating writers. The existing funding verification is extracted into a shared internal helper without changing M13.4 semantics. No real Keycloak provisioning. Existing raw repository mutation is a trusted test seam and can bypass this protocol; independent writers are explicitly unsupported.

## Validation

Run from repository root after installing:

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests\QuantDesk.UnitTests.csproj
& ".\scripts\test\Test-ArenaPersistence.ps1" -ConfirmStoppedWriters
```

Four additional unit tests cover readiness-window boundaries, UTC/regression, and phase/cancellation behavior. The new smoke suite uses real M13.5 pairing, deterministic time, independent service instances, equal isolated M07 funding, unauthorized/stale/duplicate consent, concurrency, exact deadline and cutoff, suspension, bot/incomplete fencing and injected late SQL rollback. It cleans only fixture-owner accounts/users; the parent runner removes its own ephemeral schema. If a process crashes, inspect fixtures manually. Requires existing P00/M07 migrations and a clean local test schema. Package was statically reviewed; .NET SDK, PostgreSQL and PowerShell were unavailable in the packaging environment, so execution on the target machine is required before committing.
