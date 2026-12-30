# QEC v1.0 — Semantic reference validation (3.8A)

Draft until 3.9. These Python modules are independent **test-only** reference rules, not the production API, SDK, runner, or isolation mechanism. The three 3.7 schema packages are prerequisites; no schema, fixture, manifest or dependency is replaced. Run from the repository root using the existing contract-test virtual environment (Python 3.11+):

```powershell
python -B tests/contracts/validate_qec.py
python -B tests/contracts/test_qec_semantics.py
```

Expected baseline: 23 schemas, 60 valid and 115 invalid structural fixtures passed, then 92 semantic checks passed; zero failures in both commands. The semantic harness reads the repository fixtures and manifests, applies in-memory mutations and verifies structural validity before asserting the expected semantic error. The original fixtures are independent examples, not a single chronological integration trace. A matching accepted specification is supplied explicitly for cross-object tests. The reference error identifiers are test labels, not new public API error codes.

## Coverage

| Rule group | Reference functions | Source specifications |
|---|---|---|
| UTF-8 size, parameter depth (root depth zero), node and container limits | `parameters`, `bounded_tree`, `encoded` | 3.3, 3.6 |
| Dataset alias uniqueness, count and aggregate exact materialization bytes | `dataset_aliases`, `specification` | 3.3, 3.6 |
| Optional input capability and mode eligibility | `submission`, `specification` | 3.2, 3.3 |
| Resolved artifact/dataset limit relationships and capability gating | `resource_limits`, `specification` | 3.6 |
| Relative path byte bounds, reserved names, normalization and case collisions | `path`, `artifacts` | 3.3, 3.5, 3.6 |
| Dispatch, preparation, lease, process, stop, completion and cleanup timestamp relationships | `job`, `lease`, `status`, `result`, `terminal_report` | 3.4, 3.5 |
| Contiguous event-page sequence, execution identity, cursor bounds, hasMore and log text size | `event`, `event_page` | 3.5, 3.6 |
| Unique descriptor IDs, column names, currency/unit agreement and relative file references | `descriptors`, `user_results`, `references` | 3.5, 3.6 |
| Artifact counts, per-file and aggregate bytes, path conflicts, staged refs, compatible media declarations | `artifacts`, `result`, `terminal_report` | 3.5, 3.6 |
| Output combined byte budget, diagnostics and error byte limits | `output_budget`, `diagnostic`, `error` | 3.5, 3.6 |
| Reproducibility equality against accepted source, environment, policy, parameters and ordered dataset projection | `result` with expected specification | 3.3, 3.5 |

## Decisions and limitations

- All envelope checks assume successful strict JSON parsing and structural schema validation. The reference size functions measure a compact UTF-8 serialization of the parsed value. They do not measure the original HTTP body, discarded process bytes, ZIP expansion, actual file length, or allocation before parsing. Production must independently enforce ingress, streaming and raw encoded body limits before parsing; those tests are not supplied here.
- Source/artifact names use NFC (reject rather than silently rename) and Unicode case folding for comparison, with additional Windows reserved-name and punctuation checks. This is a conservative proposed portable policy; confirm identical behavior across languages and filesystems in 3.8C/Phase 5. It is not archive extraction or a guarantee against filesystem races. Only available path lists are inspected, not actual archive entries. Actual bytes, content digests, staging authorization, MIME validation and link handling are later responsibilities.
- UTC timestamps compare using exact rational fractional seconds within the schema's length bound, without relying on client clocks to enforce timeouts. Worker authority and deadline enforcement need 3.8B reference tests and runtime verification.
- Policy checks use resolved limit values, not hard-coded profile sizes. Zero optional allowances are treated as disabled; the reference does not check server policy catalog membership, negotiated runtime support, actual resource measurements, or deployment capacity. Mode-specific requirements for future modes remain incomplete. Currency/unit equality is checked, but ISO 4217 membership and financial correctness are not verified. Actual user result provenance remains an authenticated producer-boundary responsibility.
- Parameter comparison preserves booleans vs numbers and array order. This is not a canonical JSON serializer or idempotency hash algorithm; numeric normalization and Unicode/serialization compatibility are deferred to 3.8C. No cross-language compatibility claim is made yet.
- Contextual result checks require the accepted specification as an argument. Terminal report checks without that context cannot establish the authorized budgets. A valid reference result is not proof of an authenticated report, actual process termination, or correct financial output. Explicit error eligibility by lifecycle, report ordering/deduplication, claim races, cancellation precedence, fencing, recovery, and immutable terminal transitions are 3.8B. No database, worker or UI is changed.

## Next checkpoints

3.8B: executable lifecycle and concurrency reference scenarios; 3.8C: language adapters, canonical representation and parity tests; 3.8D: contract audit, coverage gaps and regression. Resolve remaining discrepancies before 3.9 freeze. Real runtime acceptance stays in Phases 4–9.
