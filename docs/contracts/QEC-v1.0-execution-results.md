# QuantDesk Execution Contract (QEC) v1.0 — Execution events, results and artifacts

**Checkpoint:** 3.5 · **Status:** Draft for shared review; not a frozen wire contract  
**Date:** 2026-11-30 · **Implementation lead:** Developer 1 (M03/M05)  
**Prerequisites:** QEC-v1.0-architecture.md, QEC-v1.0-execution-modes.md, QEC-v1.0-execution-request.md, QEC-v1.0-execution-lifecycle.md

## 1. Scope and authority

Define finite batch execution outputs, delivery, persistence, provenance and frontend projections. SCRIPT is the first implemented mode, requiring only approved CPython, captured process output, supervision and cancellation. File artifacts and structured results are independent capabilities, disabled until implemented and validated. All five recognized modes use the same envelope; reserved modes are not enabled by this document. An ordinary Python file requires no QuantDesk SDK. The optional `quantdesk_sdk` will provide convenience helpers, not a required base class or execution language.

The application owns durable state and public sequence assignment. The authenticated Rust runner is a trusted observer of process execution, not a financial calculation authority. Python source, stdout/stderr, structured submissions, reported progress, generated files, model binaries and chart contents are untrusted. Even a schema-valid user metric is not a trusted engine result. M01 data provenance, managed engine results and competition validation remain separate authenticated service responsibilities. No research result updates matching, settlement, portfolio or Arena state. Never interpret stdout, a filename or an SDK payload as a lifecycle command.

Use 3.3 conventions: strict UTF-8 JSON, camelCase, version `1.0`, uppercase enums, bounded opaque IDs, UTC RFC 3339 timestamps, safe JSON integers, SHA-256 prefixed lowercase digests, explicit units, optional properties omitted, no nonfinite numbers or duplicate keys. Exact financial values are documented decimal strings, not generic floating-point monetary amounts. All new field names and discriminator values are proposed for 3.7.

## 2. Trusted worker reports and public events

Separate `ResearchExecutionWorkerReport` (internal authenticated delivery) from `ResearchExecutionEvent` (authorized public projection). Internal report envelope: contractVersion, reportId, executionId, attemptId, fenceGeneration, reportSequence (positive safe integer starting at 1 per attempt), type, payload; optional observedAt is advisory supervisor time, not authoritative race precedence. Service identity supplies worker binding; no ID is a credential. All sequenced reports share one serialized producer order, including observations and terminal proposal. Heartbeats, claim, stop acknowledgment and binary staging use separate bounded service operations. Terminal proposal uses the same report identity and sequence rules. No runner DB writes. API checks attempt authority and expected sequence before accepting a new report; exact same report ID and canonical payload is idempotent (including authorized replay of accepted terminal proposal); conflicting reuse rejected. A gap returns expected sequence, without advancing; worker retries retained required reports or triggers reconciliation. A fenced worker cannot publish new data or change state. Existing exact receipts may be returned only to the authenticated original sender and do not restore authority. Recovery uses independent trusted authority per 3.4.

Report kinds are proposed: PROCESS_STARTED, PROCESS_EXITED, STOP_OBSERVED, STDOUT, STDERR, PROGRESS, DIAGNOSTIC, OUTPUT_TRUNCATED, FINALIZATION_OBSERVED, TERMINAL_PROPOSAL. Process and finalization observations require trusted supervisor evidence; user output can only enter user-output kinds. A worker report may produce zero or more public events. Terminal proposal is a structured internal report and not a public event. Report limits and retry window in 3.6. Runner serializes and chunks logs with bounded buffering, backpressure and a reserved control capacity so log spam cannot block safety enforcement. If durable delivery of mandatory control evidence fails, stop/reconcile; never manufacture success. Optional output loss must be disclosed.

Public event fields: contractVersion, executionId, eventSequence, occurredAt (API-assigned UTC commit timestamp), type, payload. eventSequence is positive, contiguous over committed externally visible events, starts at 1 (QUEUED), independent of stateRevision. Persist state mutation and events atomically or via equivalent durable projection/outbox. No worker credentials, IDs, fencing, raw report, locators, or internal exception details in public events. Use explicit discriminated payload schemas; do not accept arbitrary JSON as a control message.

