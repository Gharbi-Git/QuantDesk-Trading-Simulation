# QuantDesk Execution Contract (QEC) v1.0 — Execution modes and runtime capabilities

**Checkpoint:** 3.2 · **Status:** Draft for review; not a frozen wire contract  
**Depends on:** `docs/contracts/QEC-v1.0-architecture.md` (3.1)  
**Baseline:** `b3eea1c` plus the 3.1 documentation commit (hash not independently verified)

## 1. Scope and interpretation

QEC defines five finite batch workload categories: `SCRIPT`, `RESEARCH`, `MODEL`, `BACKTEST`, `SIMULATION`. All use the same job identity, immutable source snapshot, approved environment, sandbox, bounded resource policy, lifecycle, cancellation, event and result envelopes. They are semantic categories, not security roles or different interpreters. No mode grants shell access, arbitrary package installation, unrestricted networking or authoritative trading privileges. Event-driven execution, live paper trading and Arena scoring are excluded from this batch contract.

A contract-recognized enum is not a promise of runtime support. At contract freeze, the five names may be represented in the contract; until the runtime is implemented, none is executable. The first executable milestone enables only `SCRIPT`. The other four remain reserved and are rejected on submission until their required validators, integrations, result handling and policies have been implemented and tested. No silent fallback to `SCRIPT` is permitted.

## 2. Common workload requirements

| Group | Submission intent | Resolved job |
| --- | --- | --- |
| Source | Project ID, expected saved revision, stable entry-point file ID | Immutable snapshot ID, archive reference/digest, validated relative Python entry path |
| Mode | One recognized mode | Approved supported mode, applicable specification version |
| Environment | Approved profile reference or omitted | Exact immutable runtime version/digest |
| Parameters | Optional bounded structured values | Validated values, if supplied |
| Datasets | Optional unless mode requires them | Authorized resolved dataset references and versions/digests |
| Resources | Approved profile reference or omitted | Server-selected policy version and enforced limits |

Server-derived identity, execution ID, attempt identity and policy are not trusted client inputs. Defaults are resolved at admission and recorded. All modes use the public-intent versus authorized-job boundary from 3.1. A Python file need not import `quantdesk_sdk` to run in SCRIPT. Parameters are not interpolated into shell commands; a concrete safe binding mechanism is specified before enabling parameter support. Omitted input features are allowed; requesting an unimplemented input feature must be rejected rather than silently ignored.

## 3. Mode semantics

### 3.1 SCRIPT

Purpose: execute one selected Python entry point as a finite batch program, with imports of approved libraries and other source files from its own snapshot. No required quantitative inputs beyond common workload requirements. The initial execution acceptance case uses only the Python standard library; approved numerical packages can be added with environment validation in Phase 7. The runtime records terminal outcome and captures bounded stdout/stderr, diagnostics and resource metadata as available. Permitted file artifacts and structured outputs may be offered only after their capabilities are implemented. A successful process exit is not evidence that financial calculations are correct.

### 3.2 RESEARCH (reserved)

Purpose: statistical experiments, exploratory financial analysis, factor research and reproducible computations. Parameters and datasets are optional; synthetic data and local source-defined inputs are valid. Expected supported output categories include named scientific metrics, tables and charts. Not every research program must emit all categories. No implicit market-data access or trading authority. Enabling this mode requires validated structured output and experiment input semantics; datasets are required only if the specific workload requests them.

### 3.3 MODEL (reserved)

Purpose: train or evaluate statistical and machine-learning models. A managed model workload identifies its operation (training or evaluation) and inputs; evaluation of a previously trained model must reference an authorized compatible model artifact. Training data can be authorized dataset references or an explicitly supported synthetic/source-defined input, with evaluation data and split provenance recorded when applicable. Metrics, metadata and model artifacts are possible outputs. Model artifacts are untrusted; no automatic deserialization in a trusted process, deployment, registry approval or trading authorization. Exact model formats, evaluation protocols and hardware profiles are deferred until implementation.

### 3.4 BACKTEST (reserved)

Purpose: managed historical evaluation against explicit market data and reproducible evaluation policy. Requires authorized historical input references (or a future explicitly supported replay source), date/time interval, market/instrument scope, initial simulated capital/currency, strategy entry point, and explicit resolved execution assumptions (fees, slippage, order handling, valuation and relevant data adjustment/calendar policies). Exact fields and rules are agreed with market data/backtesting/portfolio owners before enabling the mode. Expected managed outputs include simulated trades, equity curve, returns, drawdowns and applicable performance statistics. A managed backtest is not automatically Arena-authoritative; authority is established by trusted engine provenance and separate competition validation. A user can write their own backtest in SCRIPT without accessing the managed engine. No real orders or authoritative portfolio mutations.

### 3.5 SIMULATION (reserved)

Purpose: finite stochastic experiments and scenario analysis, including Monte Carlo pricing and risk simulations. Parameters such as sample count, horizon, seed and scenario/model assumptions are required only by the selected managed simulation specification; not all simulation algorithms require the same fields. Dataset references may be optional, e.g., synthetic scenarios. Expected outputs include statistics, distributions, estimates, intervals and scenario tables. Record resolved inputs and seeds where relevant; do not claim arbitrary user code is deterministic. Managed engine results must carry provenance; user-generated values remain untrusted.

## 4. Capability model

The authoritative application service exposes an authenticated, account-scoped view of available execution modes and optional features. Public capability responses are informational for UX; the API must revalidate every submission. The runner advertises or is configured with trusted supported job capabilities; the API dispatches only compatible jobs. A capability does not grant access to a dataset or artifact, override quotas, or allow a user to change a sandbox policy.

