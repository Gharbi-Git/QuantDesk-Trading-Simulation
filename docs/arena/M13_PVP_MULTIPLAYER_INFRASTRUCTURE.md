# M13 PvP-A — bounded multiplayer infrastructure

## Deployment boundary
Development shared `quantdesk` database, one API host, maximum three active PvP matches (Warmup, Countdown, Running, Finalizing). The existing native executable, journal format, accounting and winner calculation are unchanged. This is not a production multi-host orchestrator. Each attempt has separate TLS, scoped endpoint and match/epoch journal. Database advisory lock serializes capacity admission; the existing per-match session lease fences supervisors. Duplicate start returns the original funded match before checking capacity. Failed attempts retry after five seconds without clearing financial holds or replacing journals. Failed matches consume capacity until resolved. No hard OS CPU/memory quotas. Stop the existing API and preserve a consistent database/native-journal backup before upgrading. No downgrade with active private rooms: old code does not honor the new private-ticket exclusion.

## Lobby
Public matching and private rooms share one queue transaction lock. A private host uses a random UUID request ID as a single-use invitation code; share it only with the intended opponent. Both host and guest must be active and free of unfinished matches. Guest redemption and creation of both participants/tickets commit together; request retry is bound to original owner, rules and code. Private tickets never enter public matchmaking. No invitation changes the official fixed $10k/5-minute PvP rules. A completed match can host a new private rematch; the other player must voluntarily enter the code. No automatic challenge or forced rematch. Use one browser profile per player.

`POST /api/arena/private-rooms` accepts `{requestId,rulesVersion,code}` (null code creates a host). PlayerOnly + CSRF + owner checks. The API returns 404 with `private_room_unavailable` for a rejected invite, 409 on other state conflicts. Do not clear an ambiguous mutation or change its ID. Rules advertise privateRoomsEnabled, maxActiveMatches, searchTimeoutSeconds and roomTimeoutSeconds. The private-room extension is additive and marked, applied by existing shared schema initialization. No base schema hash changes. Old private code must not be exposed in public logs or URLs.

A background maintenance pass expires waiting searches after ten minutes and unfunded paired rooms after five minutes under queue + match locks, skipping locked rows. Funded/confirmed/prepared matches are never swept. Polling observes expiry; room and completion SignalR invalidations supplement polling. Transient read errors retry with capped backoff without discarding the saved request or last snapshot; authorization and unsupported responses fail closed. Inactivity during a funded match is not a forfeit. Exit/rejoin retains open orders, as before.

## Validation
Run warning-as-error backend build, targeted HTTP suite (31 expected from Product Experience), full unit suite, isolated PostgreSQL smoke (`Test-ArenaPersistence.ps1 -ConfirmStoppedWriters`), frontend `npm run build` and `npm test` (47 expected). No native source changes, but run the existing native build/transport suite for release. Smoke additions cover two independent rooms racing for the third capacity slot, duplicate start at capacity, funded expiry fencing, private/public separation, competing invite redemption and timeout. These are database tests, not three real native processes.

Manual acceptance: six distinct accounts in separate browser profiles, start three matches; check distinct match/session/account/journal IDs and independently moving charts/order books; a seventh/eighth player can pair but start gets capacity 409 without funding; finish one match then start fourth. Submit BUY/SELL/cancel in each, verify isolation, restart API during two matches (retain journals), reconnect each player and confirm results/settlements. Test private invitation with a third party attempting reuse, host cancel, expiry, reconnect and rematch invite. Verify personal portfolios unchanged. Test automatic expiry after 5/10 minutes. Check no certificate or journal is committed. Run under normal Development configuration, not test DB. Do not use real-money trading.

## Deferred release requirements
Forfeit needs an explicit native early-close fence and a versioned result policy, not a frontend override. AFK must be distinguished from passive trading and disconnect; no automatic funded-match cancellation. Configurable rules require reviewed policy IDs and journal budgets. Public avatar consent, full career pagination, advanced orders/analytics, load/security testing, hard resource quotas, multi-host deployment and Google account-linking validation remain open. D1 adapter depends on its data contract.

## Roadmap
- M13 PvP-A: bounded concurrency, private rooms, recovery, lifecycle reliability; then safe forfeit, resource/load validation and remaining multiplayer controls.
- M13 PvP-B: professional trading controls and additional order types.
- M13 PvP-C: quantitative analytics, audited replay, provider abstraction and unpredictable seeds.
- M13 PvP-D: competitive progression, public profile permissions, complete career data and ranking fairness.
- M13 PvP-E: native and browser end-to-end validation, identity, tests, security, push/merge.
- M14: teacher robot vs player (post-match coaching, no future-price access).
- M15: robot vs robot (strategy comparison).
- M16: community trading studios, immutable versioned rules, isolated matches and separate community ratings.
- M17: restricted mathematical expression studio, no arbitrary user Python/C++ or general-purpose scripts. Typed allowlisted variables/functions, bounded AST size/depth, numeric validation, cost/CPU/memory/time budgets, no filesystem/network/import/eval/secrets, deterministic replay and sandboxed execution. Trusted exchange and ledger remain platform-controlled.
- M18: community ecosystem and model libraries.