| Public type | Payload | Authority and behavior |
| --- | --- | --- |
| STATE_CHANGED | state, stateRevision; optional stopReason | API-authoritative lifecycle transition; first event QUEUED; terminal state uses EXECUTION_COMPLETED instead |
| STDOUT / STDERR | text | Untrusted text captured by supervisor; exact channel preserved; no lifecycle meaning |
| PROGRESS | fraction (finite 0..1), optional message | User-reported advisory progress; no inferred percentage, may reset or regress; not proof of completion |
| DIAGNOSTIC | diagnostic | Validated diagnostic projection; user-reported or supervisor-derived as identified below |
| OUTPUT_TRUNCATED | channel (STDOUT, STDERR, COMBINED, STRUCTURED, ARTIFACTS), reason | Supervisor/API reports omitted content; emit at most once per channel/reason per attempt |
| RESULT_AVAILABLE | resultId | API only, committed final result now readable; not an independent success signal |
| EXECUTION_COMPLETED | state (terminal), stateRevision, resultId, completedAt | API only, final authoritative event; no subsequent normal execution events |

Public event example:

```json
{
  "contractVersion": "1.0",
  "executionId": "execution-001",
  "eventSequence": 5,
  "occurredAt": "2026-11-30T17:00:04Z",
  "type": "STDOUT",
  "payload": {"text": "Calculating option prices...\n"}
}
```

STDOUT and STDERR order within each captured stream is preserved. Interleaving between streams reflects observation/commit order, not a guarantee of exact process-level chronology. Capture bytes under combined `maxOutputBytes` from 3.3; decode UTF-8 incrementally with replacement for malformed sequences and count source bytes before decoding, also bound encoded transport size. UI renders text as escaped plain text, strips or safely represents control characters; no HTML or active terminal emulation. Buffer and chunk under explicit limits, avoid splitting Unicode code points, preserve line breaks and do not promise line-based events. When capture budget exhausted, continue draining/discarding safely until stop/exit (or stop if enforced policy requires); truncation alone need not fail a computation. Emit bounded truncation metadata without relying on user messages. Output data retention and all numeric limits 3.6.

## 3. Replay and frontend projection

Public REST is the initial application interface; route names provisional: GET /api/research/executions/{executionId}, GET /api/research/executions/{executionId}/events?afterSequence=0&limit=100, GET /api/research/executions/{executionId}/result, GET /api/research/executions/{executionId}/artifacts/{artifactId}/content. Authorize ownership/current policy on every request; no direct frontend-to-runner access. For paginated events response include contractVersion, executionId, events, earliestAvailableSequence (first retained sequence or latest+1 if none), latestSequence (committed high-water mark), nextAfterSequence (last returned sequence or requested cursor when no events), hasMore. Read in consistent boundary; request `afterSequence` exclusive. Never silently advance a cursor over omitted events. Cursor beyond high-water mark rejects; cursor before earliest-1 returns explicit replay-gap/resync response (error mapping 3.6), not fake replay. Retention only drops prefix of replay stream; terminal status/result independent of event retention. A fresh subscriber can request retained suffix and show earlier output unavailable. A snapshot status response includes latestEventSequence consistently with state; do not skip unconsumed log events merely because a status snapshot arrived. Fetch result after terminal even if RESULT_AVAILABLE was missed; polling is enough initially, SignalR later sends notifications or ordered events and clients use same cursor/recovery rules. Network reconnect does not cancel the job. Deduplicate by executionId/eventSequence; stale state revisions cannot regress displayed state. Keep different executions isolated; display logs and artifacts only for selected run. Do not show fake progress if unavailable. Public status includes fields specified in 3.4 and resultId only on terminal acceptance. Before then result retrieval returns explicit not-ready response; expired/deleted output distinct from not-ready or empty. Terminal status persists independently of content retention under policy.

## 4. Terminal result envelope

`ResearchExecutionResult` is committed by API, not written directly by Python. Every admitted execution that reaches terminal state has one immutable result envelope, including queued cancellation or expiry where Python never launched. While RECONCILING remains unresolved, do not publish terminal result. Persist result and public terminal state, optional RESULT_AVAILABLE, then EXECUTION_COMPLETED atomically per 3.4. A completion retry returns original result receipt. Output collections may be partial on failure/cancel/timeout, subject to policy and verified safe collection; uncertain/unverified bytes are never published. Any correction after terminal must be a separate audited operation or new execution, not silently rewritten outcome. Retention may remove content and expose availability separately without changing outcome.

