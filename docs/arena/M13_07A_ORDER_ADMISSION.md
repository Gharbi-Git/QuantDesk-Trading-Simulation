# M13.7a — PvP order admission (local review candidate)

Prerequisite: validated M13.6 activation. This package adds no API, scheduler, live DDL or exchange RPC. Do not expose or run outside the isolated local quantdesk_test review. All other writers must be stopped.

- Resolve the account from the authenticated internal user, match and session; require two funded ready human participants and two persisted consents, active owner, Arena USD account and explicitly reviewed instrument ID.
- Lock the match, owner status and M07 account in that order. New reservations must pass the Running interval [start, end), checked before and after the M07 write. The recorded trusted decision time is not a guarantee of commit or engine acceptance before the deadline.
- Factor existing M07 cash/share availability and account-version mutation into a shared locked helper. Persist the reservation and its admission record together in the same database transaction. No settled cash or portfolio changes. Exact order ID retry returns existing status; conflicting or unrelated reservations cannot be adopted. Cross-match unique collisions roll back.
- Initial allowlist is constructor-supplied, for trusted local tests only. No exchange instrument/tick registration or public risk policy is asserted. Only limit-order reservation semantics are implemented.
- New order admissions remain undispatched holds. No release/dispatch command is provided. Smoke fixtures are removed; do not use this as an operational order queue.
- M13.7b must add engine-enforced deadline/session fencing, durable dispatch identity and uncertain-outcome reconciliation, ordered settlement and terminal cancellation/drain. Existing development dispatchers are NOT safe public Arena admission boundaries; they can be bypassed by other trusted writers. Do not connect them until these checks are implemented.

Validation: run all unit tests (expected 35 if M13.6 adds four) and local Arena smoke tests with stopped writers. New coverage includes concurrent duplicate and distinct orders, insufficient shares/cash, session and participant isolation, late rollback and exact cutoff. Actual exchange fills not tested or implemented here.
