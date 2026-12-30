# QuantDesk Execution Contract (QEC) v1.0 — Execution lifecycle and cancellation

**Checkpoint:** 3.4 · **Status:** Draft for shared review; not a frozen wire contract  
**Date:** 2026-11-30 · **Implementation lead:** Developer 1 (M03/M05)  
**Prerequisites:** `QEC-v1.0-architecture.md`, `QEC-v1.0-execution-modes.md`, `QEC-v1.0-execution-request.md`

## 1. Scope and invariants

QEC describes finite batch research executions, initially SCRIPT only. The ASP.NET Core application owns authoritative persisted execution state; the Rust Strategy Runner is a trusted, authenticated supervisor of isolated, untrusted CPython. The runner has no direct PostgreSQL access. No execution confers trading, accounting or Arena authority. The admitted specification from 3.3 is immutable, including source, environment, parameters, datasets and resolved resources. A fresh intentional Run is a new execution, even if the same inputs are selected.

One execution has one durable identity, at most one authorized active attempt and at most one authoritative terminal outcome. Transport is allowed to retry deliveries; exactly-once physical process execution is not promised. In the MVP no automatic redispatch is permitted after a claim has committed. A worker losing its authority must stop its sandbox, not continue offline. Lack of a heartbeat alone is not proof of process termination. No terminal status that implies stopped execution is published while the sandbox may still execute. Resource release, cleanup and termination evidence must be independently verifiable through the trusted supervision boundary. All proposed additional fields and states refine the preliminary 3.1/3.3 design; align the final schemas in 3.7.

## 2. State model

| State | Meaning | Authority |
| --- | --- | --- |
| SUBMITTED | Request received, before admission; transient | API |
| VALIDATING | Authentication, authorization, validation and resolution; transient | API |
| QUEUED | Durable admission committed, no attempt claimed | API |
| PREPARING | Authorized attempt claimed; verify inputs and prepare isolated runtime | API, based on claim and trusted worker reports |
| RUNNING | Supervisor confirmed entry-point launch | API, based on trusted worker report |
| STOPPING | Stop intent latched; further launch prohibited; termination in progress | API and supervisor |
| FINALIZING | No further user execution permitted; collect bounded outputs, verify termination and clean resources | API, based on trusted worker evidence |
| RECONCILING | Worker authority/process/cleanup state uncertain; original attempt fenced | API and trusted recovery authority |
| SUCCEEDED | Clean exit with required finalization complete and no accepted stop | API |
| FAILED | Failure resolved, no remaining executable sandbox, cleanup confirmed | API |
| CANCELLED | User cancellation latched and safe termination/finalization confirmed | API |
| TIMED_OUT | Deadline stop latched and safe termination/finalization confirmed | API |

SUBMITTED and VALIDATING are conceptual request-processing stages, not durable public execution states in initial scope. Rejected admission has no execution ID/history entry; security/audit logging is separate. Public state begins at QUEUED. Terminal states are immutable; subsequent events cannot alter the accepted outcome. STOPPING, FINALIZING, RECONCILING are refinements of 3.1. Public state can expose stop reason and uncertainty, but not lease credentials or internal storage identifiers.

### Allowed durable transitions

| From | To | Condition |
| --- | --- | --- |
| QUEUED | PREPARING | Atomic successful claim by a compatible worker; no cancellation/expiry |
| QUEUED | CANCELLED | Authorized cancellation wins before claim; no sandbox exists |
| QUEUED | TIMED_OUT | Queue deadline expires before claim; no sandbox exists |
| QUEUED | FAILED | Non-recoverable admission/dispatch invalidation before claim; no sandbox exists |
| PREPARING | RUNNING | Trusted supervisor confirms launch under valid authorization and deadlines |
| PREPARING, RUNNING | STOPPING | Stop intent latched (cancel, deadline, enforced limit, policy or infrastructure failure) |
| PREPARING, RUNNING | FINALIZING | Preparation failure or process exit observed; no further launch; verify and clean |
| FINALIZING | STOPPING | Cancellation/deadline/failure stop wins before terminal acceptance; terminate any remaining descendants; no new launch |
| PREPARING, RUNNING, STOPPING, FINALIZING | RECONCILING | Authority lost, worker unreachable, uncertain termination or cleanup |
| STOPPING | FINALIZING | Termination verified, or no launch proven; finalize under latched reason |
| RECONCILING | SUCCEEDED, FAILED, CANCELLED, TIMED_OUT | Trusted recovery proves safe termination/cleanup and authoritative outcome; no re-dispatch; success only if complete verifiable outcome was durably accepted for finalization before fencing and no stop won |
| FINALIZING | SUCCEEDED, FAILED, CANCELLED, TIMED_OUT | Atomic terminal acceptance after trusted evidence and bounded output policy |

