# M13.7c.3a — Maker-enabled execution boundary (review candidate)

This is an isolated transport/native slice, not a live financial trading feature.
Arena1 remains byte-compatible and binds two competitor accounts. Arena2 has
new magic `QD-JOURNAL-ARENA-2`, binds a third nonzero distinct canonical UUID
and exactly one printable ASCII instrument, and preserves the existing session,
epoch, [start,end) trusted clock, journal replay, exact command identity and
terminal seal checks. No existing journal is migrated or reopened with changed
scope. Never reuse an epoch across separate journal files.

The dedicated authenticated Arena RPC accepts `--create-secure-arena-liquidity`
and `--open-secure-arena-liquidity` with the maker account UUID and instrument
following the end-micros argument. No new authentication bypass or public
endpoint. Status returns format 2 and the exact maker ID/instrument; the client
checks these values and validates all orders, cancels and delivered fills.
Arena1 remains the default and requires empty maker fields. The trusted backend
certificate still authorizes the entire RPC service, not individual actors.
Use fresh isolated test journals and synthetic accounts ONLY; caller-supplied
maker IDs are not proof of database funding. No real reservation checks here.
Existing financial dispatcher, consumer and terminal services explicitly reject
maker-enabled scopes; cancellation and closure use those guarded services.

Native tests: existing 88 plus liquidity_scope and liquidity_invalid_scope.
The former executes two player purchases from a maker, resale to the maker,
wrong-owner cancellation rejection, wrong scope rejection, deadline fencing,
seal/restart and receipt replay. The latter checks invalid genesis parameters
and refusal to reinterpret old journals. Tests do not transfer actual M07 cash
or shares. Linux CTest 90/90 passed. Windows native, gRPC/mTLS, .NET and
PostgreSQL not executed here. The existing Test-ArenaTransport.ps1 now also
exercises Arena2 over TLS using a fresh isolated journal, including mismatch
and restart cases. Run both native and RPC regressions before committing.

Next: build database-backed maker admission, bind the immutable funded genesis
to the exchange, use M07 reservations and settlement with explicit system actor
checks, then extend cancellation and final reconciliation to all three accounts.
Only then implement automatic quote refresh. No live SQL or workers activated.
