# M13.9b.1 — local readiness boundary and atomic liquidity funding

Requires M13.9a and its warning fix. Development + loopback quantdesk_test only.
`ArenaLocal:Enabled` and `ArenaLocal:ReadinessEnabled` must both be true to expose readiness routes; both remain off by default. No automatic schema creation. Do not enable for ordinary users yet; there is no lifecycle worker or fair synchronized start in this patch.

- GET /api/arena/matches/{matchId}/readiness: caller-scoped view, confirmed flags, exact version string, deadline.
- POST /api/arena/matches/{matchId}/ready: `{"expectedVersion":"1"}` (use current version), existing PLAYER authorization and CSRF. Never accepts a caller-supplied owner or capital. Stale new consent returns 409; existing consent retry uses persisted state.
- First consent creates no accounts. The second locks the match, creates or verifies the maker in the same transaction as both player accounts, consents and warmup. Failure rolls everything back. The trusted legacy service can still omit a liquidity policy; HTTP composition always sets it.
- Provisional maker: AAPL, $100,000 cash, 500 shares at $100. Personal balances untouched. Maker not a competitor.
- Warmup is not trading. There is no endpoint to advance lifecycle or start orders. The five-minute readiness expiry policy remains, but automatic cancellation/expiry sweep, permanent schema deployment, fair exchange startup and lifecycle worker are future changes. Keep the feature disabled outside isolated tests.

Validation: clean build with `-warnaserror`, run ArenaLobbyHttpTests (10 cases), existing authorization regression, unit tests (54), and the accumulated PostgreSQL smoke suite with competing writers stopped. The activation smoke now verifies atomic maker creation and rollback using real PostgreSQL. HTTP tests use a fake backend; no native exchange or actual browser test here.
