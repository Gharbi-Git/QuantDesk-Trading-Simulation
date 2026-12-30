# QuantDesk Execution Contract (QEC) v1.0 — Architecture and requirements

**Checkpoint:** 3.1 · **Status:** Draft for review (not a frozen wire contract)  
**Date:** 2026-11-30 · **Implementation lead:** Developer 1 (M03/M05)  
**Repository baseline:** `b3eea1c` (Research Studio stabilization merged)

## 1. Purpose and scope

QEC standardizes managed quantitative execution between Research Studio, the ASP.NET Core application, the Rust Strategy Runner and the Python runtime. It defines the meaning of requests, authorized jobs, execution lifecycle, events, results, diagnostics and artifacts independently of the transport. The contract is a shared cross-module interface: agree and review changes before consumers implement them independently.

Initial scope is isolated batch execution of an ordinary Python file from a research project. The contract will accommodate `SCRIPT`, `RESEARCH`, `MODEL`, `BACKTEST` and `SIMULATION` workloads, with only `SCRIPT` initially executable. Other modes must be explicitly gated by runtime capabilities. Event-driven strategy sessions, live paper trading and competition scoring have separate lifecycle and authority requirements and are deferred. All financial operations in QuantDesk are simulated; QEC batch execution does not place orders or mutate authoritative trading balances.

The existing `quantdesk_sdk` package remains the Python SDK name. Ordinary Python scripts must work without importing it. No interactive terminal, arbitrary command shell, arbitrary package installation, arbitrary user-provided container images, or interactive collaborative editing is part of this phase.

## 2. Existing repository conventions

The repository scaffold assigns M03 Strategy Registry and M05 Strategy Runner/Paper Trading to Developer 1. Shared contracts and integration are jointly reviewed. Existing `contracts/README.md` requires agreed IDs, units, currencies, UTC timestamps, money precision, event sequencing, versioning, idempotency and errors. `docs/architecture/module-boundaries.md` states that modules use explicit application interfaces or documented events, the trusted Rust runner has no direct DB access, market snapshots carry provenance, and deterministic replay is expected for controlled inputs and model versions.

The archived runner is a Cargo/Tokio bootstrap using Serde and Serde JSON. Its Docker image contains the runner binary, not a functioning sandbox infrastructure. The archived Python SDK is a scaffold requiring Python >=3.11; this does not select an actual approved runtime version. These observations are from the earlier repository archive and should be checked against the current checkout before implementing schemas or runtime code.

## 3. Components and authority

| Component | Responsibility | Explicit exclusions |
| --- | --- | --- |
| React Research Studio | Collect user intent, display execution state/output, request cancellation | Cannot authorize jobs, choose arbitrary runtime images, assign ownership or limits |
| ASP.NET Core / Strategy Registry | Authenticate using existing Keycloak integration, authorize project/data access, resolve workspace and runtime references, persist jobs and snapshots, expose status/results | Does not execute arbitrary Python in the application process |
| PostgreSQL | Authoritative project metadata, compressed source archives, immutable snapshot references, execution metadata and durable history | Never directly exposed to browser, runner or user code |
| Rust Strategy Runner | Receive authorized jobs, verify staged inputs, supervise isolated execution, enforce lifecycle, collect output, report events/results, clean up | No direct DB access, no Python interpretation, no trading/accounting authority |
| Private Linux execution worker | Provide per-job isolation, resource enforcement, restricted filesystem/network, runtime image control | No host or other tenant access for user processes |
| CPython / `quantdesk_sdk` | Execute user algorithms; optional controlled research APIs and structured output | Cannot confer trust on user-generated metrics, bypass policy or access host credentials |
| Quantitative services and C++ engines | Later authorized market-data, pricing, risk and replay capabilities | No implicit access from sandbox |
| Matching, Portfolio and Arena | Own matching, reservations, settlement and authoritative competition outcomes | User-submitted research results do not override these modules |

The API owns durable state. The runner is a trusted service acting on a bounded job authorization. The sandbox and everything emitted by its user process are untrusted. Service authentication and artifact transfer mechanism are implementation decisions for later phases. The browser never connects directly to the runner. The runner accesses authorized source/data through service-mediated interfaces, not database credentials.

## 4. Logical execution path

1. User submits project, entry point and optional settings from the authenticated Research Studio.
2. API validates identity, ownership, entry point, revision, capability, quotas and inputs. It resolves the approved environment and resource policy. Invalid submissions are rejected without launching user code.
3. API binds the accepted job to an immutable snapshot and persists its execution ID, resolved specification and status. Source archive integrity and path validity are verified before staging.
4. A trusted runner claims the authorized job via an authenticated service interface. Claiming, lease ownership and attempt fencing must prevent concurrent authoritative completion by multiple workers.
5. Runner stages immutable source and authorized input data, starts a per-job isolated CPython process, enforces limits, captures bounded output and monitors cancellation/timeouts.
6. Runner reports events and a terminal outcome. The API validates the producer/attempt, persists the outcome, exposes authorized results and handles retries/reconciliation. Cleanup must occur on success, failure, cancellation, timeout and worker recovery.

