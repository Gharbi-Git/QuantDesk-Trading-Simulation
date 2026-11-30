# QuantDesk Execution Contract (QEC) v1.0 — Submission, resolved specification and authorized job

**Checkpoint:** 3.3 · **Status:** Draft for review; not a frozen wire contract  
**Depends on:** `QEC-v1.0-architecture.md` (3.1), `QEC-v1.0-execution-modes.md` (3.2)  
**Scope:** Developer 1, M03/M05, with M01 dataset integration; shared contract review by both developers.

## 1. Purpose and agreed data-access decisions

QEC separates client intent, durable execution identity and an authorized runner attempt. React cannot authorize a job. The ASP.NET Core application owns admission, immutable source/data resolution and authoritative state; the trusted Rust runner supervises isolated CPython and does not directly access PostgreSQL. User Python and its output remain untrusted. These are finite research jobs, not orders, paper-trading sessions or Arena scores.

The agreed market-data direction is a visual Market Data Explorer, selectable instrument/market/time-range/interval inputs, dataset preview and CSV/Parquet export where licensed, immutable dataset attachments and optional `quantdesk_sdk` access through a controlled gateway later. REST is the first application API approach; GraphQL is deferred. Internal runner transport remains undecided. M01 owns provider selection, normalized data, entitlement checks, availability and provenance. QEC consumes resolved references, not provider-specific payloads. No dataset or SDK gateway is required to enable the first standard-library SCRIPT milestone. The frozen frontend is not changed by this checkpoint.

## 2. Object boundaries

| Object | Producer → consumer | Authority |
| --- | --- | --- |
| `ResearchExecutionSubmission` | React → application API | Untrusted intent, validated against authenticated user |
| `ResearchExecutionRecord` | Application → durable storage / authorized status projection | Server-assigned execution identity, immutable resolved specification and mutable lifecycle metadata |
| `ResearchExecutionJob` | Application → authenticated trusted runner | Attempt-scoped authorization, immutable specification, verified input staging and resource policy |

The execution record contains a `specification` value which is immutable after admission. A job carries that same specification plus attempt-specific dispatch metadata. A public status/result response is a separate projection, never a dump of the internal record or job. It must exclude internal storage locators, service credentials, lease/fencing secrets and unrelated ownership information. Status/result projection fields are finalized in 3.4–3.5. Internal references do not confer permission by possession alone.

## 3. Wire conventions (proposed for 3.7)

Use UTF-8 JSON; version string `"1.0"`; camelCase properties; uppercase mode/state enums; UTC RFC 3339 timestamps with `Z`. Identifiers are opaque non-empty bounded strings (proposed ASCII letters, digits, hyphen, underscore, colon and period; 1–128 characters; no interpretation of prefixes, no path use). Existing project/revision identifiers must be mapped to this representation without changing their meaning. SHA-256 digests are lowercase 64 hexadecimal characters prefixed by `sha256:`. Byte/count/time units are explicit in property names; CPU expressed as integer millicores. Counts must be non-negative safe JSON integers, except where a positive value is explicitly required. Finite scientific values use JSON numbers. Exact financial amounts/decimals use documented decimal strings and explicit currency/unit semantics; generic parameters are not automatically interpreted as money. No NaN/Infinity, duplicate JSON keys, implicit null coercion or unknown fields in strict v1 envelopes. Optional properties are omitted; `null` is allowed only where explicitly defined (e.g. a generic parameter value). Arrays have defined bounds and unique aliases where applicable. Limits for JSON bytes/depth/counts are policy decisions in 3.6. Illustrative identifiers, digest strings and limits below are not real provisioned resources.

## 4. Public submission

| Property | Type | Required | Meaning |
| --- | --- | --- | --- |
| `contractVersion` | string | yes | Exact supported contract version |
| `projectId` | ID | yes | Owned/authorized research project |
| `expectedRevision` | ID | yes | Exact saved revision expected by the client |
| `entryPointFileId` | ID | yes | Stable file identifier within that revision |
| `mode` | enum | yes | SCRIPT, RESEARCH, MODEL, BACKTEST, SIMULATION |
| `environmentProfileId` | ID | no | Approved profile selector, default if omitted |
| `resourceProfileId` | ID | no | Approved resource profile selector, default if omitted |
| `parameters` | JSON object | no | Bounded structured values; omitted means empty |
| `datasets` | array of DatasetSelection | no | Explicit immutable dataset selections; omitted means empty |