All other transitions forbidden, including a terminal-to-any-state transition, QUEUED-to-RUNNING, and requeue after claim. A same-state idempotent acknowledgment is not a transition. A launch racing with STOPPING must be reported as observed supervisor evidence, not a transition back to RUNNING; supervisor must terminate immediately. FINALIZING must not be treated as proof that all descendants exited; terminal acceptance requires the evidence described below. If cleanup cannot be confirmed, RECONCILING remains nonterminal and operations must escalate, rather than fabricate a final status. No restart from RECONCILING.

## 3. Admission, durable queue and idempotency

3.3 defines the submission `Idempotency-Key`, owner/operation scope, normalized intent and replay semantics. For an accepted intent, atomically persist execution, immutable specification/snapshot binding, key mapping and queue eligibility. MVP can use the durable execution record itself as a queue (indexed QUEUED state), avoiding an independent broker transaction; later broker use needs transactional outbox or equivalent. No queue item is visible before admission commits. Concurrent duplicate submissions cannot create two records. Replaying an accepted key returns the original execution subject to current read authorization, even after terminal status. Different intent with same key conflicts. Rejected pre-admission requests do not reserve a durable accepted key; retry validates again. Retention must preserve idempotency through the documented retry window; after expiry, clients must not assume replay safety. Exact retention in 3.6.

A claim is a transactional conditional change of QUEUED to PREPARING, assigns attemptId and fencing generation, verifies eligibility, quota, capability, deadline and worker identity, and records dispatch. API validates owner access on submission/read/cancel, and service identity/attempt authorization on claim/renew/report. A queued cancellation and claim serialize on the same durable record. Do not launch on a stale polling result. No duplicate claim by another worker even if a claim response is lost. Duplicate claim operation retry can return the same still-authorized attempt to the same authenticated worker; a new claim cannot steal it. Worker persists local launch identity before launch; duplicate dispatch must never start a second process. If worker restarts without trustworthy local supervisor state it must reconcile, not launch again.

## 4. Authorized job extension and lease

Extend the 3.3 `ResearchExecutionJob` with `workerId`, `fenceGeneration`, `leaseExpiresAt`, `preparationDeadlineAt` and `executionDeadlineAt`. The last is an absolute attempt safety ceiling, not the running-time budget. The latter is `specification.resources.limits.wallTimeMs` and begins at actual process launch. Queue deadline belongs to the record; finalization deadline is assigned when finalizing. A generation is a positive safe JSON integer, monotonically increased when authorization is issued or revoked; attemptId and worker identity are opaque identifiers. They are not bearer credentials. Authenticated service binding and fenced conditional writes are mandatory. Lease renewals can extend expiry only within active attempt and configured absolute deadlines; a fenced attempt cannot renew. Job fields and deadlines are server assigned, not user-selectable.

Illustrative fragment extending 3.3 job (not a standalone job or production timeout recommendation):

```json
{
  "workerId": "worker-linux-001",
  "fenceGeneration": 1,
  "leaseExpiresAt": "2026-11-30T17:00:15Z",
  "preparationDeadlineAt": "2026-11-30T17:01:00Z",
  "executionDeadlineAt": "2026-11-30T17:05:00Z"
}
```

