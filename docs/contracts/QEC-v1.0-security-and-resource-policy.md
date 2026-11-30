# QuantDesk Execution Contract (QEC) v1.0 — Errors, security and resource policy

**Checkpoint:** 3.6 · **Status:** Draft for review; proposed MVP defaults, not a production capacity or security certification  
**Depends on:** QEC v1.0 architecture (3.1), execution modes (3.2), execution request (3.3), lifecycle (3.4), execution results (3.5).  
**Scope:** M03/M05, M01 data boundary; shared contract review by both developers.

## 1. Purpose and invariants

This specification defines the error vocabulary, safe public projection, finite resource and data budgets, and minimum isolation requirements for research execution. The initial runtime enables SCRIPT only with `python-entrypoint`, `process-output`, `cancellation`. Parameters, datasets, file artifacts and structured results are independently gated; defined does not mean available. No arbitrary installs, shell, direct provider access or trading authority. API owns admission and durable state; authenticated Rust supervisor owns process evidence and local enforcement; user Python and all its output are untrusted. The runner has no direct PostgreSQL access. No new frontend code in this checkpoint.

Policy values are proposed initial configuration, not benchmark results or immutable contract constants. A versioned policy resolves every accepted job's limits; historical records preserve them. Actual sandbox technology, hardware, environment contents and internal transport are selected and verified in later phases. Fail closed if a required control is unavailable. No claim of secure multi-tenant execution until Phase 6 security acceptance and operational review.

## 2. Error contract and authority

Define `ResearchExecutionError` as a safe reusable value (not a worker command). Required `code` (closed v1 enum), `message` (plain text, <= 1024 UTF-8 bytes), `retryable` (boolean). Optional `correlationId` (opaque bounded ID), `field` (validated JSON Pointer or safe field identifier, <= 256 bytes). No arbitrary `details`, raw exception dumps, stack traces, credentials, storage refs, host paths or third-party identifiers in trusted error projection. The API maps internal failures to this value; user stderr is a separate untrusted stream. Internal diagnostics/audit use separate restricted storage and sanitized correlation identifiers. Error messages are not a control protocol; clients branch on code, not message. Never accept a user-supplied error as proof of process failure or a trusted stop.

`retryable` means the operation may be attempted again under current authorization, with bounded backoff and applicable idempotency rules; it never authorizes automatic re-execution of an admitted job. A terminal execution is immutable; explicit new Run uses a new submission key. For revision conflict, user must resynchronize and submit a new intent; never retry silently against newer source. For temporary admission failure before acceptance, retry same intent/key. If receipt uncertain, retry same key within retry window. Cancellation is an ordinary authorized action, not an HTTP failure when accepted. A completed execution with FAILED/CANCELLED/TIMED_OUT is returned through successful authorized GET, not an HTTP 500/408 for the historical outcome.

Proposed public error codes and default HTTP mappings for the applicable operation (internal worker transport not chosen):