Idempotency key is submission operation metadata, separate from body. For initial REST mapping propose `Idempotency-Key` header; require a non-empty opaque key generated once per intentional Run and reused only for retries of that intent. Exact route and HTTP error mapping are deferred to 3.6–3.7. The request body does not contain ownerId, user roles, executionId, attemptId, source bytes, storage locations, raw commands, interpreter flags, environment variables, container image or enforced limits. No arbitrary extra parameters are permitted outside `parameters`. Named run configurations are UX shortcuts; their mutable IDs/names are not execution identity. Mode-specific settings are not yet normative; reserved modes are rejected before dispatch, and will need explicit validators and compatible typed extensions before enabling.

Example minimal request (no optional capabilities):

```json
{
  "contractVersion": "1.0",
  "projectId": "project-001",
  "expectedRevision": "revision-012",
  "entryPointFileId": "file-003",
  "mode": "SCRIPT"
}
```

Example request with optional capabilities (not executable until those capabilities are implemented and authorized):

```json
{
  "contractVersion": "1.0",
  "projectId": "project-001",
  "expectedRevision": "revision-012",
  "entryPointFileId": "file-003",
  "mode": "SCRIPT",
  "environmentProfileId": "python-default",
  "resourceProfileId": "standard",
  "parameters": {"initialCapital": "100000.00", "lookback": 20, "seed": 42},
  "datasets": [
    {"datasetId": "dataset-001", "version": "version-003", "alias": "equity_prices", "format": "parquet"}
  ]
}
```

## 5. Source resolution and submission idempotency

Before a new Run, the frontend must flush pending edits to the authoritative workspace service and obtain the acknowledged revision. If saving fails, conflicts or remains uncertain, do not send a Run assuming the current editor content is saved. The API must verify current project access and compare `expectedRevision` to the saved head in a consistency boundary that also pins the snapshot. A revision mismatch rejects the new submission; never silently substitute current head or fall back to a different entry point. The server resolves `entryPointFileId` in that revision, checks it is a regular Python file (case-insensitive `.py` suffix, matching current IDE behavior), resolves a normalized case-preserving relative POSIX path and validates source archive structure. No client-selected absolute path. Snapshot includes the whole source project for imports, not just the selected file. Source-only archives are stored in PostgreSQL; datasets, environments and output artifacts remain separate. Path traversal, symlinks, unsupported entry types, ambiguous paths and archive expansion limits are enforced during staging. Source references are retained for authorized executions under a future retention policy; deletion of a project must not silently change already pinned inputs.

For accepted submissions, atomically persist the execution record, immutable specification/snapshot binding and idempotency mapping (or equivalent durable consistency mechanism). Scope the key by authenticated owner and operation; compare the normalized client intent, not newly resolved defaults. Object key order is irrelevant, array order is preserved, omitted optional empty parameters/datasets normalize to empty; omitted profile selector remains distinct from explicit profile selection. Use a deterministic canonical representation with cross-language fixtures before hashing (do not rely on native JSON serializer ordering). A replay with the same intent returns the original authorized execution even if the workspace head or default profile has since changed; recheck permission to view it. Different intent with the same key returns an explicit conflict. Concurrent identical requests may create at most one authoritative execution. A fresh intentional Run uses a fresh key. Do not deduplicate on source hash alone. Retention, abandoned attempts and admission rejection replay policy are finalized in 3.4/3.6. No exactly-once process-execution guarantee is implied.

## 6. Dataset selection and resolution