The execution snapshot is not a mutable IDE workspace. Editing a file after submission must not change an accepted job. Output artifacts are separate from source archives. No automatic import of generated files into the source tree is implied.

## 5. Contract boundary and data ownership

Define separate public submission and internal authorized job schemas. These are conceptual field groups, not final property names.

| Category | Submission (untrusted intent) | Authorized job (resolved by API) |
| --- | --- | --- |
| Source | Project reference, stable entry-point file ID, expected saved revision | Project/snapshot/revision IDs, normalized relative entry-point path, archive digest/reference |
| Mode | Requested mode | Supported and authorized mode |
| Environment | Approved profile reference or omitted for default | Exact immutable environment reference and digest |
| Parameters | Optional structured values | Validated, bounded values |
| Data | Optional dataset selections | Authorized immutable dataset references and digests/provenance |
| Resources | Profile reference or omitted for default | Resolved policy version and limits |
| Identity | Authenticated session; no trusted ownership fields in body | API-assigned owner/tenant context, execution ID, attempt ID |
| Timing | None authoritative | UTC timestamps, deadlines and policy |

A public request must not contain arbitrary executable commands, host paths, arbitrary image tags, credentials, or client-assigned trusted resource limits. The API must validate authorization even if the request passes JSON Schema validation. Defaults are resolved and recorded rather than silently changing the meaning of a historical job. Submission idempotency is scoped to authenticated owner and request intent; same key with a different payload must not silently reuse a job. Exact keys and API status mappings are specified in 3.3–3.4.

## 6. Execution modes and capabilities

| Mode | Meaning | Initial availability |
| --- | --- | --- |
| SCRIPT | Execute a selected Python file and capture output | First runtime milestone |
| RESEARCH | Quantitative experiments/statistical analysis | Reserved; disabled until supported |
| MODEL | Train or evaluate models | Reserved; disabled until supported |
| BACKTEST | Historical strategy evaluation | Reserved; later engine integration |
| SIMULATION | Stochastic or scenario simulation | Reserved; later integration |

Modes are semantic workload categories, not arbitrary privileges. A mode must never enable unrestricted networking or resource access. A SCRIPT can perform normal local calculations using approved libraries; its results are not authoritative engine backtests or model evaluations. The runtime capability registry must reject unsupported requested modes explicitly. Event-driven/paper-trading protocols will be designed separately rather than overloading a finite batch job.

## 7. Lifecycle and delivery requirements

Proposed batch states: `SUBMITTED`, `VALIDATING`, `QUEUED`, `PREPARING`, `RUNNING`, `SUCCEEDED`, `FAILED`, `CANCELLED`, `TIMED_OUT`. Pre-admission rejection may be represented by an API error without a persisted job; validation of an admitted job may fail before execution. Exact transition table, cancellation acknowledgment, deadline semantics and terminal-outcome precedence are specified in 3.4.

Cancellation is a request, not proof of termination. The system must not report cancellation as completed while the process can still run. The supervisor must stop the entire execution process tree and clean resources. If worker state is uncertain, reconcile before assigning a final outcome or permitting unsafe retry. Terminal outcomes are immutable after authoritative acceptance. Duplicate/out-of-order deliveries must not corrupt state; events use per-execution sequencing and attempt fencing. Transport delivery need not be exactly-once; persistence and consumers must be idempotent.

## 8. Outputs, errors and reproducibility

Every accepted execution exposes a standard record: execution identity, lifecycle status, timestamps, resolved input references, final outcome, and available diagnostic/resource metadata. Output categories are optional as applicable: bounded stdout/stderr, structured metrics, tables, charts, file artifact manifest and diagnostics. User output must not be interpreted as trusted supervisor events. Structured SDK output must use a bounded, validated channel distinct from ordinary stdout/stderr or an explicitly framed and authenticated producer boundary; exact mechanism is deferred.

Artifacts are untrusted bytes. Validate paths, allowed media types, sizes, ownership and content handling; serve them without executing active content in the app origin. Logs and errors must not expose credentials, absolute host paths or raw internal exception details. Error codes must be machine-readable, with safe user-facing messages and separate internal diagnostics. Resource truncation must be explicit rather than silently implying completeness.

Record source digest, immutable environment version/digest, resolved dataset versions/provenance, normalized parameters, relevant seed (if supplied), contract version and runner/runtime versions. This enables repeatable experiments; it does not guarantee bitwise reproducibility of arbitrary user Python, nondeterministic libraries, parallel computations or hardware-dependent numerical code. Deterministic engine replay must be tested under controlled assumptions. Financial amounts requiring exactness use explicitly specified precision and units; scientific metrics may use finite floating-point numbers. Missing/non-finite values require explicit representation rather than invalid JSON NaN/Infinity tokens.

## 9. Isolation and resource policy requirements

