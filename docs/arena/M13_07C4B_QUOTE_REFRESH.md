# M13.7c.4b — Recoverable market quote refresh (local review)

`ArenaQuoteRefreshCoordinator.RefreshAsync` is explicitly invoked by a trusted local test caller. Its per-match PostgreSQL advisory transaction lock serializes refresh callers, not ordinary dispatch, lifecycle or other writers. Stop competing writers and use an isolated authenticated journal. The repository still enforces local `quantdesk_test`. No worker, public endpoint, live migration or journal provisioning is enabled.

## Cycle

* Verify the funded maker identity, match, transport epoch, immutable policy, and tick. An initial empty journal or one containing its single matching book registration can be bound. Reconcile registration before planning.
* Recover prior submission receipts and cancellation receipts. A current-tick prepared submission may retry the original UUID; an older prepared submission with no receipt blocks progress, retaining its hold. Never blindly send a stale quote to resolve an ambiguous outcome.
* Drain journal records through the existing ordered consumer. Old never-prepared holds may release under match and account locks only if the reservation exactly matches the persisted plan, no intent exists, no fill exists, and there is no receipt. Never release prepared or uncertain holds via this path.
* Cancel old accepted resting quotes through persisted cancellation commands, then settle the journal. A rejected cancellation with an active hold blocks replacement. No player holds are cancelled by this refresh service.
* Plan from reconciled assets, reserve, prepare and submit each quote by its persisted UUID. Reconcile each decision. Retrying the same tick never replenishes a filled or released order. Skipped ticks are not replayed. Each new send checks the tick cutoff at the backend before RPC; the native engine enforces the match deadline, not individual quote tick cutoffs. A tick can change in-flight; atomic whole-ladder replacement is not provided.

## Limits and operational contract

A prepared quote with no durable receipt after its tick ends may require manual investigation and can block finalization; no automatic tombstone/abandon protocol exists. Current tick recovery can also be interrupted by expiry. Refresh is bounded by the existing local 2048 journal-command closure ceiling; this is not suitable for unconstrained high-frequency quote traffic, and callers must ensure sufficient capacity for cleanup. Direct trusted calls to the older dispatcher are not protected by this coordinator's tick cutoff. Other writer isolation, trusted synchronized clocks, provisioned book and transport, and production service identity remain prerequisites. The advisory lock does not fence a network-partitioned process. No market data broadcasting or hosted scheduling yet.

## Tests

The accumulated PostgreSQL harness adds independent journal-double scenarios for stale unprepared release, lost submit/cancel responses, same-tick retries, policy and refresh lock fencing, successive ladders, expiry/closure and conservation; also an absent stale prepared receipt that must block. These cases require local execution. No native source or C# unit test changes.