| Code | Meaning | HTTP status if operation rejected |
| --- | --- | --- |
| INVALID_REQUEST | Malformed JSON, missing/unknown properties, invalid enum or type, duplicate keys | 400 |
| CONTRACT_VERSION_UNSUPPORTED | Well-formed but unsupported version | 400 |
| AUTHENTICATION_REQUIRED | Missing/invalid credentials | 401 |
| ACCESS_DENIED | Authenticated caller lacks operation-level permission | 403 |
| RESOURCE_NOT_FOUND | Missing or concealed inaccessible project/execution/dataset/artifact | 404 |
| REVISION_CONFLICT | Expected workspace revision not current | 409 |
| IDEMPOTENCY_CONFLICT | Same key reused with different normalized intent | 409 |
| ENTRY_POINT_INVALID | Authorized snapshot has no valid selected Python entry point | 422 |
| SOURCE_INVALID | Source archive/path/manifest invalid | 422 |
| MODE_UNAVAILABLE | Recognized mode not enabled | 422 |
| CAPABILITY_UNAVAILABLE | Requested feature not implemented/enabled | 422 |
| ENVIRONMENT_UNAVAILABLE | Requested environment unsupported or no approved compatible version | 422 |
| RESOURCE_PROFILE_UNAVAILABLE | Requested resource profile unsupported/not eligible | 422 |
| PARAMETERS_INVALID | Bounded parameters fail validation | 422 |
| DATASET_UNAVAILABLE | Authorized immutable version/materialization unavailable | 422 |
| DATASET_POLICY_DENIED | Authorized visible dataset cannot be used/exported for this operation | 403 |
| INPUT_LIMIT_EXCEEDED | Valid input exceeds resolved policy (source, parameters, dataset, counts) | 422 |
| REQUEST_TOO_LARGE | Transport body exceeds finite request budget | 413 |
| QUOTA_EXCEEDED | Per-player concurrency, submission or storage admission quota | 429 |
| CAPACITY_UNAVAILABLE | Temporary global queue/worker/storage pressure | 503 |
| RESULT_NOT_READY | Authorized execution not terminal | 409 |
| CONTENT_UNAVAILABLE | Previously authorized retained metadata; content expired/revoked | 410 |
| EVENT_CURSOR_INVALID | Invalid cursor or beyond high-water mark | 400 |
| EVENT_REPLAY_GAP | Requested events are outside retained suffix | 409 |
| INTERNAL_ERROR | Unexpected application failure | 500 |

Use 404 for object-level concealment, including nested artifact lookup; do not disclose existence, current revision, dataset license or quota details before authorization. Authentication/operation access first (edge request-size enforcement may reject early); bounded parse/version/schema validation; authorize project and check same-key replay; fresh submission verifies revision and entry point, mode/capabilities, input references and policy, then quotas/capacity. Reject unsupported optional inputs explicitly. Stable error precedence within tested cases; no exhaustive error aggregation that leaks information. Use HTTP `Retry-After` on 429/503 when server can safely estimate a retry interval. Proposed REST error envelope `{ "contractVersion": "1.0", "error": ResearchExecutionError }`; 401 also supplies applicable authentication challenge. Event replay gap may include a separate typed safe replay cursor projection for authorized execution (earliestAvailableSequence/latestSequence), never arbitrary details in error. Unknown v1 error codes are protocol incompatibility, not success; show generic safe failure if receiving newer unsupported contract.

Internal service errors use same safe base where applicable plus `ATTEMPT_STALE`, `REPORT_SEQUENCE_GAP`, `REPORT_CONFLICT`, `LEASE_EXPIRED`, `WORKER_UNAUTHORIZED`; sequence gap carries typed expectedReportSequence separately to authenticated active worker. Report replay and fencing rules remain 3.4–3.5. Internal worker errors are not directly public. Exact internal transport response framing deferred. Public API never accepts worker report endpoints under a player credential.

Example rejection (HTTP 409):

```json
{
  "contractVersion": "1.0",
  "error": {
    "code": "REVISION_CONFLICT",
    "message": "The workspace changed. Refresh and save before running again.",
    "retryable": false,
    "field": "/expectedRevision"
  }
}
```

## 3. Execution failure, stop and collection taxonomy

These codes supplement the reusable error enum for terminal results and diagnostics. HTTP status is not intrinsic to a stored execution error. Only trusted observations drive lifecycle. A user syntax error, exception or nonzero exit is a runtime failure, unless an independent admitted preflight detects it earlier. Stderr alone is not failure. Do not infer memory exhaustion from an arbitrary nonzero exit. Record evidence internally; unknown failure is `PROCESS_FAILED` or `INFRASTRUCTURE_FAILURE` as supported by evidence.

