> **W8 candidate:** read [W8.md](W8.md) for the current changes, validation and remaining integration boundaries. Earlier descriptions below are historical.

> **Current hardening overlay:** see [HARDENING.md](HARDENING.md) for the newer implementation, protocol additions, test instructions and limitations. The original candidate description below is retained as baseline history.

# QuantDesk M05 — Phase W implementation candidate

## Scope and baseline
Apply only to the validated Phase D runner (`services/strategy-runner`). No API, database, UI or public QEC schema change. This package adds executable worker orchestration, not a completed production deployment. No new crate version or package is requested; the existing Tokio `signal` feature is enabled. Rust compilation, strict Clippy, Docker/native execution and PowerShell execution have **not** been run by the package author. Do not commit or deploy before local validation.

The source of truth remains the frozen QEC v1.0 contracts, particularly `contracts/conventions/QEC-v1.0-worker-schema-conventions.md`. The adapter below is internal development plumbing and is **not** a replacement for the existing claim, lease, worker-report, report-receipt or recovery-evidence schemas. Phase 9 must implement a validated authenticated mapping and atomic PostgreSQL authority.

## Implemented and remaining tasks

| Milestone | Candidate implementation | Remaining |
| --- | --- | --- |
| W1 | Linux daemon CLI, config, Tokio LocalSet, signals, exclusive private journal lock, engine/runtime/volume readiness, health handshake, startup inventory, bounded draining and diagnostic state | Verify real provisioner readiness at startup, systemd deployment, metrics/health endpoint, validate host budget against actual available resources |
| W2 | Typed internal assignments, source ZIP/metadata/path validation through existing E/D code, exact environment selection, resource admission, persisted launch-intent marker and duplicate guard | Full QEC job field mapping, transactional claim/decline and lost-claim recovery, persistent global queue |
| W3 | Exact attempt/worker/fence/renewal echo, conservative monotonic lease window, independent async polling during each attempt, stop and authority-loss handling | Dynamic native authorization deadline, separate exact QEC directive revision and stop acknowledgements, proven hard revocation/gate-race handling, independently enforced watchdog after worker death |
| W4 | Fixed standard-policy CPU/RAM/PID/storage/output/slot caps, per-researcher caps, no overlap of attempts for same execution, independent local tasks, reservations retained when uncertain | Global fair ordering via coordinator, actual capacity/performance measurement, blocking-work isolation from heartbeat, separate preparation slots |
| W5 | Fsynced non-authoritative identity journal, restart discovery of known intents, explicit grant and E6 exact-attempt recovery, unknown attempt inventory blocks readiness | Automatic source cache reuse, dependency preparation/eviction/revocation and unpublished environment recovery; broader unknown inventory and durable host exclusivity across different configurations; journal retention policy |
| W6 | Private HTTPS adapter helper, bounded RPC, coarse preparing status and outcome evidence, stable in-process submission retry, raw output bounds from E7 | Ordered QEC report stream, precise live phases/output events, stop reason mapping, persistent acknowledgement/outbox, atomic backend acceptance, durable output after crashes |
| W7 | Rust unit tests, fixture-backed native adapter/recovery and coordination-loss checks, real numerical worker adapter test, optional clean-host permanent-loop test, D/E regression harness | Real daemon process kill/restart, full fault matrix, production coordinator integration, performance, independent verification of all tests |

## Native execution and failure behavior

- One trusted permanent Rust process. A task owns each `OwnedScriptAttempt`; containers are sibling workloads controlled by the host Docker engine. The runtime's existing isolation, gate, watchdog, stdout/stderr and cleanup checks remain unchanged.
- Only existing approved SCRIPT/mvp-001/standard jobs. No datasets, parameters, artifacts or higher resource profiles. Dependency environment must already be prepared by Phase D and registered in trusted config. There is no installation during Run; unknown environments are declined. Do not operate external cache administration concurrently with the service. Automated cache operations are outstanding.
- Budget values are allocatable values supplied by an administrator after reserving overhead, not measured host capacity. There is no CPU overcommit. Host needs additional capacity for archive buffers, child processes, cleanup and the worker. All tasks run on one Tokio LocalSet; bounded synchronous source validation and journal I/O may delay heartbeats. A hard initial monotonic lease window conservatively caps the native execution deadline even if later renewals succeed. A shorter grant can therefore terminate a job before its normal 60s wall limit. The coordinator must interpret `controlSignal` separately from the native `stopReason` and not infer a public timeout or cancellation from it.
- No automatic redispatch after claim or execution uncertainty. Loss of coordination triggers cooperative native stop and reconciliation evidence. It is not instantaneous hardware fencing; the existing gate performs its final stop/deadline checks. Native release/revocation races require additional acceptance. Worker crash may leave a live sandbox until separately authorized recovery. Do not claim complete output for recovered attempts.
- A private, fixed host journal records only original attempt identity and immutable provenance before native allocation. It is **not** a local project store or authoritative job database. Pending markers stay after uncertain completion; confirmed records are renamed `.done`. Existing corrupt or unknown markers fail closed. Never delete markers to bypass duplicate protection. Limit 100,000 directory entries; retention/rotation must be coordinated later. The OS lock is exclusive for the single configured directory; all operators must enforce that same path and prevent other trusted administrators from controlling Docker concurrently.
- Startup recovers each known pending marker using a fresh coordinator grant with `exclusiveAbandonment=true` and the exact original immutable job. The authority must settle any outstanding daemon mutations, fence old owners and guarantee exclusive access. The local code then calls E6 recovery, verifies resource absence, sends recovery evidence and waits for acknowledgement. The inventory check blocks if any attempt-labelled container/volume, dependency helper or child cgroup remains. Unknown resources are retained, never pruned. Shared ready dependency volumes are not deleted by the worker. Old E6 test leftovers may block full service startup; use separately authorized recovery, not a Docker prune.
- If a result is acknowledged but the journal update fails, recovery may see an already-closed attempt. The coordinator must support separate recovery evidence and idempotently recognize prior acceptance. An unacknowledged result is retried in-process with the identical request ID and payload; no claim retry with a new ID after an uncertain claim. Restart loses unacknowledged output because there is not yet a durable outbox. Recovery reports `RecoveredAfterWorkerLoss` with capture unavailable, not a fabricated exit or terminal success.