`DatasetSelection` fields: `datasetId` (ID), `version` (ID, explicit immutable revision), `alias` (unique within job, proposed `[a-z][a-z0-9_]{0,63}`), `format` (`csv` or `parquet`). All required when selecting a dataset. Visual market queries (exchange/instrument/date/interval/adjustment) go to M01 before execution, not directly to the runner. M01 returns a materialized/versioned dataset identity. No raw CSV bytes, provider API keys, untrusted file URLs, mutable `latest` pointers or arbitrary file paths in the submission. The requested format must correspond to an authorized materialization; changing format creates or identifies a separately hashed representation. If a dataset is unavailable, expired, unlicensed for the requested action, unauthorized or exceeds policy, reject rather than silently omit or substitute data. Dataset access is distinct from project ownership; each input is independently authorized. Attachments may be persisted as project metadata; submission sends the effective selection explicitly; omission does not implicitly attach the entire project catalog.

A `ResolvedDataset` includes `datasetId`, `version`, `alias`, `format`, `contentRef` (opaque service-mediated reference), `contentDigest`, `sizeBytes`, `schemaRef` (versioned schema ID), and `provenanceRef` (immutable M01 provenance manifest ID). The provenance manifest describes provider/source (real, synthetic or simulated), instrument IDs and venues, currency/units, time range and timezone/calendar, frequency, adjustment/corporate-action policy, retrieval/revision and coverage/missing-data details as applicable. For backtesting, point-in-time availability and universe membership are separate mandatory semantic considerations when enabled; a digest alone is not evidence of bias-free data. Exact M01 schema, licenses, storage technology and retention are deferred. Exports must respect provider redistribution restrictions. The runner verifies digest and size and stages exactly the resolved bytes at `/datasets/<alias>.<format>` read-only, under a reserved sandbox mount; alias and format are validated to prevent traversal/collisions. Actual mount implementation is Phase 6. Do not treat internal contentRef as URL or filesystem path. If content cannot be retrieved/verified, fail preparation rather than fetch newer data.

Example consumption once dataset capability is enabled:

```python
import pandas as pd
prices = pd.read_parquet('/datasets/equity_prices.parquet')
prices = prices.sort_values(['symbol', 'timestamp'])
prices['return'] = prices.groupby('symbol')['close'].pct_change()
prices.to_csv('/outputs/calculated_returns.csv', index=False)
```

This assumes an M01 schema with symbol, timestamp and close, not yet selected. Data files are read-only. `/outputs` is writable and bounded; generated files are collected only when file-artifact capability is enabled and accepted, never implicitly added to source archives. A future gateway may allow `quantdesk_sdk` programmatic queries through constrained attempt-scoped access (no general network, no provider credentials, no arbitrary REST/GraphQL passthrough). It requires independent capability/authorization, request and byte quotas, recorded resolved versions/query provenance, and isolation acceptance. Exact dynamic-access contract is deferred; this checkpoint does not enable it or add speculative request fields for it.

## 7. Immutable resolved specification

| Property | Meaning |
| --- | --- |
| `mode` | Validated mode supported at admission |
| `source` | `projectId`, `revisionId`, `snapshotId`, `archiveRef`, `archiveDigest`, `archiveSizeBytes`, `entryPointFileId`, `entryPointPath` |
| `environment` | `profileId`, `environmentId`, `version`, `digest`, `pythonVersion` (exact resolved version, approved immutable image/runtime identity) |
| `resources` | `profileId`, `policyVersion`, `limits` (server-resolved numeric resource policy) |
| `parameters` | Validated JSON object, always present, empty if absent |
| `datasets` | Array of ResolvedDataset, always present, empty if absent |
| `requiredCapabilities` | Unique server-derived list of runtime features needed for the job |

All properties required for an accepted v1 specification. `archiveRef` and dataset `contentRef` are opaque service references, authorized at access time. Environment `digest` identifies exact approved runtime content, not a mutable tag. Python version alone is insufficient for reproducibility. Dependency declarations in the source manifest are checked against approved environment policy before execution; no runtime package installation. Resources contain at least `cpuMillicores`, `memoryBytes`, `wallTimeMs`, `maxProcesses`, `writableBytes`, `maxOutputBytes` (combined captured stdout/stderr bytes), `maxArtifactBytes` (combined collected artifact bytes), and `maxArtifactCount`. CPU/memory/time/process/write limits positive; artifact counts/bytes may be zero when collection disabled. Exact values, CPU-time policy, per-file limits and enforcement details are 3.6/6. A requested profile is not permission to raise limits. The initial runtime requires `python-entrypoint`, `process-output`, `cancellation`; add `structured-parameters`/`dataset-inputs` if requested and supported. Capabilities are derived by application, not user flags. Concrete wire schema naming and semantic validation freeze in 3.7.