| Code | Meaning / resulting state after safe finalization |
| --- | --- |
| PREPARATION_FAILED | Required staging/launch preparation failed; FAILED |
| INPUT_INTEGRITY_FAILED | Source/dataset bytes or digest mismatch; FAILED; no launch |
| ENVIRONMENT_INTEGRITY_FAILED | Approved environment identity/availability verification failed; FAILED |
| PROCESS_FAILED | Python exception, nonzero exit or unexplained abnormal process exit; FAILED |
| MEMORY_LIMIT_EXCEEDED | Verified policy memory stop; FAILED |
| PROCESS_LIMIT_EXCEEDED | Verified enforced process/thread limit stop; FAILED |
| STORAGE_LIMIT_EXCEEDED | Verified enforced writable storage stop; FAILED |
| CPU_LIMIT_EXCEEDED | Verified cumulative CPU enforcement stop, if implemented; FAILED |
| POLICY_VIOLATION | Verified policy breach requiring termination; FAILED |
| POLICY_REVOKED | Authorization/policy withdrawn; FAILED |
| INFRASTRUCTURE_FAILURE | Trusted supervisor/platform failure; FAILED after reconciliation if required |
| FINALIZATION_FAILED | Required collection/integrity/finalization failed; FAILED after safe cleanup |
| USER_CANCELLED | First accepted user stop; CANCELLED |
| QUEUE_TIMEOUT | Queue deadline expired before claim; TIMED_OUT |
| PREPARATION_TIMEOUT | Preparation deadline exceeded; TIMED_OUT |
| EXECUTION_TIMEOUT | Running wall-clock or absolute attempt ceiling exceeded; TIMED_OUT |
| FINALIZATION_TIMEOUT | Finalization deadline exceeded; TIMED_OUT if deadline reason wins, otherwise prior stop classification |

Preserve 3.4 stopReason enum exactly: USER_CANCELLED → CANCELLED; DEADLINE_EXCEEDED → TIMED_OUT; RESOURCE_LIMIT, POLICY_REVOKED, INFRASTRUCTURE_FAILURE → FAILED. First valid authoritative directive wins; additional observations are diagnostics, not replacement outcome. A policy violation requiring stop maps to POLICY_REVOKED stop reason with POLICY_VIOLATION error. CPU rate throttling, recoverable allocation failure, denied process creation or write failure do not automatically imply an enforced terminal stop; report only proven observations. Lease expiry triggers RECONCILING, not immediate terminal classification; fence attempt, verify termination/cleanup before final result, preserve prior stop reason or classify verified infrastructure failure. A terminal FAILED result requires error; CANCELLED/TIMED_OUT require stop reason and may include matching error (recommended for precise deadline). SUCCEEDED has no terminal error or accepted stopReason. No terminal outcome without trusted cleanup evidence or proof no sandbox was launched.

Collection reason enum (for 3.5 PARTIAL/UNAVAILABLE and truncation events, not lifecycle commands): `OUTPUT_LIMIT`, `BUFFER_LIMIT`, `EVENT_LIMIT`, `ARTIFACT_LIMIT`, `ARTIFACT_REJECTED`, `STRUCTURED_LIMIT`, `STRUCTURED_INVALID`, `COLLECTION_FAILED`, `CONTENT_EXPIRED`, `CONTENT_REVOKED`. The last two are for separate availability projection after terminal publication, never rewrite immutable result. Diagnostics reuse error codes or these collection reason codes with safe severity and origin; user-code origin cannot imply trust. Missing optional output can yield partial success; missing required managed-mode output is failure once mode enabled. Never present truncated artifact bytes as a complete file. Use explicit disabled/not-applicable statuses rather than fake zero results.

## 4. Versioned resource profiles

Proposed policy `mvp-001`: `standard` default, `research` and `compute` defined for later capacity testing, not selectable until authorized and implemented. All byte units binary (MiB = 1048576 bytes, GiB = 1073741824 bytes), wall clock milliseconds, CPU integer millicores. A CPU quota is a rate limit, not a dedicated physical core. Memory includes entire sandbox and subprocesses; enforce host reserve and appropriate accounting. GPU disabled. Positive core limits; optional capability allowances zero when disabled. Resolve full effective policy into immutable specification; profile names are not authority. Existing example 3.3 numbers were illustrative; this table supplies proposed defaults for 3.7 canonical fixtures.

