# M13 — Full-width Arena workspace

Presentation-only follow-up to PvP Stabilization. Keep the existing native executable and database/journal state. Install with the frontend stopped, from the repository root. The existing Arena screen transitions, server deadlines, matchmaking, authentication, order admission, reconciliation and result APIs are unchanged.

- Open tutorial with a navigation rail and rule content, no centered card; acknowledgement is unchanged. The tutorial's chart motif is decorative, not market data.
- Full-width PvP selection and dedicated search, room and countdown stages. The normal QuantDesk navigation stays visible.
- Desktop trading desk: metric strip, reference history chart, native book, order ticket and ledgers. On narrower containers the layout reflows; tables may scroll internally. The chart continues to represent observed reference prices rather than executed trades. Quotes display up to four decimal places without altering stored order values.
- Results use a scoreline, metric strip and settled equity trajectory. No change to winner or risk calculations.

No migration, dependency change, backend restart or native rebuild required. Run `npm run build` and `npm test` from `apps/web` (32 tests expected), then `npm run dev`. Use two independent signed-in Player sessions, verify each existing action, resize the windows, and reopen How to play. The installer verifies exact prior versions of modified files and relevant frontend prerequisites, and rolls back on installation failure. Do not overwrite unrelated local changes.

Validation in the build environment: strict TypeScript Arena check with temporary React declarations, 31 existing Arena test bodies via Node assertions, and static Chromium fixture renders at 1600/1280/900/640/390px for seven screens with no document or Arena horizontal overflow. These are not live React/SignalR/native or installed Vitest tests. No financial code was changed. Full Windows frontend build and browser interaction still require validation.

Future D1 integration: this patch does not change the market source. A future historical or live D1 feed must normalize prices, timestamps, instrument identities and replay scheduling and ensure both players share an identical authoritative reference stream. The rendering and trading contracts need not change if that adapter preserves the current API semantics.