Renewal uses authenticated worker + executionId + attemptId + fenceGeneration and returns current authority, lease expiry and any stop directive. Claim and renewal never permit launch when stop is latched. Server checks expiry against server clock; runner derives conservative local monotonic stop deadline from lease duration/round-trip margin, never extends authority merely because local clock differs. If no authenticated renewal arrives by local safe expiry, prevent launch or terminate entire sandbox. Require an independent host/sandbox watchdog or equivalent enforcement surviving runner crash before production execution. Exact heartbeat, lease period, network safety margin and clock-skew policy in 3.6/6/8. A lease is coordination, not isolation; expiry does not guarantee a process is dead.

Expired/revoked attempt is fenced atomically, moves to RECONCILING and retains its original immutable specification and attempt history. Any normal stale worker mutation, completion or artifact publication is rejected. A separately authorized recovery path may record verified termination/cleanup evidence for that old attempt without restoring its execution authority. If original worker is unreachable, inspect/control the sandbox through trusted host supervision. Until verified, keep capacity accounted for or quarantine the affected worker; alert operator after a bounded reconciliation interval. Never release uncertain sandbox capacity for reuse just because a timer expired. No automatic retry after claim in MVP, even for preparation failure; user may submit a new execution subject to policy/capacity, but no replacement attempt on uncertain job.

## 5. Deadline and resource semantics

| Deadline | Begins | On expiry |
| --- | --- | --- |
| Queue | Admission | TIMED_OUT if no claim; atomic with claim |
| Preparation | Claim | Latch deadline stop, prohibit launch, terminate any sandbox |
| Running wall time | Actual CPython launch, local monotonic measurement | Supervisor terminates whole sandbox; report deadline stop |
| Absolute execution ceiling | Claim | Independent cap on preparation/running; no launch or renewal beyond ceiling; begin termination/recovery |
| Finalization | Enter FINALIZING | Bound collection and cleanup; if uncertain, reconcile; if cleanup verified, finalize failure/timeout according to latched reason |
| Lease | Claim/renewal | Fence; stop locally; RECONCILING until evidence |

Deadline timers must not depend on browser connectivity. Wall time includes sleep and blocked I/O; CPU quotas are distinct. Report server UTC timestamps and supervisor monotonic durations with explicit units; never compute enforced wall time solely by subtracting client clocks. Actual limit enforcement belongs to supervisor and sandbox runtime. A process that exits cleanly before its running deadline can finish bounded artifact collection after that running deadline, subject to finalization deadline. The absolute execution ceiling is for user execution, not a license to skip cleanup. Expiry alone is not a terminal status for a claimed execution. CPU/memory/process/storage limit failure classification is 3.6; truncating allowed output is not necessarily a failure. Deadline durations and cleanup grace are policy, not contract constants.

## 6. Cancellation and stop-intent arbitration

Stop is an authorized asynchronous operation for a specific execution ID. It does not delete project, run configuration, execution history or artifacts, and closing the IDE does not implicitly cancel. Repeated cancellation requests return current state, without changing the original accepted stop reason or timestamp. For queued work, cancel atomically if still unclaimed. For a claimed execution, persist an immutable first stop directive (reason, server time, state revision) and mark STOPPING unless already RECONCILING. Deliver via authenticated worker control/renewal; bounded polling is sufficient initially. Worker acknowledges receipt separately from termination confirmation. Do not allow new launch after a latched stop; if it races with local launch, immediately stop the whole isolation unit. Stop all descendants and subprocesses; a Python signal handler cannot veto termination. Graceful termination if safe, bounded grace followed by forced termination of the entire sandbox/cgroup or equivalent; verify no surviving process and revoke data access. Cleanup and output collection must be bounded; do not collect from uncontrolled paths.