| Resolved limit property | Standard | Research | Compute |
| --- | ---: | ---: | ---: |
| cpuMillicores | 1000 | 2000 | 4000 |
| memoryBytes | 1073741824 | 4294967296 | 8589934592 |
| wallTimeMs | 60000 | 300000 | 900000 |
| maxProcesses | 32 | 64 | 128 |
| writableBytes | 268435456 | 1073741824 | 2147483648 |
| maxWritableFiles | 1024 | 4096 | 8192 |
| maxOutputBytes | 1048576 | 4194304 | 8388608 |
| maxDatasetBytes (aggregate) | 134217728 | 536870912 | 1073741824 |
| maxDatasetCount | 8 | 16 | 32 |
| maxArtifactBytes (aggregate) | 67108864 | 268435456 | 536870912 |
| maxArtifactFileBytes | 33554432 | 134217728 | 268435456 |
| maxArtifactCount | 32 | 64 | 128 |

All fields above required in resolved limits for 3.7, with zero dataset/artifact fields if their capabilities are disabled; maxArtifactFileBytes <= maxArtifactBytes <= writableBytes. maxWritableFiles bounds writable inodes/entries, not just published files. Dataset count and bytes cover exact materializations, not decompressed Pandas memory. Memory/process limits remain independent. No separate cumulative CPU-time stop in initial policy (CPU_LIMIT_EXCEEDED reserved); supervisor measures CPU time if available. No implicit swap/GPU/host resource expansion; runtime must enforce effective memory ceiling including swap policy. Scratch plus output share writable quota. Writable quota includes runtime temp/cache locations; disable bytecode writes or redirect caches to bounded scratch. Staging/input disk use has separate host budget. For later scientific environments test NumPy/BLAS thread behavior under limits; set approved bounded thread defaults, not relying on environment variables alone for enforcement.

Example effective Standard resources (first SCRIPT milestone, datasets/artifacts disabled):

```json
{
  "profileId": "standard",
  "policyVersion": "mvp-001",
  "limits": {
    "cpuMillicores": 1000,
    "memoryBytes": 1073741824,
    "wallTimeMs": 60000,
    "maxProcesses": 32,
    "writableBytes": 268435456,
    "maxWritableFiles": 1024,
    "maxOutputBytes": 1048576,
    "maxDatasetBytes": 0,
    "maxDatasetCount": 0,
    "maxArtifactBytes": 0,
    "maxArtifactFileBytes": 0,
    "maxArtifactCount": 0
  }
}
```

## 5. Admission, fairness and deadline defaults

MVP: one claimed/nonterminal active execution per player (PREPARING/RUNNING/STOPPING/FINALIZING/RECONCILING), at most two QUEUED per player; atomic admission/claim quota checks. A player may queue while another execution runs. Limit global queued records to 32 initially; rate-limit fresh Run intents to 10 per minute per player, separate bounded retry/read routes. Idempotent replay does not consume another execution slot; protect replay endpoint from traffic abuse. Claim only compatible workers with adequate CPU, memory, staging, writable and output capacity, reserved atomically. Use oldest eligible job first with per-player active limit (avoid head-of-line blocking for ineligible jobs); no promises of strict scheduling fairness. Start with one actual worker slot until measured. Example planning budget 75% of CPU and RAM, with remaining host reserve; worker/runtime overhead and global storage may further reduce slots. Never overcommit based only on idle observed use. RECONCILING retains reservation or quarantines affected capacity until verified safe. If worker unavailable temporarily, queue within limits; if admission cannot be safely bounded, reject with CAPACITY_UNAVAILABLE. Policy can reject new admissions on storage pressure, never evict active inputs.

| Timer | Initial value | Semantics |
| --- | --- | --- |
| Queue timeout | 120 s | Admission to claim |
| Preparation timeout | 60 s | Claim to launch |
| Running wall time | Per profile | Launch to process exit, monotonic |
| Absolute execution ceiling | preparation timeout + wallTimeMs | Claim to latest permitted user execution; finalization separate |
| Finalization timeout | 30 s | Entry into FINALIZING, bounded collection/cleanup |
| Lease lifetime | 15 s | Server renewal bound; cannot permit execution beyond applicable deadlines |
| Heartbeat interval | 5 s | Trusted supervisor renewal, separate control capacity |
| Local lease safety margin | 2 s minimum | Also account for measured round-trip delay/clock uncertainty; never extend on clock skew |
| Graceful termination grace | <= 2 s | Only if safe; forced whole-sandbox termination afterward, no extension of user budget |
| Reconciliation escalation | 60 s after loss | Alert/quarantine, not terminal success or capacity release |