Distinguish three layers: (1) contract-recognized modes; (2) implemented/deployed runtime features; (3) effective availability for the current account, environment, policy and worker pool. Infrastructure outages and temporarily exhausted capacity are distinct from unimplemented modes; admission/queue policy handles them separately. The UI may disable unsupported modes with a safe explanation. It must not hardcode future availability or equate a capability listing with authorization. A cached capability response is never proof of current admission rights.

The following are proposed semantic feature identifiers; exact wire names and capability schema will be frozen in 3.7. They represent actual implemented support, not unrestricted access.

| Feature | Meaning | First SCRIPT milestone |
| --- | --- | --- |
| `python-entrypoint` | Execute selected Python source | Required |
| `process-output` | Bounded stdout/stderr and process outcome | Required |
| `cancellation` | Supervisor-backed cancellation | Required |
| `structured-parameters` | Validated parameter delivery | Optional; disabled until binding implemented |
| `dataset-inputs` | Authorized immutable data staging | Disabled until implemented |
| `file-artifacts` | Validated bounded file collection | Disabled until implemented |
| `structured-results` | Validated metrics/tables/chart metadata | Disabled until implemented |
| `managed-model` | Managed training/evaluation protocol | Reserved |
| `managed-backtest` | Controlled historical evaluation integration | Reserved |
| `managed-simulation` | Controlled simulation integration | Reserved |

Exact resource limits, environment versions, capability endpoint path, protocol and artifact storage remain deferred. Output features can be enabled incrementally; the standard result envelope must distinguish absence, failure and truncation rather than invent results.

## 5. Mode availability and validation

| Mode | Contract recognized | Before runtime | First runtime | Additional enabling conditions |
| --- | --- | --- | --- | --- |
| SCRIPT | Yes | No | Yes, after security acceptance | Approved environment, immutable snapshot staging, process supervision and bounded logs |
| RESEARCH | Yes | No | No | Mode-specific input/structured output validation |
| MODEL | Yes | No | No | Model operation semantics, data/provenance and artifact safety |
| BACKTEST | Yes | No | No | Historical data and managed engine integration, evaluation and provenance rules |
| SIMULATION | Yes | No | No | Simulation specification, parameter validation, result/provenance rules |

Validate recognized mode, effective capability, ownership and immutable references, mode-specific required inputs, requested optional features, then quotas and policy, before authorizing launch. Exact error taxonomy and precedence are defined in 3.6. Conceptually distinguish malformed/unknown mode, recognized but unsupported mode, unauthorized resource, unsupported requested optional feature, invalid mode-specific inputs, and temporarily unavailable capacity. Never silently ignore unsupported inputs or relabel an unsupported mode as SCRIPT. Recheck compatibility when dispatching after admission; lifecycle behavior for changes between admission and dispatch is specified in 3.4.

## 6. UI and run configurations

Existing Current File and named run configurations resolve a stable Python file ID; they remain the primary run targets. Current frontend configurations do not yet carry execution mode, parameter, dataset or environment fields. In Phase 9, map existing configurations to SCRIPT by default, with optional controls enabled only when supported. The current frontend freeze remains intact; no React changes are required in 3.2. The execution record uses the resolved snapshot/path, not a mutable run configuration. Stop requests cancellation of a specific execution, not deletion of a configuration or file.

## 7. Output authority and reproducibility

Separate user stdout/stderr and user-emitted structured data from trusted supervisor lifecycle events and trusted engine-produced results. All user output is untrusted, even if its schema is valid. Trusted engine provenance is established by the service boundary, not a user-supplied flag. Persist contract version, mode, snapshot and environment digests, resolved input references, normalized parameters and applicable seeds, with runner/runtime versions and resource metadata. Reproducibility means recording controlled inputs, not promising bitwise determinism for arbitrary Python programs.

## 8. Acceptance cases (planned, not executed)

| ID | Scenario | Expected outcome |
| --- | --- | --- |
| QEC-M01 | Submit valid SCRIPT without SDK import or optional inputs to enabled runtime | Authorized and runs within approved policy |
| QEC-M02 | Submit unknown mode | Rejected before launch |
| QEC-M03 | Submit each recognized reserved mode during first runtime | Explicit unsupported-mode response; no fallback or launch |
| QEC-M04 | Submit SCRIPT requesting unsupported optional feature | Explicit feature rejection; no silent omission |
| QEC-M05 | Client changes mode or claims a privileged environment | Server capability/policy validation remains authoritative |
| QEC-M06 | Capability cache says available but admission policy changes | API revalidates and rejects or handles according to current policy |
| QEC-M07 | User emits apparent backtest metrics in SCRIPT | No authoritative trading, portfolio or Arena update |
| QEC-M08 | Source or run configuration changes after submission | Job uses original resolved snapshot |
| QEC-M09 | Enabled managed BACKTEST missing required historical input | Validation rejects before launch |
| QEC-M10 | Enabled mode requests unauthorized dataset | Rejected regardless of capability availability |
| QEC-M11 | Worker incompatible with authorized job | No incompatible dispatch or execution |
| QEC-M12 | Feature unavailable in UI | Disabled/explained; API still independently validates |

These supplement QEC-R01/R02/R03/R06/R08/R09/R10/R12 from the architecture document. Future-mode acceptance cases become executable when those modes are implemented. No runtime or application tests are claimed by this documentation checkpoint.

## 9. Next checkpoint

3.3 specifies the exact public submission, authorized job and immutable snapshot reference concepts, including IDs, source revisions, default resolution, safe input fields and idempotency. 3.4 specifies state transitions and cancellation. 3.5 specifies output, result and artifact envelopes; 3.6 specifies error codes, quotas and resource policy; 3.7 implements the versioned JSON schemas and fixtures. No worker, queue, sandbox, dependency catalog or transport is implemented by this document. All mode-specific enabling criteria remain subject to joint review before the v1 contract freeze.