| Required field | Meaning |
| --- | --- |
| contractVersion, resultId, executionId | API identity; one result per terminal execution |
| state | SUCCEEDED, FAILED, CANCELLED, TIMED_OUT only |
| submittedAt, completedAt | API timestamps; completedAt = terminal acceptance |
| process | launched (boolean); optional startedAt, exitedAt, exitCode (signed bounded integer), terminationSignal (bounded string); absence means unknown/not applicable |
| output | capture summary per stream and combined status; event history separate |
| diagnostics | bounded array (may be empty) |
| structuredResults | capability/collection status, metrics, table and chart descriptors (arrays may be empty) |
| artifacts | capability/collection status and bounded manifest entries (may be empty) |
| resourceUsage | measured values when available; empty object if no measurements |
| reproducibility | safe resolved input identity and runtime provenance |

Optional `stopReason` must match latched reason; optional `error` uses 3.6 error schema (required on FAILED; cancellation/timeout reason mandatory). StopReason mapping and precedence follow 3.4. Process fields come from trusted supervisor, not user payloads. launched=false excludes startedAt, exitedAt, exitCode and signal. Do not fabricate zero exit code or zero measurements. SUCCEEDED requires verified successful process exit and required finalization without accepted stop. A successful process may still have partial optional output; required finalization/integrity failure prevents success. Only trusted evidence determines outcome. Signed exit code and signal semantics depend on runtime; no exit code requirement if terminated by signal. Resource measurements optional: wallTimeMs (monotonic elapsed from launch to exit), cpuTimeMs (aggregate sandbox CPU time), peakMemoryBytes, peakWritableBytes; measurement source/scope defined with supervisor implementation; timestamps not used to calculate enforced time. Distinguish no launch, missing measurements and actual zero. Capture total resource enforcement and cleanup independently of user output.

Output capture summary has `status` (COMPLETE, PARTIAL, UNAVAILABLE, NOT_APPLICABLE) and optional reason (required for PARTIAL/UNAVAILABLE), `stdout` and `stderr` each with capturedBytes and optional discardedBytes (only if measured); total capturedBytes across streams <= maxOutputBytes. COMPLETE means captured process streams under policy without known loss, not infinite retention. NOT_APPLICABLE when never launched. Public availability can later reflect log expiration separately. Structured/artifact collections use status DISABLED, NOT_APPLICABLE, COMPLETE, PARTIAL, UNAVAILABLE; COMPLETE with empty entries means enabled, collected and none produced. Disabled features have empty entries, never pretend results exist. Collection status and reason must agree; unverified artifacts omitted. Exact reason taxonomy in 3.6. Optional output truncation can be nonfatal; missing required output for an enabled managed mode fails explicitly once mode-specific rules defined.

Reproducibility contains mode, projectId, revisionId, snapshotId, archiveDigest, entryPointFileId, entryPointPath; environmentId/version/digest/pythonVersion; profileId/policyVersion and resolved limits; exact normalized parameters (subject to access policy; no secrets allowed); dataset identities, versions, alias, format, contentDigest, schemaRef, provenanceRef (safe logical IDs only), optional runnerVersion/sdkVersion when observed. Never expose internal archiveRef/contentRef, service credentials or host paths. Record seeds as parameters when applicable. Dynamic SDK access is deferred; when enabled record resolved query provenance, versions and digests, not merely a URL. Controlled inputs do not guarantee deterministic arbitrary Python calculations.

## 5. Structured results and diagnostics

When `structured-results` capability enabled, Python may submit a bounded separate data-only document (proposed `/outputs/quantdesk-results.json`, reserved control filename; collected after process termination; not an ordinary downloadable artifact by default). SDK convenience helper can serialize it; ordinary Python JSON writing also supported. No stdout magic prefix, executable deserialization or trust escalation. User process can fabricate document; it remains USER_CODE. Trusted supervisor validates bytes/schema and passes safe structured data; API assigns origin from authenticated producer boundary, never trusts origin supplied by Python. A malformed optional document produces a diagnostic and partial/unavailable collection, not fabricated values; do not allow invalid structured data to prevent safe termination/cleanup. Exact file framing and size quotas 3.6/8. User progress is reserved until a distinct bounded channel implemented; final JSON file is not a live progress mechanism. First runtime only captures process output; no SDK or structured file required.