The independent watchdog must enforce bounded stop even if runner crashes or network disconnects. Derive local conservative monotonic expiration from authenticated lease response and measured round-trip; refuse launch/renewal if cannot establish safe time remaining. No additional user execution after wall/absolute deadline; use forced stop immediately if grace would extend deadline. Finalization after successful exit may finish after running deadline within independent finalization/cleanup budget. Leases during finalization authorize only cleanup/reporting, not launch; expiry fences as 3.4. A bounded reconciliation alert does not terminate reconciliation until proof. Snapshot/deadline policy captured at admission/claim as appropriate; operator can revoke unsafe execution, not silently extend recorded policy. No automatic re-execution after claim.

## 6. Bounded wire, archive and output policies

Proposed v1 hard ceilings for parsing/storage safety; tighter resolved per-profile or deployment policy wins. Enforce before allocation and during streaming, not only after reading whole payload. UTF-8 bytes, not UTF-16 code units; JSON escaping may enlarge transport, so bound encoded body independently. Identifiers 1–128 ASCII characters under 3.3; SHA-256 lowercase prefixed; safe integers 0..9007199254740991 with signed bounded exit codes where specified; finite binary64 numbers; exact decimal strings use `-?(0|[1-9][0-9]*)(\.[0-9]+)?` anchored, max 64 chars, no exponent, units/currency explicit. Reject malformed UTF-8, duplicate keys, nonfinite values and unsupported envelope fields before business logic. Optional fields omitted rather than null unless generic JSON parameter. Generic params allow JSON null, finite numbers, strings, arrays and objects; use max depth measured from parameter root, bounded total nodes and encoded size. Normalize intent deterministically across languages in 3.8; no native serializer ordering assumption. No secrets allowed in parameters or source by policy; do not promise automatic detection of every user secret.

| Category | Proposed ceiling |
| --- | --- |
| Public submission body | 128 KiB |
| Parameters object | 64 KiB UTF-8 encoded, depth 16, 2048 total value nodes, 128 properties/array items per container, 8 KiB per string, 128 bytes per key |
| Source archive | 8 MiB compressed, 32 MiB expanded, 512 entries, 2 MiB per file, ratio <= 100:1 aggregate (nonempty expanded data requires nonzero compressed archive) |
| Paths | 512 UTF-8 bytes total, 128 per component, depth 16; normalized relative POSIX, no dot segments, NUL/control, backslash, absolute/drive prefixes or ambiguous case collisions; reject Windows-reserved names for cross-platform source |
| Dataset attachments | profile limits, absolute 32 aliases, 64 chars alias; exact content size and digest verification; no automatic decompression into unbounded host storage |
| Control JSON report | 1 MiB encoded; report IDs and sequence validated; max 4096 report records per attempt excluding lease/control operations; reserve 256 for non-log evidence |
| stdout/stderr chunks | <= 16 KiB raw bytes and <= 16 KiB decoded UTF-8 text per event; incremental decoder and encoded envelope bound |
| Optional output/report buffer | 256 KiB in memory per attempt; separate bounded control buffer 1 MiB; drain or discard optional logs without blocking watchdog |
| Optional report rate | 20/s per attempt, coalesce chunks; control/heartbeat separately budgeted, never starved |
| Public event records | 8192 per execution; reserve 512 for control/terminal; max 1 MiB encoded per event, log events constrained by chunk limit |
| Replay page | default 100, max 200 events and 2 MiB encoded response; return contiguous prefix and accurate cursor/hasMore; never skip |
| Structured result document | 256 KiB, depth 16, <= 100 metrics, 32 tables, 32 charts, 64 columns per table, <= 128 KiB normalized descriptors; no inline bulk data |
| Diagnostics | 128 retained descriptors per execution, message <= 1024 bytes; coalesce repeated warnings, reserve room for safety/terminal diagnostics |
| Public terminal result | 1 MiB encoded; cap collections and metadata; never drop required outcome/evidence to fit |
| Artifact bytes/count | resolved profile; paths as above; regular files only; reserved control document not ordinary artifact |
| Artifact preview | CSV <= 100 rows x 64 columns, <= 256 KiB preview; PNG <= 16 megapixels and 8192 pixels per dimension; bounded isolated decoding |