## Development adapter protocol (`qd-local-worker-v1`)

All messages are trusted private JSON envelopes `{protocol, operation, requestId, payload}`. Replies are bounded, typed Rust structures. An authority may return an error or fail closed. The Python HTTPS bridge validates TLS, refuses redirects/proxies, reads the service token from a private file and never prints credentials or payloads. The bridge is a trusted administrator executable, not a researcher plugin. No backend for this adapter is installed by this ZIP.

| Operation | Payload | Reply |
| --- | --- | --- |
| health | workerId | requestId, workerId, ready |
| claim | workerId, freeSlots, capabilities | requestId, job (object or null) |
| renew | key | requestId, key, remainingMs, directive (`RUN_ALLOWED`, `STOP_ONLY`, `FINALIZE_ONLY`) |
| decline | key, reason | requestId, key, accepted |
| progress | key, phase (`Preparing`) | requestId, key, accepted |
| result | local Evidence | requestId, key, accepted |
| reconciliationRequired | local Evidence (uncertain) | requestId, key, accepted |
| recoverGrant | original Record | requestId, job, remainingMs, exclusiveAbandonment |
| recovered | separate recovery Evidence | requestId, key, accepted |

`Key`: executionId, attemptId, workerId, fenceGeneration. `Job`: key, researcherId, revisionId, sourceDigest, environmentDigest, entryId, entryPath, mode, policyVersion, resourceProfileId, metadata (exact archive metadata JSON as a string), archiveHex (lowercase hex of immutable ZIP). This encoding is bounded but not efficient; binary streaming is deferred. `Record`: same immutable job provenance excluding mode (fixed), source bytes and metadata. `Evidence` is an advisory projection of local observations and control signals; it is not a public result, and the absence of an observed gate acknowledgement is not proof that the gate never released. `remainingMs` is validity remaining at response construction, capped at 120000ms. The worker subtracts a configured safety margin from its **request send** monotonic timestamp. The coordinator must prevent replay and validate the absolute deadlines, identity, stop state and idempotency of all operations. The internal adapter does not replace QEC's serverTime/leaseExpiresAt, report ordering and durable commit rules.

## Local validation (Windows development + Docker Desktop)

Use the existing validated Phase D wheelhouse/catalog/request, do not reacquire wheels or regenerate approved catalog. Build from the repository root with the usual locked/offline workflow. The new W harness delegates to the existing D harness with the worker tests enabled.

```powershell
cargo fmt --manifest-path services/strategy-runner/Cargo.toml
cargo test --manifest-path services/strategy-runner/Cargo.toml --locked --offline
cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked --offline -- -D warnings
docker build --target test -f infra/docker/strategy-runner.Dockerfile -t quantdesk-strategy-runner:m05-test .
$CliImage = (docker image inspect docker:cli --format '{{index .RepoDigests 0}}').Trim()
docker build --build-arg "CLI_IMAGE=$CliImage" --build-arg "TEST_IMAGE=quantdesk-strategy-runner:m05-test" -f infra/docker/strategy-runner-acceptance.Dockerfile -t quantdesk-strategy-runner:m05-acceptance .
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\services\strategy-runner\tests\w_native_acceptance.ps1 -Checkpoint W7A
```

Stop at the first error. W7A runs fixture/native worker adapter and real numerical tests. W7D adds the D/E consolidated regression. Only on a clean dedicated host, append `-CleanHostServiceAcceptance` to exercise the actual service loop against an in-process coordinator. Do not use this switch on a host with known old abandoned E6 resources. The test is intentionally fail-closed. The acceptance script must be allowed to finish; interrupting preparation can leave resources requiring reconciliation.

Expected markers for selected W tests:
```
M05_W_NATIVE_ADAPTER_OK
M05_W_NATIVE_NUMERICAL_OK
M05_W7A_NATIVE_ADAPTER_CHECKS_PASSED
```
W7D instead prints `M05_W7D_NATIVE_ADAPTER_CHECKS_PASSED`. The optional clean-host test prints `M05_W_PERMANENT_SERVICE_OK`. None asserts `M05_PHASE_W_COMPLETE`.

## Future native host deployment (not yet authorized)

`worker.example.json` and `coordinator.example.json` are intentionally invalid until trusted IDs/paths/endpoint are supplied. The service requires dedicated native Linux with `cgroupfs` and writable `/sys/fs/cgroup/quantdesk/m05`, the exact pinned E/D runtime and provisioner, an empty private Docker config directory, trusted private mode-0700 journal directory, and service credentials inaccessible to researcher code. The runtime Dockerfile's old unprivileged minimal stage is not a deployable native-worker image; it lacks the host dependencies and authority required here. Run the Linux binary directly on the trusted host after reviewing privileges and actual deployment configuration. Never mount the Docker socket into researcher containers. The example config is not used by the Windows regression harness.

The next work after candidate validation is closing W3/W5/W6 gaps and full W7 acceptance, then actual Phase 9 .NET/PostgreSQL coordination. This package does not authorize using arbitrary public untrusted workloads in production.