Parameters are JSON scalars, arrays and objects bounded by policy, not interpolated into a command line. Propose an immutable server-written `/inputs/parameters.json` when parameter capability is enabled; user code may read it with standard Python or a future SDK helper. No automatic global variable injection, no executable deserialization, no implicit financial conversion, no secrets delivery. Record exact normalized values; seeds are explicit parameters when meaningful, not universal guarantees of determinism.

## 8. Execution record and authorized attempt

Record fields required at acceptance: `contractVersion`, `executionId`, `ownerId` (server-derived application user ID), `submittedAt`, `specification`, `state`. Lifecycle fields (state timestamps, cancellation, terminal result and attempt summary) are specified in 3.4–3.5. The submission receipt projects executionId, state and submittedAt at minimum; HTTP response specifics deferred. The authorized job envelope requires `contractVersion`, `executionId`, `ownerId`, `attemptId`, `dispatchedAt`, `specification`; attempt-scoped service authorization/fencing and deadline metadata are specified in 3.4 and must exist before dispatch implementation. Identity fields originate exclusively from the application. Job messages are accepted only via authenticated service boundary and verified against current attempt authorization; no bearer authority is implied by these IDs. Never forward internal job envelope or credentials into user Python. Only bounded execution inputs and necessary safe runtime metadata enter sandbox. The runner reports outcomes via service API, not database writes. API owns terminal acceptance and prevents obsolete attempt results overwriting newer state.

Illustrative minimal authorized job (digest strings and all resource values are placeholders for examples; not approved production policy; actual dispatch also requires 3.4 lease/deadline rules):

```json
{
  "contractVersion": "1.0",
  "executionId": "execution-001",
  "ownerId": "player-001",
  "attemptId": "attempt-001",
  "dispatchedAt": "2026-11-30T17:00:00Z",
  "specification": {
    "mode": "SCRIPT",
    "source": {
      "projectId": "project-001",
      "revisionId": "revision-012",
      "snapshotId": "snapshot-001",
      "archiveRef": "source-001",
      "archiveDigest": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
      "archiveSizeBytes": 2048,
      "entryPointFileId": "file-003",
      "entryPointPath": "src/pricing.py"
    },
    "environment": {
      "profileId": "python-default",
      "environmentId": "python-base",
      "version": "environment-001",
      "digest": "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
      "pythonVersion": "3.11.0"
    },
    "resources": {
      "profileId": "standard",
      "policyVersion": "policy-001",
      "limits": {
        "cpuMillicores": 1000,
        "memoryBytes": 536870912,
        "wallTimeMs": 60000,
        "maxProcesses": 32,
        "writableBytes": 67108864,
        "maxOutputBytes": 1048576,
        "maxArtifactBytes": 0,
        "maxArtifactCount": 0
      }
    },
    "parameters": {},
    "datasets": [],
    "requiredCapabilities": ["python-entrypoint", "process-output", "cancellation"]
  }
}
```

Resolved dataset example (element of `specification.datasets`, not an independent job):

```json
{
  "datasetId": "dataset-001",
  "version": "version-003",
  "alias": "equity_prices",
  "format": "parquet",
  "contentRef": "data-object-001",
  "contentDigest": "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
  "sizeBytes": 65536,
  "schemaRef": "equity-bars-schema-001",
  "provenanceRef": "provenance-001"
}
```

## 9. Admission and preparation invariants