Before unrestricted user-authored scripts are enabled, a sandbox threat model and acceptance tests are mandatory. Proposed baseline: one isolated sandbox per execution on a private Linux worker; non-root user, read-only runtime/source/input mounts, bounded writable scratch/output, no privileged container, no Docker socket, no host mounts or credentials, default-deny network, restricted capabilities/system calls, CPU/memory/process/time/disk/output limits, per-user admission quotas and cleanup. User code must not reach other tenants, the host or unrestricted service endpoints. An OCI container by itself is not sufficient evidence of safe isolation. Phase 6 selects and validates the actual isolation mechanism and worker deployment; production exposure depends on passing those tests.

Approved Python environments are immutable and identified by digest or equivalent immutable version. Dependency declarations are not permission to install packages at run time. The API resolves an approved environment whose contents satisfy the allowed manifest or returns a clear error. Do not allow arbitrary image references, package downloads or secrets in source archives. Archive handling must reject path traversal, absolute paths, symlinks or other unsupported entry types, duplicate/conflicting paths and excessive decompression sizes. Concrete profiles and limits are deliberately not fixed until 3.6/6/7.

## 10. Contract organization and naming

Reuse existing paths:

- `docs/contracts/`: normative architecture and later detailed specification.
- `contracts/conventions/`: shared serialization and evolution rules.
- `contracts/json-schema/strategy/v1/`: QEC domain/internal schemas, using `research-execution-` names to avoid ambiguity.
- `contracts/json-schema/api/v1/`: public research-execution submission/status schemas.
- `contracts/fixtures/executions/`: valid/invalid QEC fixtures (use a distinct research subdirectory or prefix).
- `tests/contracts/`: schema and semantic compatibility tests.
- `contracts/proto/quantdesk/v1/`: reserved for transport-specific definitions; no protobuf implementation in this checkpoint.

Use distinct `ResearchExecution...` names rather than repurposing the shared trading `ExecutionEvent` concept. Version the wire contract independently from app, SDK and runner versions. Propose JSON Schema 2020-12, UTF-8 JSON, UTC RFC 3339 timestamps, explicit units, canonical enum values and clear required/optional/null semantics. Exact ID formats, wire property names, numeric representation, compatibility policy and schema IDs are finalized in later 3.x checkpoints. JSON Schema checks structure; authorization, state transitions, idempotency, resource policy and cross-field invariants require semantic validation. REST/gRPC/SignalR are candidate adapters, not mandatory transport decisions in 3.1.

## 11. Acceptance and traceability

| ID | Acceptance requirement | Planned verification |
| --- | --- | --- |
| QEC-R01 | Separate public submission and authorized job | Schema fixtures, API authorization tests |
| QEC-R02 | Immutable snapshot binding | Modify source after submission; original job unchanged |
| QEC-R03 | Unsupported modes rejected | Capability tests; no runner launch |
| QEC-R04 | Ordered, idempotent lifecycle and terminal states | Transition and duplicate-event tests |
| QEC-R05 | Cancellation and timeout terminate execution | Supervisor process-tree and cleanup tests |
| QEC-R06 | Only approved immutable runtime and authorized inputs | Policy and digest validation tests |
| QEC-R07 | User code isolated from other tenants and host | Sandbox adversarial isolation tests |
| QEC-R08 | Bounded output and safe artifact delivery | Limit, path, output and access tests |
| QEC-R09 | Reproducibility metadata recorded | Result fixtures and controlled replay tests |
| QEC-R10 | No authority over trading/competition state | Module boundary and unauthorized-operation tests |
| QEC-R11 | Cross-language contract compatibility | JSON fixtures and C#/Rust/TypeScript/Python consumer tests as implemented |
| QEC-R12 | Normal Python file executes end-to-end | Run script, capture stdout/stderr, inspect final status and cleanup |

These local requirement IDs do not replace the project's existing QD-001...QD-235 issue numbering or change module ownership.

## 12. Remaining design checkpoints

- 3.2: Mode semantics, capability negotiation and availability matrix.
- 3.3: Submission, resolved job and snapshot schemas; ownership and idempotency.
- 3.4: Exact lifecycle, cancellation, retry and terminal-state rules.
- 3.5: Event, result, diagnostic and artifact contracts.
- 3.6: Error taxonomy, validation and resource policy.
- 3.7: Versioned JSON Schemas and positive/negative fixtures.
- 3.8: Schema and semantic compatibility tests.
- 3.9: Review with both developers, PR and QEC v1.0 freeze.

Phase 4 implements authoritative persistence; Phase 5 implements VFS revisions, synchronization and recovery; Phases 6–8 implement sandbox, approved environments and runner. Phase 9 integrates the frontend. Phase 10 integrates the quantitative SDK and engines.

## 13. Open decisions and limitations

Exact runtime image and Python version, environment catalog, storage/delivery of large artifacts, runner transport, claim/lease implementation, worker isolation technology, resource quotas, event framing, retention and reproducibility policy remain open. No runtime or schemas are implemented by this document. No deployment security guarantees are claimed. Browser-local persistence and its limited concurrency safeguards remain transitional; cross-tab synchronization was intentionally deferred until the server-backed workspace phase. The contract requires shared review, particularly naming and integration boundaries with trading modules.