`Metric`: metricId (unique in result), name (bounded display label), value (finite JSON number or documented decimal string), unit (explicit string e.g. `ratio`, `percent`, `USD`, `days`), origin (USER_CODE for user output; future authenticated ENGINE only via separately specified integration); optional currency for monetary values (ISO 4217, validated against unit); optional description. Percent vs ratio never inferred from label. Exact decimal strings and units validated per 3.6/3.7. Generic user metrics not financially validated merely because numeric. Repeated labels allowed, IDs unique; duplicate IDs invalid. Examples:

```json
{
  "metrics": [
    {"metricId": "sharpe", "name": "Sharpe ratio", "value": 1.24, "unit": "ratio", "origin": "USER_CODE"},
    {"metricId": "annual-return", "name": "Annual return", "value": 12.6, "unit": "percent", "origin": "USER_CODE"},
    {"metricId": "pnl", "name": "Simulated P&L", "value": "1245.75", "unit": "USD", "currency": "USD", "origin": "USER_CODE"}
  ]
}
```

Illustrative normalized API metric fragment, not raw Python input; origin assigned by trusted boundary. `TableDescriptor`: tableId, name, artifactId (published CSV/Parquet artifact in same result), optional rowCount, optional bounded column descriptors (name, logicalType, optional unit/currency). Counts/columns unverified if user-declared; distinguish claimed from verified metadata, or omit unverified counts from public projection. No full inline datasets in result. `ChartDescriptor`: chartId, name, artifactId (same result; initially approved raster PNG), optional description. No executable chart scripts or arbitrary HTML. Structured tables/charts require artifact capability and accepted file; dangling reference rejected/diagnosed, never path-based public download. Rich declarative plotting schema deferred. All structured content safely escaped. Table preview bounded, explicit schema/format validation, no spreadsheet formula evaluation. CSV download preserves raw bytes, warn that untrusted cells may execute formulas in spreadsheet software; any sanitized export is a distinct derived artifact.

`Diagnostic`: diagnosticId, severity (INFO, WARNING, ERROR), code (stable category; 3.6), message (bounded safe text), origin (USER_CODE, SUPERVISOR, APPLICATION), optional location {path, line, column?}; line/column positive 1-based safe integers. Location only relative case-preserving path in executed snapshot; verify against snapshot and strip host paths from trusted diagnostic metadata. User traceback text remains untrusted (may contain arbitrary text); redact internal secrets from supervisor-generated messages, not promise arbitrary user data redaction. Structured traceback parsing optional and never authoritative; a plain stderr warning alone does not imply failure. UI Problems navigation resolves snapshot and only jumps to live editor if same revision/file still matches; otherwise show executed path/revision, do not pretend latest source line is exact. A syntax error is runtime failure unless separately validated before launch. Error codes and safe details in 3.6.

## 6. File artifacts and safe publication

File-artifacts capability enables collection of ordinary generated files, without SDK dependency. Read-only `/workspace`, `/datasets`, `/inputs`; writable bounded `/outputs` and `/scratch`. Only regular files under /outputs eligible; /scratch never published automatically. No automatic import into source project, no overwrite of dataset or source, no recursive archive expansion. Collect after verified process-tree termination (or equivalent immutable safely captured snapshot), not while untrusted process can mutate paths. Use safe directory-relative non-following traversal and race-resistant file handles, validate path/size/type/count, reject symlinks, hardlinks escaping policy (MVP reject multiply-linked files), special devices, FIFOs, sockets, path traversal, absolute paths, NUL, ambiguous case collisions and unsupported names. No following user-provided locators. Validate actual bytes/digest using bounded reads, distinguish claimed media type from verified type; extensions are not security proof. Per-file and aggregate limits, archive expansion and preview policy in 3.6. If a file is invalid/over budget, omit or reject as policy dictates, record bounded diagnostic, mark PARTIAL/UNAVAILABLE; never silently publish corrupted or truncated file bytes as complete. No execution of model pickle/joblib or other user artifacts in trusted API. Download of model/binary artifacts allowed only if explicit format policy enables, as untrusted attachment; no automatic import/training/deployment. Initially PNG preview and CSV download are recommended first features; Parquet/JSON/Excel/model support capability/policy-gated. SVG/HTML and executable content no inline rendering; deny unless explicit safe attachment policy. No public artifact URL or permanent bearer link.

