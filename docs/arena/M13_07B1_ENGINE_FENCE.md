# M13.7b.1 — Arena journal and native execution fence

Review candidate for the existing M13.7a admission implementation. This is a native C++ component only, not an operational Arena dispatcher. Do not open Arena orders to existing V1/V2 RPC or the personal-trading worker. No database schema, API, transport, or settlement changes.

## Contract

- `DurableExchange` has an opt-in constructor accepting `ArenaJournalScope`: one session UUID, two distinct account UUIDs, and an immutable UTC interval in integer Unix microseconds. Its default clock is system UTC; an injected clock is solely a trusted local test seam. Scope must come from authenticated, persisted Arena state in future integration, not a client.
- The separate `QD-JOURNAL-ARENA-1` header binds the epoch and exact scope under the existing exclusive journal lock. Reopening with changed scope or the ordinary V1–V4 constructors fails. Existing journal formats and framing are unchanged; Arena reuses V4 record framing but is **not** V4 transport-compatible. Never rename or edit a header or reuse an epoch across journals.
- New registration, submission and cancellation commands must target that session; order/cancel account must be one of the two accounts. Scope mismatch throws without a receipt or financial effects; it is not a confirmed order rejection. Instruments still require explicit trusted book registration. Instrument catalogue and caller authentication belong to the future adapter/dispatcher.
- New valid, in-scope submissions before start or at/after end produce an ordered durable `DomainRejected` decision with no fill or book mutation. Accepted submissions use the same single sampled timestamp as their recorded fills, so replay checks the original interval rather than the current clock. This is the serialized **decision time**, not a guarantee of wall-clock completion or fsync before the deadline. The timestamp must be sampled on the engine host; do not use client time or an RPC deadline as authorization.
- Exact retries return their historical decisions even after expiry; changed payload under an existing command ID fails. Cancellation of owned resting orders is still permitted after expiry. Existing replay, CRC, write-failure poisoning and exclusive lock remain in effect. New commands with invalid timestamps or time earlier than the last committed timestamp are refused without new records; receipt lookup and exact historical retry do not sample time.
- Clock limitation: trusted synchronized UTC is required; a rollback that remains later than the last journal record is not detectable from this journal alone. Future deployment must enforce clock health, use a conservative mapping from .NET ticks to integer microseconds, and define how to stop on suspension/cancellation; this constructor does not receive dynamic match-state updates. No automatic drain, reservation release or settlement is implemented. Raw journal files are trusted local storage, not authenticated against malicious editing.

## Validation

From `engines/` on Windows using the existing VS 2026 CMake preset:

```powershell
cmake --preset windows-x64 -DBUILD_TESTING=ON
cmake --build --preset windows-x64-debug
ctest --test-dir out/build/windows-x64 -C Debug --output-on-failure
```

Expected 77 tests for the saved baseline plus this patch (73 prior, 4 new). The native Linux GNU 14.2 Release build and all 77 CTest cases passed during packaging. The existing V4 outcomes adapter test executable was also compiled and run directly against the rebuilt domain library and passed. Windows/MSVC, gRPC, .NET and PostgreSQL were not run here. M13.6 and M13.7a user-side results remain unconfirmed.

## Follow-on integration gates

1. Dedicated authenticated Arena transport, explicit scope/status handshake and capacity/headroom; prevent routing these accounts/sessions through unfenced paths.
2. Durable reservation-to-command intent, journal epoch binding, exact receipt lookup/retry and ordered financial settlement with no speculative release on unknown outcomes.
3. Stop/cancellation/suspension fencing and explicit terminal cancellation/drain of all remaining orders, reconciliation of all reservations and settlement cursor before scoring.

Only after these gates and end-to-end regression should PvP execution become externally accessible.
