# M13.9a — Authenticated local Arena lobby API

This review candidate adds HTTP routes only when `ArenaLocal:Enabled=true`, in Development, with the API connection string restricted to loopback `quantdesk_test`. Both existing development and operational exchange features must be disabled. No schema is created automatically; no migration, funding, readiness, worker, or trading is invoked. Disable this feature outside isolated local review. Do not run schema-dropping smoke tests against an installed review schema.

The server owns the single provisional ruleset `arena-pvp-local-v1`: USD 10,000 new virtual capital per participant, 5 seconds warmup, 5 seconds countdown, 5 minutes trading. These are review defaults, not live trading or finalized competition settings. A queue request does not fund or start a match. Matchmaking may produce a Waiting match that requires trusted operator handling; no matched-ticket cancellation or automatic expiry worker is exposed yet. Use a disposable local database review session, not genuine users.

## Routes

All routes require existing PlayerOnly cookie authorization and a nonempty `quantdesk_user_id` claim. POST routes require the existing `X-CSRF-TOKEN` token from `/api/auth/csrf` and its cookie. Never accept user/account IDs, timing, funding or exchange credentials from a browser to authorize an action.

| Method | Path | Behavior |
| --- | --- | --- |
| GET | /api/arena/rules | Server configuration, tradingEnabled=false |
| POST | /api/arena/queue | Body `{ "requestId": "<UUID>", "rulesVersion": "arena-pvp-local-v1" }`; enqueue idempotently, attempt one FIFO pairing, return only caller's ticket |
| GET | /api/arena/queue/{requestId} | Owner-scoped ticket polling |
| POST | /api/arena/queue/{requestId}/cancel | Owner-scoped cancellation of a waiting ticket |
| GET | /api/arena/matches/{matchId} | Participant-only PvP status and own account ID if assigned |
| GET | /api/arena/matches/{matchId}/result | Completed participant's score, own equity series and risk metrics, opponent final equity and return |
| GET | /api/arena/history | Own completed history; optional `limit` 1–50, paired `afterTicks` and `afterMatchId` cursor |

All responses use explicit projections. No opponent user/account ID, maker account, journal identity, raw command receipts or session ID are returned. Return fractions, drawdown and volatility are ratios, not percentages. Sharpe is per-period, nonannualized. History cursor ticks and match version are decimal strings to avoid JavaScript precision loss; timestamps are ISO UTC. The browser must retain the stable request UUID and retry it after network errors, not create a new ticket. Pairing is a separate transaction from enqueue; POST retry or a later entrant can attempt pairing again. GET polling never mutates state. A successful result indicates persisted completed history only; no exchange connection required.

401 unauthenticated, 403 wrong role, 404 missing/foreign resource or incomplete result, 400 invalid input/CSRF, 409 queue conflict, 503 missing Arena schema or transient database connectivity. Unexpected database/consistency failures fail closed via existing API error handler. No SQL diagnostics are returned by these handlers. The rules route does not prove database readiness.

## Validation

Run `dotnet test apps/api/tests/QuantDesk.IntegrationTests/QuantDesk.IntegrationTests.csproj --filter FullyQualifiedName~ArenaLobbyHttpTests`. The HTTP contract tests use the existing fake authentication handler and an in-memory backend; they do not exercise real Keycloak or PostgreSQL over HTTP. Run the accumulated unit and PostgreSQL smoke suite with feature/API stopped and no Arena schema. Real authenticated database-backed HTTP testing, explicit review schema provisioning, operator recovery, fair start, readiness, native journal process management, order endpoints and React UI remain later tasks. No existing schema or native files change.