Artifact manifest entry: artifactId (server assigned opaque ID), relativePath (normalized path under /outputs), displayName (safe basename), mediaType (server determined; fallback application/octet-stream only if policy permits), sizeBytes, contentDigest, origin (USER_CODE or future authenticated ENGINE), createdAt (API/supervisor recorded collection timestamp; not user mtime). Internal manifest additionally carries attempt-scoped storageRef, not public. Artifact IDs unique, relative paths unique within manifest, aggregate bytes/count <= resolved limits. Each entry references exactly collected bytes; entire file or none. Staged bytes inaccessible to player until API validates attempt, manifest, content and terminal outcome. Publication atomic with final result; stale attempt upload never becomes visible, recovery publication only by verified trusted authority. Failed/cancelled/timed-out output may be published as partial result if safe verified and policy permits, with terminal state explicit. A fully collected file in failed run is still a complete file, not proof of successful computation. Storage backend (object store, private filesystem or DB for small data), retention, deletion, authorization and cleanup policy finalized in 3.6/4/8; no storage technology selected here. Artifact download authorizes execution and artifact membership on every access, uses safe Content-Disposition attachment and nosniff; safe preview uses isolated bounded parser and content allowlist. No raw local filesystem or arbitrary remote URL. Retention after terminal does not rewrite historical manifest; separate availability metadata reports available/expired/revoked. Data licensing applies to exports and derived outputs as defined by M01; no arbitrary provider-data redistribution entitlement.

Example public manifest entry (illustrative IDs/digest, not actual file):

```json
{
  "artifactId": "artifact-001",
  "relativePath": "calculated_returns.csv",
  "displayName": "calculated_returns.csv",
  "mediaType": "text/csv",
  "sizeBytes": 2048,
  "contentDigest": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  "origin": "USER_CODE",
  "createdAt": "2026-11-30T17:00:05Z"
}
```

## 7. Python and SDK usage (illustrative future interfaces)

First SCRIPT milestone uses standard library print; no artifact generation capability assumed. Later with file-artifacts enabled, user can use `csv` from the standard library, or approved pandas, matplotlib, etc. to write /outputs. Dataset staging is a separate capability. Example with approved pandas and an attached dataset:

```python
import pandas as pd

prices = pd.read_parquet('/datasets/equity_prices.parquet')
prices['return'] = prices.groupby('symbol')['close'].pct_change()
prices.to_csv('/outputs/calculated_returns.csv', index=False)
print('Export complete')
```

User owns algorithm, data ordering and correctness. M01 schema and dependencies remain to be selected; sort explicitly when computing ordered returns in real research. SDK may offer `results.metric(...)`, `results.table(...)`, `results.chart(...)` and `results.flush()` helpers; API not implemented/frozen, helpers merely serialize validated bounded user output document, do not publish artifacts or change trusted state. A chart saved via matplotlib is a normal file artifact; structured descriptor optional. No requirement to install packages or call SDK for simple scripts. Separate future SDK market-data gateway recorded in 3.3; no general network or direct database access.

## 8. Existing Research Studio panels

| Panel | Future authoritative data source |
| --- | --- |
| Output | Ordered stdout/stderr events with supervisor status labels, truncation and replay-gap markers |
| Problems | Safe diagnostics; source snapshot identity and location when available |
| Results | Terminal result summary, provenance, metrics, tables/chart previews and downloadable artifact manifest; mark user-generated and partial/expired |
| Runs | Durable execution records/stateRevision and latest state; selected run controls all panels |

Run and Stop remain as designed in 3.4. No simulated success, fake metrics or fake data. Clear view action does not delete persistent events. No auto-open or auto-execute generated file; explicit user action and safe preview. Source-only archive remains unchanged; attached datasets read-only, outputs live in execution storage. Optional explicit future import/reuse requires authorization, quotas and distinct versioned reference, not automatic source mutation. No frontend changes in checkpoint 3.5.

## 9. Planned acceptance scenarios (not executed)