If optional capture limit reached, safely drain/discard or coalesce, emit OUTPUT_TRUNCATED with reason and mark collection partial; do not fail solely for truncation. Count actual source bytes before UTF-8 conversion; if transport or event budget also requires dropping decoded content, disclose partial. If mandatory control capacity is exhausted or report cannot be delivered durably, stop/reconcile rather than silently lose evidence. Optional buffer limits do not restrict watchdog. Rate-limits protect external ingress, while internal safety-control lane remains independently bounded. Replay pages may be shorter due to byte limit; an individual valid event must fit a page. Verify full normalized result fits before final commit; essential result fields remain mandatory. No archive expansion in artifact preview. Limits on key bytes, depth and duplicate keys require parser/semantic tests beyond JSON Schema. Avoid ZIP extraction using naive path concatenation; validate complete archive structure and stream within limits; reject symlinks, hardlinks, special files, duplicates, file/folder conflicts, nested archive expansion and invalid paths.

## 7. Isolation and threat model

Threat actors include authenticated malicious players, accidental resource exhaustion, compromised/incorrect user libraries, hostile input archives/datasets/artifacts and stale or compromised transport identities. Trust boundary: application API, storage access service, authenticated supervisor and independent host watchdog; do not assume code in sandbox or user-generated results trustworthy. Mandatory controls before multi-player runtime enabled:

- Private Linux worker separated from public application and database; no browser access to runner. Sandbox per attempt with non-root identity, no privileged mode, no host namespace sharing, no host/device mounts, no Docker socket, no host credentials, no cloud metadata access. Deny broad capabilities, privilege escalation and unsafe system calls; choose and validate mechanism in Phase 6 (container alone insufficient proof). Do not use Python import blacklists as isolation.
- Read-only approved runtime and `/workspace`, `/datasets`, `/inputs`; bounded writable `/outputs` and `/scratch`, bounded tmp/cache and inode quotas, no writable host path. Validate archive path/size/type before materialization. Verify immutable source and data digests. No uncontrolled package install or shell service; invoke fixed approved interpreter with validated entrypoint via argument vector (not shell string). No arbitrary user environment variables or image selectors; scrub inherited secrets. No cross-execution shared writable state.
- Enforce CPU, memory, process/thread, writable bytes/inodes and monotonic time at isolation layer; terminate entire process tree, not just initial CPython PID. Trusted watchdog survives supervisor crash; fail closed on lease loss. Never expose raw sandbox runtime API to Python. Verify cleanup and reclaim reservation only after evidence; quarantine uncertain worker.
- Deny network by default including loopback access to host services, private addresses, external DNS and provider APIs. No provider credentials in sandbox. Future SDK gateway is distinct optional capability with attempt-scoped authorization, typed bounded requests, request/byte/rate quotas, license checks, recorded immutable data provenance and explicit egress allowlist; no generic REST/GraphQL proxy. Revoke access on stop/lease loss. M01 owns dataset entitlements and export policy; per-dataset authorization before attachment, recheck policy at staging and download. If license prohibits materialization/export, reject rather than bypass through artifact publication; enable only data whose permitted research/derived-output use is compatible with execution. Do not claim automatic data-leak detection from arbitrary Python output.
- Use authenticated encrypted transport at service boundary; verify execution/attempt/fence and current authorization on all operations; locators not credentials. Browser cannot claim/renew/report. Owner-specific object authorization on events, datasets, artifacts, snapshots and cancellation. No cross-tenant cache visibility through user interfaces. Restrict audit access; sanitize internal diagnostics, no secrets in logs; user stdout treated as arbitrary untrusted bytes. Output displayed as plain text, no HTML/ANSI execution or control-message parsing. No untrusted model deserialization in application or worker supervisor.
- Validate generated files only after verified termination or immutable safe capture; no symlink traversal, devices, FIFOs, hardlink escapes or unsafe parser execution. Publish staged bytes atomically with authorized terminal result; reject stale uploads. Initial enabled file policy when artifact capability implemented: CSV attachment, PNG attachment and bounded safe raster preview after validation. CSV preview treats cells as text; warn about spreadsheet formulas on raw download. JSON/Parquet/XLSX/PDF/model binaries require explicit later allowlist and safe handling; HTML/SVG/executables/pickle/joblib not initially allowed. No inline active content, nosniff, safe Content-Disposition; separate/isolated preview origin and no credentials exposed. No automatic import into source or trusted model deployment. Storage and sandbox cleanup use trusted handles, never user-controlled locators.

