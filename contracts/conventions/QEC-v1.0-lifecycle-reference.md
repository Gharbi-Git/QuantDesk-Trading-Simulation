# QEC v1.0 — Lifecycle and concurrency reference (3.8B)

Draft until 3.9. Test-only executable oracle for the serializable coordinator behavior described by the lifecycle, output, security, and worker-contract specifications. It adds no runtime dependency and modifies no prior schemas or fixtures.

## Run

With the existing QEC development virtual environment, run from the repository root:

```powershell
$python = "$env:LOCALAPPDATA\QuantDesk\qec-contract-tests\Scripts\python.exe"
& $python -B tests/contracts/validate_qec.py
& $python -B tests/contracts/test_qec_semantics.py
& $python -B tests/contracts/test_qec_lifecycle.py
```

Expected baseline: 23 schemas, 175 structural fixture checks, 92 semantic checks, 67 lifecycle tests; 334 checks in total. `unittest` reports `Ran 67 tests` and `OK`. Each invocation must exit zero. The test suite validates the wire fixtures it uses with the existing offline JSON Schema registry; the coordinator's internal tuples, dataclasses, clock, and receipts are test representations, not new wire schemas.

## Reference model

- `Coordinator` serializes operations in memory with an RLock. Tests compare interleavings of atomic operations, including concurrent submissions, claims and cancellations. This is an oracle for future transactions, not evidence of PostgreSQL transaction correctness.
- Owner-scoped submission keys bind the immutable intent and resolved specification. Rejected admission does not reserve a key. A fresh key is a fresh execution. Returned records are copies; input snapshots are deep-copied.
- Admission checks SCRIPT and base capabilities, project/revision/file binding, two queued jobs per owner. Claims verify registered worker capability subset, global slot availability and one active/quarantined job per owner. Claim retries never steal another job. Claim replay after launch, stop or fencing rejects rather than grants launch again. Real resource reservation across heterogeneous workers remains a runtime concern.
- Public state revision and event sequence are independent. Reports are bound to authenticated sender (simulated identity), attempt, fence, sequence and report ID. Identical accepted report replay returns the original disposition, including after terminal/fencing. New stale reports reject; conflicting IDs and gaps do not commit report effects. A report is applied on a private record copy and published only on acceptance. Trusted timer transitions may occur independently of rejected requests.
- First accepted stop wins. Stop acknowledgment never proves termination. A launch racing cancellation may be observed without returning to RUNNING. Process exit alone does not prove descendant termination. Verified cleanup is required before terminal acceptance. A contradictory terminal proposal rejects; cancellation can win during finalization and a terminal commit cannot be rewritten.
- The injected monotonic model clock uses milliseconds; default deadlines are proposed 3.6 policy (120 s queue, 60 s preparation, per-spec running budget, 30 s cleanup/finalization, 15 s lease). On entry to STOPPING, the model starts a bounded cleanup window if no finalization deadline exists. It does not extend an existing finalization deadline. Run-authority renewals are capped by applicable stage and absolute deadlines. If a stage deadline and lease expiry coincide, latch deadline then fence. If lease expired earlier, preserve uncertainty rather than invent a subsequent timeout. Lease-only renewals do not change public revision.
- RECONCILING retains capacity and fences the attempt. Independent recovery evidence must identify the original attempt and fence and be verified before release. No automatic redispatch. The conservative reference subset does not stage a durable pre-fence success candidate; recovery therefore yields FAILED unless a latched stop determines CANCELLED/TIMED_OUT/FAILED. The documented conditional recovery-success branch must be implemented/tested separately if supported.
- Output is data, not a command. Combined captured text budget is checked; detailed output persistence/streaming is not modeled. Terminal proposals invoke the 3.8A semantic validator against immutable inputs.

## Traceability and limitations

| Requirement | Tests | Boundary |
|---|---|---|
| QEC-L01–L04, R01/R02 | 01–14, 35–38, 60, 67 | In-memory admission, identity, claim and immutable snapshot binding; not crash-atomic persistence |
| QEC-L05–L12, R04/R05 | 15–30, 54, 57, 65 | State, stop and terminal arbitration; evidence is abstract |
| QEC-L13, L15/L19/L23 | 31–38, 46, 55–56, 61–64 | Simulated time, renewal/fencing; no real local watchdog |
| QEC-L16–L18, L20 | 39–45, 51–53, 58 | Report identity, ordering, deduplication and event invariants |
| QEC-L22 | 13, 18–19, 43, 47 | Simulated identity checks; no authentication middleware |
| QEC-L15/L24 | 37–38, 46–50, 54, 59, 66 | Recovery fencing and capacity; no real crash or restart |
| QEC-L14/L24, R07 | Deferred runtime integration | Actual force termination, containment, host watchdog and durable launch marker |
| QEC-L21 | 3.8A replay checks; Phase 9 integration | Model sequences only, not reconnect transport or retention |

The 67 tests use real schema fixtures for submission/specification, worker reports and recovery evidence; claim/renewal and receipt projections are simplified model operations, not complete serialized request/response traces. Fixture UTC timestamps are validated structurally and in terminal semantics but are not synchronized to the injected model clock; the model uses observation receipt time as the start proxy. Production must use trusted supervisor monotonic evidence and server clock rules for delayed messages. `verified=True` is a test stand-in for independent trusted evidence resolution, never an accepted client/worker wire field. No actual evidence references, hashes, staged bytes or cleanup are verified here. Reconciliation escalation, retained success-candidate recovery, global multi-resource scheduling, durable report receipt data, HTTP ingress, control traffic rate limits, event retention, transactional outbox, real auth, process launch and termination are deferred. Test locking is not a distributed lock or database proof. Cross-language compatibility and final audit are next (3.8C/D). No application or sandbox is modified.