Proposed stop reasons: `USER_CANCELLED`, `DEADLINE_EXCEEDED`, `RESOURCE_LIMIT`, `POLICY_REVOKED`, `INFRASTRUCTURE_FAILURE`. API atomically latches the first valid directive or trusted stop report, unless terminal acceptance already committed. A trusted supervisor may enforce an earlier local deadline without waiting for API acknowledgment; it reports reason and evidence, and success is never accepted when local deadline/limit evidence invalidates success. Concurrent user cancellation and worker terminal proposal serialize; cancellation accepted before terminal acceptance wins over a normal success (even if process already exited while outputs are finalizing). Terminal commit first means later cancellation returns existing outcome. When multiple stop causes occur, preserve first authoritative directive for classification and record additional causes as diagnostics; do not erase actual deadline/limit observations. If no directive and failure, FAILED; if no directive and valid successful finalization, SUCCEEDED. USER_CANCELLED maps CANCELLED, DEADLINE_EXCEEDED maps TIMED_OUT, other reasons map FAILED. An already latched user cancellation does not turn an unverified worker loss into completed cancellation; reconcile first. No untrusted timestamps determine race precedence. Error/result encoding is 3.5–3.6.

## 7. Events, state revisions and terminal acceptance

Each authoritative record mutation affecting public lifecycle increments `stateRevision` (positive safe integer; starts 1 at QUEUED). The API allocates a separate per-execution `eventSequence` for committed externally visible events, including logs and progress; event sequence is ordered, contiguous over persisted events and need not equal stateRevision. Lease-only renewals need not create public events or increment public stateRevision. Atomic state mutation and event persistence (or equivalent durable projection/outbox) prevent contradictory status. A worker report carries `reportId`, executionId, attemptId and fenceGeneration; report IDs are scoped to attempt, retried unchanged; same ID and same normalized payload returns original receipt, different payload conflicts. Supervisor observations requiring ordering carry a per-attempt sequence; out-of-order reports are rejected with expected sequence or buffered under a bounded policy, never blindly applied. Worker must retain/retry required reports or trigger reconciliation. Old attempt reports never regain authority by arrival order. 3.5 defines report/event framing and retention. Logs are not commands: user stdout cannot generate a state transition.

Terminal proposal must carry trusted exit/stop evidence (including no-launch when applicable), resource measurements, finalized output/result references, integrity metadata and verified sandbox termination/cleanup evidence. It is not accepted merely because Python wrote a result file. Artifacts stage in attempt-scoped storage; publish manifest only with authorized terminal acceptance, with bounded handling of partial outputs for failure/cancellation. Stale attempt uploads are inaccessible and cleaned under retention policy. The API validates active fence, state, latched directive, deadlines and proof of no remaining executable sandbox plus cleanup. It commits terminal state, completedAt, result pointer and final event atomically; retry of identical accepted proposal returns same receipt, even after terminal commit, subject to authenticated attempt binding. Contradictory proposals reject. Recovery terminal acceptance uses independent trusted evidence, never a stale worker's normal completion channel. If outputs cannot be verified, do not report success. Cleanup failures prevent terminal acceptance until safe reconciliation; result retention rules in 3.5–3.6. Persist enough audit detail to diagnose loss and cleanup without exposing secrets.

## 8. Public status projection and frontend behavior

Public status is a separate authorized projection: contractVersion, executionId, state, stateRevision, submittedAt, stateChangedAt, optional startedAt, completedAt only when terminal, optional stopReason/stopRequestedAt when applicable, and safe error/result references defined in 3.5–3.6. Never expose worker IDs, fences, service locators, credentials or other players' metadata. `startedAt` is supervisor-confirmed launch time, recorded with server validation; a job may never start. `completedAt` is API terminal acceptance time; not necessarily process exit time. Illustrative projection:

```json
{
  "contractVersion": "1.0",
  "executionId": "execution-001",
  "state": "STOPPING",
  "stateRevision": 4,
  "submittedAt": "2026-11-30T17:00:00Z",
  "stateChangedAt": "2026-11-30T17:00:12Z",
  "startedAt": "2026-11-30T17:00:03Z",
  "stopReason": "USER_CANCELLED",
  "stopRequestedAt": "2026-11-30T17:00:12Z"
}
```

