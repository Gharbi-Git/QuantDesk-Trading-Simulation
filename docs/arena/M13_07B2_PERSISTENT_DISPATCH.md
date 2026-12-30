# M13.7b.2 — persistent Arena dispatch (second review slice)

Local quantdesk_test only. This is an explicit trusted backend coordinator, not an API or background worker. Use the M13.7b.2 authenticated Arena transport, unique isolated test journal and reviewed pre-registered books. Do not run independent trading or settlement writers. No live migration or production enablement.

- `ArenaOrderDispatcher.ScopeFor` derives session and slot-ordered accounts from the funded match. The native interval is conservatively narrowed: round start up and end down to whole Unix microseconds. Reject an empty or unrepresentable interval. Never reuse journal epochs or order UUIDs as registration/cancellation command IDs.
- `PrepareAsync(matchId, orderId)` loads the admitted M07 reservation from PostgreSQL under the match row lock, derives the exact wire payload, checks active identities, funded membership, both confirmations, full active hold and deadline, and commits an immutable intent. One journal epoch per match and one match per epoch. No RPC in preparation. An existing intent can be compared without new effects. A raw reservation with no Arena admission is not dispatchable.
- `DispatchAsync` reloads and validates the same payload and scope. Match and intent locks serialize concurrent attempts. It retrieves the existing receipt first; only if none exists and the original hold and current identities/window are valid does it send the identical order using the order UUID as command UUID. Receipt is checked against its journal delivery record before persisting the complete protobuf decision and unique sequence. Stored receipts must remain identical on retry.
- RPC failure or uncertain DB commit retains the durable intent and hold. Never interpret a missing receipt, expired match or RPC timeout as rejection. Historical receipt recovery is allowed after the cutoff and in Finalizing; fresh sends are not. Accepted and rejected receipts are both recorded, never settled by this component.
- The coordinator uses the existing trusted settlement assembly to access internal repository/account lock helpers on the same Npgsql transaction. It locks both identities during a new submission; a timed-out in-flight RPC may nevertheless complete later, so this is not a distributed revocation fence. The native deadline is authoritative. No instant suspension/cancellation of already in-flight commands is promised.
- Explicit lock-held RPCs trade throughput for review simplicity. Use bounded ArenaExchangeClient timeouts and no independent writers. No durable scheduler, automatic book/journal provisioning, startup recovery scan, cancellation/drain, release or scoring included. All new public integration remains disabled. The transport interface is trusted; the production-shaped implementation is ArenaExchangeClient, not the journal double.

## Validation

Run the existing M13.7b.2 Windows native and mTLS tests, plus:

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests\QuantDesk.UnitTests.csproj
& '.\scripts\test\Test-ArenaPersistence.ps1' -ConfirmStoppedWriters
```

The new persistence test uses a deterministic in-memory journal double to isolate PostgreSQL transaction/retry behavior. It checks admission provenance, immutable scope and epoch binding, no send during preparation, concurrent retries after a lost response, durable rejection, delivery mismatch, suspended identity, expiry, historical retrieval and retained financial holds. It does not prove actual network/engine integration. The existing mTLS transport smoke covers synthetic exchange operations separately; full real DB-to-RPC dispatch and settlement tests remain required before exposure. Neither .NET nor PostgreSQL was available in the packaging environment, so compilation and smoke results are unverified. The schema is for fresh test-only creation. No production DB changes.
