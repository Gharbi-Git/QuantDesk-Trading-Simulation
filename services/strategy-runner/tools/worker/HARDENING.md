# QuantDesk M05 — Phase W hardening overlay (W2 candidate)

Baseline: the Phase W ZIP that passed W7D native adapter acceptance (Linux 588 ordinary tests, 36 ignored; E/D native regressions), plus the Rust 1.100 `as_chunks` lint correction. Apply this ZIP to the **already updated** `services/strategy-runner` directory. It does not replace or delete other files. The actual `.NET` coordinator and PostgreSQL authority are not supplied. No changes to public QEC schemas, Cargo dependency versions, .NET, frontend, or other developers' work.

## What changed

| Requested task | Candidate implementation | Explicit limits |
| --- | --- | --- |
| W3.1 | Independent native-thread monotonic lease expiry, renewable deadline, irreversible expiry, fixed 120 s combined preparation/exec ceiling and existing <=60 s native execution limit | Authority protocol still local adapter; backend must enforce original job deadlines and fencing |
| W3.2 | Read-only lease permit carried to the native gate; current lease rechecked after attach/inspection, release RPC deadline capped by lease, cancellation rechecked before dispatch | A Docker mutation dispatched before expiry may settle later; true distributed/hardware fencing not proved. Never infer absence from client timeout. |
| W3.3 | Native expiry timer independent of Tokio; archive validation and bridge JSON (de)serialization offloaded; result staging/completion fsync offloaded | Renewal RPC still uses async coordinator; journal intent and other bounded work can delay it. Process freeze/death does not independently kill the sandbox. |
| W4.1 | One fair FIFO semaphore for source validation/preparation, separate from active execution reservations | Fixed one slot initially; configured host budget must reserve helper and worker overhead. |
| W4.2 | Durable in-flight claim intent, same-ID retry, explicit coordinator resolution on restart, existing per-user/total quotas and duplicate protection | Coordinator must implement transactional claim and fairness; no global scheduling promise. |
| W5.1 | Optional startup maintenance prepares administrator-registered exact locks from approved offline wheelhouse; validates resulting digest | No per-job installation or untrusted dependency acquisition. Startup only, not dynamic cache population. |
| W5.2 | Entire registered set is protected while worker owns host; idle-only explicitly listed eviction; no consumer removal | No automated LRU or distributed reservation authority; operator must not run external administrators concurrently. |
| W5.3 | Known unpublished volume with matching retained lock can be evicted/reprepared on idle startup if explicitly authorized in trusted plan | Unknown resources, active consumers, stale admin lock or uncertain helper remain quarantined. No automatic force/prune. |
| W5.4 | Claim resolution, existing E6 recovery after exclusive grant, staged recovery evidence, restart outbox replay | Partial/corrupt journal writes fail closed; no restart attachment or claim of lost output. |
| W6.1 | Retry-stable ordered QEC-shaped stdout/stderr chunks with byte and count ceilings, exact private receipt echo; deterministic per-stream order | NOT full public QEC report stream: process/stop/finalization/terminal evidence mapping, cross-stream chronology, live output and real receipt validation remain. Do not send these candidate sequences directly as the full public QEC stream. |
| W6.2 | Private 0600 fsynced per-attempt outbox before sending, same stable ID and evidence on replay; completed marker fsync before deleting output spool | Crash before staging can still lose captured output. Coordinator must accept replay of previously committed reports/results or separately authorize recovery. Local spool is not an authoritative DB. |
| W6.3 | Structured stop directive with revision and reason, exact revision acknowledgement with same-ID retry, sticky stop and no renewed launch permission; directive retained with evidence | This is the private adapter; real QEC time validation and authoritative stop arbitration belong to coordinator. A receipt is not proof of termination. |
| W7.1 | Optional clean-host service-loop test, actual release daemon process restart test with independent researcher-child observation | Tests authored, not executed in packaging environment. Test coordinator is not production authority. |
| W7.2 | Short renewable initial grants, concurrent fixture jobs, loss of renewal, stop before allocation, lost output receipt, outbox restart replay, process death/recovery and exclusive-lock rejection | Full daemon fault matrix, performance profiling and cache native maintenance acceptance remain. |
| W7.3 | Existing W7A/W7D plus opt-in clean-host daemon tests; markers identify selected checks only | `M05_PHASE_W_COMPLETE` intentionally not emitted. Full Phase W and Phase 9 transactional integration are not certified. |

## Lease rules

The coordinator echo is checked before local deadline calculation. Use the monotonic send time plus remaining grant duration minus a safety margin. A dedicated thread latches the cancellation flag at expiry even if the async scheduler is delayed. Renewals cannot revive a lost lease. `STOP_ONLY` and `FINALIZE_ONLY` never authorize another release. The native gate also checks the current lease permit and caps its one allowed release mutation by that deadline. A stop/expiry after dispatch is still an uncertain operation requiring native reconciliation. The native supervisor's ordinary stop classification is local evidence; `controlSignal` and `stopDirective` must be interpreted by the authoritative API. The daemon cannot grant recovery to itself. If a worker is killed while Python is running, the replacement requires a fresh exclusive recovery grant; no replacement user execution is authorized.

## Journal and delivery