This is a minimum requirement list, not a security assessment of Docker or any specific runtime. Phase 6 selects isolation approach (including stronger isolation if required), builds adversarial acceptance suite, tests host/tenant separation, resource enforcement, crash recovery and safe file handling. Phase 7 verifies immutable approved environment contents and dependency policy. Phase 8 validates supervision, fencing and service authentication end-to-end. Do not expose public arbitrary execution solely because schema tests pass.

## 8. Retention, storage pressure and idempotency

Proposed development/MVP policy, subject to deployment privacy/data licensing review before real multi-user service. Logs/public event replay retained 7 days after terminal; artifacts and execution result metadata retained 30 days after terminal; preserve immutable terminal summary, resultId and artifact availability during history retention, even if content expires/revokes. Snapshot/dataset pins retained for authorized active work and 30-day execution history where permitted, otherwise disclose unavailable; no promise of indefinite reproducibility. Keep active inputs until safe cleanup even on cancellation/worker loss. Project deletion must not change pinned bytes; access revocation or legal deletion may deny access/cancel execution and remove content under explicit policy. Retention is not authorization to retain personal data indefinitely; define deletion/legal handling before deployment. No rewriting financial outcome to represent content expiration.

Accepted idempotency mapping retained throughout active execution and at least 24 hours after terminal; recommended align with 30-day history if storage permits. Client documented retry window 24h from original submission; do not retry uncertain old intent blindly after window. Keep worker accepted report receipts throughout attempt and at least 24h after terminal, scoped to authenticated original worker; stale receipt replay never grants authority. Expiry/deletion of mappings or source bytes does not authorize replay of an old attempt. Rejected pre-admission intent not durably reserved. Reconciliation retains necessary evidence and reservations until verified resolution; retention jobs must not delete live lease/cleanup evidence. Expired events drop prefix only, explicit replay gap; expired content returns authorized 410 or concealed 404 where required.

MVP storage admission proposal: 256 MiB per-player source archive budget (project revision policy Phase 4), 512 MiB retained execution logs/artifacts per player, 2 GiB worker staged-input/cache budget initially; global storage capacity configured from measured disk and reserve, no unbounded queue/temporary files. Reserve worst-case retained output/artifact and metadata before admission (or equivalent guaranteed budget), release unused reservation after safe finalization. Research/Compute may need higher explicitly approved storage policies; fail if unavailable, do not silently truncate required control data. Dataset store separate and licensed; no per-player duplication in source archives. Delete expired/stale staged content using trusted references and bounded cleanup. If storage cannot satisfy mandatory metadata/control persistence, reject new admission or stop/reconcile active jobs safely; never fabricate durable success. Audit retention and user erasure policy explicitly decided in deployment phase, separate from ordinary research history.

## 9. Planned acceptance scenarios (not executed)