Phase 9: Run submits one acknowledged workspace revision, disables duplicate accidental submissions while receipt pending, uses same idempotency key for transport retries; deliberate new Run uses fresh key. Stop available for authorized nonterminal executions without latched stop; show cancellation pending until final status. RECONCILING clearly indicates uncertain recovery; no fake completion. UI reconnect fetches latest authorized state and events after last seen eventSequence, discards stale revisions and resynchronizes when gaps/retention prevent replay. Polling is adequate first; SignalR later can carry notifications without becoming authoritative. No React modifications in 3.4. Exact REST routes, error codes, event shapes and UX concurrency controls deferred.

## 9. Planned acceptance scenarios (not executed)

| ID | Scenario | Expected result |
| --- | --- | --- |
| QEC-L01 | Invalid submission | No admitted execution or runnable queue entry |
| QEC-L02 | Admission crashes/retries | No orphan queue item; at most one accepted record per idempotency key |
| QEC-L03 | Two workers claim concurrently | Only one receives authorized attempt |
| QEC-L04 | Claim response lost/replayed | Same still-authorized attempt or rejection; no second launch |
| QEC-L05 | Normal execution | QUEUED → PREPARING → RUNNING → FINALIZING → SUCCEEDED |
| QEC-L06 | Preparation integrity failure | No Python launch; verified cleanup then FAILED |
| QEC-L07 | Cancel before claim | CANCELLED without launch |
| QEC-L08 | Claim versus cancel race | One atomic winner; if claimed, stop and verify termination |
| QEC-L09 | Cancel during preparation/launch | No further launch; terminate any racing process |
| QEC-L10 | Cancel running process with descendants | STOPPING until whole sandbox stopped and cleaned |
| QEC-L11 | Duplicate Stop | Original stop intent unchanged |
| QEC-L12 | Completion versus cancellation race | Atomic first accepted action governs; no terminal rewrite |
| QEC-L13 | Queue/preparation/running deadline | Correct expiry classification; no premature terminal state |
| QEC-L14 | Python ignores graceful termination | Forced stop within bounded grace; verify process tree termination |
| QEC-L15 | Worker heartbeat lost | Fence, RECONCILING, no redispatch or false stopped status |
| QEC-L16 | Old worker reports late success | Reject stale authority; no overwrite |
| QEC-L17 | Duplicate/out-of-order reports | Deduplicate or resync; no illegal transition |
| QEC-L18 | Terminal response lost and retried | Same accepted outcome; contradictory proposal rejected |
| QEC-L19 | Cleanup uncertain or finalization deadline | Reconcile, preserve capacity/quarantine until verified |
| QEC-L20 | User writes fake lifecycle log | No control-plane state change |
| QEC-L21 | Reconnect after missing events | Fetch durable state, replay or resync without regression |
| QEC-L22 | Cross-user cancel/read or forged service report | Authorization failure, no state mutation |
| QEC-L23 | Clean process exit before wall deadline; bounded collection later | No false running timeout; enforce finalization limits |
| QEC-L24 | Worker crash/restart with uncertain launch | No second launch; independent watchdog/recovery |

Traceability: QEC-R01, R02, R04, R05, R07, R08, R10–R12; QEC-S07/S08/S15/S16. State transition tests and concurrency tests belong to 3.8/4/8; actual process containment and termination require Linux integration tests in 6/8. Documentation alone is not security validation.

## 10. Open implementation decisions

3.5 defines trusted reports/events/results/artifact envelopes, sequence details and output retention behavior. 3.6 defines errors, quotas, retry/idempotency retention window, deadlines, renewal cadence, grace and operational bounds. 3.7 aligns JSON schemas and fixtures with this state model; 3.8 verifies cross-language and semantic compatibility. PostgreSQL transaction/query implementation in Phase 4; isolation/watchdog/recovery proof in Phase 6; runner service transport, supervision and heartbeat in Phase 8; UI projection in Phase 9. REST for public API remains agreed; internal transport not selected. No automatic retry after claim is a proposed MVP simplification, and new intermediate states require shared review before freeze. No source code or runtime has been implemented or tested in this checkpoint.