`claim-inflight` is persisted before an authority claim. A lost response is retried only with the identical claim ID. An unresolved claim blocks future claims until the coordinator acknowledges `resolveClaim`, which must reconcile any allocated assignment without issuing another launch. The original `.pending` attempt marker is durable before any native allocation. After native execution and cleanup, the `.delivery` record contains exact local evidence, including captured bounded output. The record is written via a private temporary file, fsynced and renamed; the directory is fsynced before sending. Restart replays the original staged delivery before seeking recovery. If it was `reconciliationRequired`, deliver that evidence then obtain a separately authorized recovery grant. A successful verified acknowledgement is followed by durable `.done` and removal of the spool. A crash before outbox staging still loses unsaved output. Corrupt/partial markers block readiness; retain them. Do not delete markers to enable replay.

## Private coordinator additions

Still `qd-local-worker-v1`. The real coordinator must atomically enforce authenticated worker identity, current attempt/fence, lease/stop authority and idempotency. These are not public QEC endpoints.

- `resolveClaim`: payload `{workerId,claimId}`; reply `{requestId,workerId,claimId,resolved:true}` only after authority settles the original claim and any associated assignment. Do not grant a replacement launch.
- `renew`: existing key and remainingMs/directive; optional `stopDirective:{reason,requestedAt,stateRevision}`; required for STOP_ONLY, forbidden for RUN_ALLOWED. Latched directive cannot be replaced. Finalize-only never authorizes user code.
- `stopAck`: payload `{key,directiveStateRevision}`; reply echoes request ID, key, revision, `accepted:true`. Receipt only.
- `outputReport`: payload `{key,report}`; reply `{requestId,key,reportId,reportSequence,accepted:true}`. Reports are deterministic QEC-shaped local output candidates, with sequence starting at 1 for this output-only stream. Coordinator maps to actual QEC sequence after real process/control evidence. Repeated identical request must return the prior acknowledgement, including after terminal commit. Different payload at same ID must be rejected. `result` remains local evidence, not public TERMINAL_PROPOSAL. Control and output should have separately reserved capacity in the real service.
- `result`, `reconciliationRequired`, `recovered`: existing evidence plus optional `stopDirective`; the coordinator must distinguish verified normal completion from independent recovery. If replay is no longer authorized and not previously committed, refuse and preserve journal; additional recovery handling is required, not automatic reexecution.

## Optional startup maintenance

Disabled unless `dependencyMaintenance` is configured in trusted worker JSON, e.g.:

```json
"dependencyMaintenance": {
  "python": "/usr/bin/python3",
  "script": "/opt/quantdesk/strategy-runner/tools/worker/cache_maintenance.py",
  "configuration": "/etc/quantdesk/cache-maintenance.json"
}
```

Use `cache-maintenance.example.json` as a template. All paths must be absolute, private administrator-controlled, and use the same canonical cache directory as Phase D. `lock` must be a trusted pre-resolved exact lock whose SHA256 equals the registered environment digest. The runtime image must already exist locally. `recoverUnpublished:true` is explicit permission for known unpublished cache recovery only. The worker verifies idle inventory and exclusive journal ownership before calling the helper. Maintenance is skipped while any attempt/claim is pending; those resources are reconciled first on startup. Configure eviction only for environments not registered in the worker configuration. Never invoke this helper alongside the worker or test harness. No external package installation, no online wheel acquisition, no Docker prune. Stale admin locks and helper containers are not automatically removed. Environment receipts must be at the paths configured in `environments`. The existing D helper validates the catalog, wheel hashes, lock, permissions, tree manifest and smoke imports. It has not been rewritten.

## Validation order (Windows + Docker Desktop)

1. Run `py -3 services/strategy-runner/tools/worker/test_cache_maintenance.py` (pure mocked planner checks; no Docker operations).
2. Run `cargo fmt`, `cargo test --locked --offline`, strict `cargo clippy --all-targets --locked --offline -- -D warnings` for the runner, rebuild the existing Docker test and acceptance images exactly as in Phase W1.
3. Run `w_native_acceptance.ps1 -Checkpoint W7A`. Expected existing `M05_W_NATIVE_ADAPTER_OK`, `M05_W_NATIVE_NUMERICAL_OK`, `M05_W7A_NATIVE_ADAPTER_CHECKS_PASSED`; adapter additionally prints `M05_W_STOP_DIRECTIVE_ACK_OK`.
4. Verify dedicated host inventory is clean. Do not remove unrelated or uncertain resources; previous E6 leftovers must be explicitly reconciled. The already approved numerical wheelhouse, catalog and request at `C:\QuantDesk\phase-d` are reused.
5. Run `w_native_acceptance.ps1 -Checkpoint W7D -CleanHostServiceAcceptance`. Opt-in service test runs two queued researcher jobs, exact output-report retries and a staged unlaunched result replay. Actual daemon test uses compiled release `quantdesk-strategy-runner` and acceptance-only `worker-coordinator-fixture` binaries. It kills the daemon after independently verifying researcher children, requires explicit recovery grant on restart, verifies removal and clean shutdown. Expected `M05_W_PERMANENT_SERVICE_OK`, `M05_W_ACTUAL_DAEMON_RESTART_OK`, `M05_W7D_DAEMON_AND_HARDENING_SELECTED_CHECKS_PASSED` in addition to prior markers. The fixture coordinator executable is for tests only, never deploy it; no real backend is included.

If a native test fails, retain RUN_ID, volumes, cgroups and journal for recovery. Do not re-run interrupted tests indiscriminately. Do not commit until validated. No actual Rust compilation, Clippy, Docker or PowerShell execution was available when generating this overlay; only the Python syntax/config checks and mocked planner tests were run. Review the full remaining limitations above before describing Phase W as complete.