| ID | Test | Expected outcome |
| --- | --- | --- |
| QEC-S01 | Duplicate JSON keys, unknown fields, unsupported version | Safe 400 error, no job |
| QEC-S02 | Invalid authentication or another player's object | 401 or concealed 404, no information leak |
| QEC-S03 | Stale revision and same-key replay | Fresh intent conflicts; accepted same intent replays original |
| QEC-S04 | Reserved mode/disabled feature/profile | Explicit safe rejection; no silent fallback |
| QEC-S05 | Oversized body/parameters | Bounded rejection before execution |
| QEC-S06 | Concurrent admissions/claims exceed player/global limits | Atomic quotas, one active attempt per player |
| QEC-S07 | Missing compatible worker/global capacity | Bounded queue or 503; no unbounded allocation |
| QEC-S08 | Archive traversal/duplicate/symlink/expansion attack | Reject before launch; no outside writes |
| QEC-S09 | Snapshot/dataset/environment hash mismatch | Preparation FAILED; no Python launch |
| QEC-S10 | Dataset not authorized/licensed | No attachment/export; safe error |
| QEC-S11 | Attempt to write runtime/source/data mounts | Denied; no source mutation |
| QEC-S12 | Attempt to reach host/database/other sandbox/network | Isolation denies access |
| QEC-S13 | Unbounded memory allocation | Enforced ceiling; evidence-based failure, worker survives |
| QEC-S14 | Excessive threads/child processes | Enforced process/thread budget, no host exhaustion |
| QEC-S15 | Excessive CPU computation | CPU rate bound and wall deadline |
| QEC-S16 | Excessive writable bytes/inodes | Enforced quota, no worker disk exhaustion |
| QEC-S17 | Infinite sleep/loop, deadline exceeded | Whole sandbox terminated, TIMED_OUT after verification |
| QEC-S18 | Worker disconnect/crash/lease expiry | Local watchdog stops, fence/reconcile, no false terminal or duplicate launch |
| QEC-S19 | Cancellation racing with exit/timeout | First authoritative stop/terminal commit semantics preserved |
| QEC-S20 | Log flood and invalid UTF-8 | Bounded capture, explicit partial result, control lane unaffected |
| QEC-S21 | Python prints forged success/worker message | Plain untrusted output only |
| QEC-S22 | Malformed optional structured results | Explicit partial/unavailable, no fabricated metrics |
| QEC-S23 | Artifact symlink, excessive size, unsafe content | Omitted/rejected safely; no active preview |
| QEC-S24 | Stale worker reports or uploads after fencing | Reject; no public publication |
| QEC-S25 | Replay page exceeds bytes / retained prefix missing | Accurate cursor or explicit gap |
| QEC-S26 | Expired content, repeated authorized retrieval | Availability error without rewriting terminal state |
| QEC-S27 | Failed required finalization or uncertain cleanup | No success; reconciliation if uncertain |
| QEC-S28 | Runtime errors and secrets in internal exceptions | Safe bounded projection; internal details restricted |
| QEC-S29 | User-generated metric claiming trusted origin | Always USER_CODE; no Arena/accounting authority |
| QEC-S30 | Disabled datasets/artifacts with effective zero limits | No staging/publication; explicit unavailable capability |

## 10. Next checkpoint and limitations

3.7 implements JSON Schema 2020-12 under existing contracts directories, with canonical fixture examples aligned to all six specifications (including 3.4 lease extensions and this resolved limits table). Prefer strict discriminated envelopes and reusable definitions; schema alone cannot enforce authorization, duplicate-key detection, UTF-8 byte budgets, transitions, idempotency, quotas, artifact integrity or isolation. 3.8 builds structural and semantic compatibility tests and a traceability matrix; runtime/security acceptance remains in Phases 4–9. Review numeric ranges and field names across documents before freeze; distinguish illustrative earlier examples from final fixtures. Decisions introduced here: proposed Standard/Research/Compute profiles, finite ingress/egress limits, public error vocabulary and HTTP mapping, quota and lease defaults, retention targets, CSV/PNG-first allowlist and production security gate. Hardware sizing, exact isolation mechanism, provider licensing, storage backend, transport, environment versions and legal retention remain open. All values are configurable policy proposals, not performance guarantees. No API, runner, sandbox, frontend or schema implementation was performed in this checkpoint.