| ID | Scenario | Expected result |
| --- | --- | --- |
| QEC-O01 | Standard library script, no SDK | stdout captured, successful terminal result without mandatory metrics/artifacts |
| QEC-O02 | Independent stdout and stderr | Preserve each channel; stderr alone not failure |
| QEC-O03 | User prints fake status JSON or HTML | Plain untrusted text; no state mutation or HTML execution |
| QEC-O04 | Output budget exceeded | Bounded capture, explicit truncation, continued draining/stop by policy |
| QEC-O05 | Invalid UTF-8 / chunk boundary | Safe decoding and bounded wire bytes |
| QEC-O06 | Duplicate report and sequence gap | Idempotent receipt or expected-sequence rejection, no duplicate event |
| QEC-O07 | Fenced worker sends logs or result | Reject new publication |
| QEC-O08 | Reconnect with valid cursor | Ordered replay without duplicates or state regression |
| QEC-O09 | Cursor predates retention | Explicit gap, recover current status/retained suffix |
| QEC-O10 | Queued cancellation, never launched | Terminal envelope, no invented exit code or measurements |
| QEC-O11 | Runtime exception | FAILED with safe diagnostics; source snapshot retained by policy |
| QEC-O12 | Disabled output features | Distinct DISABLED status; no fake artifacts |
| QEC-O13 | Enabled feature produces no files | COMPLETE empty manifest, distinct from disabled |
| QEC-O14 | User exports CSV | Whole bounded file, digest verified, authorized publication |
| QEC-O15 | Symlink/traversal/special file | Never escape output directory or publish unsafe entry |
| QEC-O16 | File/count/aggregate limits exceeded | Omit invalid file(s) with disclosed partial status; no partial bytes presented as complete |
| QEC-O17 | Malformed structured result / NaN | Safe diagnostic; no invalid metrics or control mutation |
| QEC-O18 | User forges ENGINE origin | Reject or normalize to USER_CODE; no financial authority |
| QEC-O19 | Table/chart refers to missing artifact | No dangling usable descriptor; explicit diagnostic |
| QEC-O20 | Model/HTML malicious contents | No trusted deserialization or active preview |
| QEC-O21 | Cross-owner result/artifact/event access | Deny regardless of guessed IDs |
| QEC-O22 | Cancelled execution has verified files | Publish only if policy allows; clearly cancelled/partial as applicable |
| QEC-O23 | Terminal commit response lost | Same result receipt, one terminal event, no duplicate publication |
| QEC-O24 | Artifact expired after completion | Explicit unavailable content; terminal outcome unchanged |
| QEC-O25 | Source edited after run | Diagnostic uses executed revision; no misleading line navigation |
| QEC-O26 | Worker crash leaves staged artifacts | Inaccessible until independently verified recovery or cleanup |
| QEC-O27 | Process tries to modify attached dataset | Read-only staging; original data and source archive unchanged |
| QEC-O28 | Progress absent or resets | Advisory display, no fake percentage or lifecycle transition |

Traceability: QEC-R04/R05/R07/R08/R09/R10/R11/R12, QEC-M07, QEC-S14/S16/S18, QEC-L16/L17/L18/L20/L21. Actual runtime, browser security, artifact extraction and isolation tests belong to phases 6/8/9. Schema and semantic fixtures in 3.7–3.8. None executed by this documentation checkpoint.

## 10. Open decisions and next checkpoint

3.6 defines error taxonomy, error projection and HTTP mapping, finite bounds (log chunks, total bytes, event/report rates, structured documents, metric counts, artifacts, paths, replay pages, buffer limits, storage and retention), resource profiles, lease/deadline defaults, preview/format policy and quota enforcement. 3.7 implements strict JSON Schema 2020-12 in existing directories; 3.8 validates structural and semantic cross-language compatibility. 3.9 jointly reviews/finalizes wire names and contract. Proposed choices in this checkpoint: distinct internal/public envelopes, API event ordering, REST cursor replay, immutable terminal result envelope, separate optional structured JSON file and artifact references rather than embedding big tables, artifact publication only after verified terminal acceptance, and safe CSV/PNG-first feature rollout. No SDK, artifact store, API routes, sandbox or UI integration implemented. Exact storage, serialization canonicalization, error reason enums, runtime versions, quotas and retention remain open. No security or runtime claims beyond design intent.