1. Authenticate and validate strict version, structure and bounded input, then authorize project and any replay access. Resolve idempotency before revalidating a replay against mutable defaults/head. Do not reveal inaccessible project/data existence.
2. For a new intent, check effective capability, revision/entry point, allowed dependency/environment profile, requested resource policy, dataset permissions/version/format, parameters and admission quota. Reject unsupported modes or features explicitly, no fallback.
3. Pin immutable specification and snapshot; persist execution and key atomically. Queue admission and dispatch consistency are 3.4. Dispatch only to a compatible authenticated runner.
4. Runner verifies attempt authority, integrity, safe paths, environment compatibility and effective limits before launch; recheck access and policy where required. Failure or revocation must not silently alter the frozen specification. Report safe errors and reconcile attempt state.
5. Stage read-only source/runtime/data, bounded outputs and optional inputs. Launch only configured CPython entry point, not a shell. Report bounded supervisor events and untrusted user outputs separately. Clean up even on failure/cancel/timeout. No authoritative financial state mutation.

Schema validation alone cannot establish identity, referential integrity, authorization, immutable content, quota enforcement, or lifecycle correctness. These require application/runner tests. Error codes, exact precedence, retry handling, cancellation races and retention remain open for 3.4–3.6.

## 10. Planned acceptance cases (not executed)

| ID | Scenario | Required result |
| --- | --- | --- |
| QEC-S01 | Minimal SCRIPT request | Valid shape; runnable only after runtime capability enabled |
| QEC-S02 | Client sends ownerId, arbitrary command, image or enforced limits | Reject unknown/forbidden properties |
| QEC-S03 | Unsaved/conflicted workspace or stale revision | No new job for unintended source |
| QEC-S04 | File renamed, moved or deleted after admission | Already pinned source unchanged; new submissions resolve fresh revision/file ID |
| QEC-S05 | Non-Python/unsafe path entry point | Reject before launch |
| QEC-S06 | Omitted profile selectors | Resolve and record approved defaults |
| QEC-S07 | Same key and same intent replay after default/head changes | Return original execution, subject to access |
| QEC-S08 | Same key with different intent or concurrent duplicate submissions | Conflict or same execution; no duplicate authoritative record |
| QEC-S09 | Unimplemented mode or optional capability requested | Explicit rejection, no fallback |
| QEC-S10 | Dataset unauthorized, unlicensed, missing, mutable or wrong format | Reject selection, no fallback |
| QEC-S11 | Duplicate/unsafe alias or invalid dataset metadata | Reject before staging |
| QEC-S12 | Archive or dataset digest mismatch | Fail preparation, no Python launch |
| QEC-S13 | Dataset staged successfully | Exact immutable bytes, read-only, input provenance recorded |
| QEC-S14 | Python writes CSV into outputs | Bounded artifact when enabled; source/data unchanged |
| QEC-S15 | Worker receives stale or unauthenticated job | No authorized launch/completion |
| QEC-S16 | Internal job/record projected to browser | No internal locators, attempt secrets or credentials |
| QEC-S17 | Generic parameters with non-finite/oversized/deep values | Reject according to validation policy |
| QEC-S18 | User emits fake financial results | No trading/portfolio/Arena authority |

Traceability: QEC-R01–R03, R06–R11 and relevant mode acceptance cases from 3.1/3.2. Tests become executable as schemas, validators and runtime are implemented.

## 11. Remaining decisions

3.4 defines exact state machine, admission/queue/claim, attempt fencing, deadlines, retries, cancellation and terminal acceptance. 3.5 defines events, logs, structured results, artifacts and status projections. 3.6 sets error taxonomy, wire/API error mappings, hard schema bounds, quotas, policy units and operational limits. 3.7 implements JSON Schema 2020-12, examples and fixtures in the existing contracts directories; 3.8 validates schema and semantic compatibility. M01 defines dataset schema/catalog, provider licenses, storage and normalized query semantics; dynamic SDK gateway remains later work. Phase 4/5 implement revisions and persistence, Phase 6/7 isolation and environments, Phase 8 runner, Phase 9 UI integration, Phase 10 SDK/quant integrations. All wire decisions in this document are draft until shared review and freeze. No application code, security guarantee or runtime tests are claimed by this checkpoint.
