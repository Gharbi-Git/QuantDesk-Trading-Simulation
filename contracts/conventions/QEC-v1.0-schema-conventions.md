# Research execution — QEC v1.0 schema conventions

Checkpoint 3.7A, draft until 3.9. Applies to research-execution contracts only; does not replace shared trading conventions.

## Structure and authority

- JSON Schema Draft 2020-12; UTF-8; `contractVersion` is the exact string `1.0`.
- Public contracts: `contracts/json-schema/api/v1/research-execution-*.schema.json`.
- Internal/domain contracts: `contracts/json-schema/strategy/v1/research-execution-*.schema.json`.
- Absolute schema IDs use `https://quantdesk.invalid/contracts/json-schema/` as a stable illustrative namespace. This intentionally non-resolving domain is not a service URL. Resolve all references through an offline registry of repository schemas. Review namespace before freeze.
- Envelopes are closed objects. Optional fields are omitted, not null. Generic parameter values may be null and recursively contain JSON values. IDs are bounded ASCII opaque identifiers. Digests are lowercase SHA-256 with prefix. UTC timestamp format is enforced by the validator, not merely documented.
- Public submission has no owner identity, commands, credentials, resolved resources or internal storage references. Job has attempt identity, worker identity, fencing and deadlines. Public status and receipt exclude them. A schema-valid job is not an authenticated or authorized job.
- Reserved execution modes are recognized structurally; the API must reject unsupported modes or optional capabilities at admission. No runtime capability is enabled by adding a schema.
- Error vocabulary is the combined public admission/terminal taxonomy from 3.6; worker-specific codes are separate reusable definitions. Context-specific error code eligibility is semantic validation.

## Schema refinements from the draft documents

- Use the complete twelve-field resolved resource policy from 3.6, replacing provisional example values in 3.3. Standard fixture uses `mvp-001`; disabled dataset and artifact allowances are zero. Actual profile ceilings are enforced by backend policy, not fixed as global schema maxima. The absolute dataset count ceiling of 32 is structural.
- Job incorporates all five additional claim/lease fields from 3.4. `latestEventSequence` is required on status per 3.5. Terminal statuses require a result ID and completion timestamp; cancellation/timeout reasons must match. `SUBMITTED` and `VALIDATING` are not public durable states.
- Uppercase `.PY` is structurally valid. Relative POSIX paths reject obvious traversal, absolute paths, drive prefixes and controls; full archive and filesystem validation is separate.
- A literal dataset version `latest` is rejected; all other references still require server verification of immutable resolution. `uniqueItems` rejects identical dataset objects but does not enforce unique aliases across differing objects.
- The submission receipt is a minimal projection. The database record is an internal persistence model, not a wire contract at this checkpoint.

## Structural vs semantic tests

The fixture manifest describes expected **schema** validity only. Each listed valid fixture is not necessarily admissible at runtime. The BACKTEST example is intentionally structurally valid but unsupported by the first runtime. The validator loads only local schemas, checks metaschemas and fixture expectations, enables date-time format checks, and rejects duplicate JSON keys and nonfinite floats in fixture parsing.

Phase 3.8 must add semantic and cross-language checks: byte limits vs character lengths, parameter depth/nodes and canonicalization, unique dataset aliases, capability and policy consistency, aggregate limits, timestamps and deadlines ordering, state transitions, error eligibility, idempotency and safe normalized paths (including reserved names and case collisions). Authentication, ownership, storage authorization, actual archive content/digests, process isolation, cleanup and concurrency require application/runtime tests. No such implementation or security proof is supplied by 3.7A.

## Local verification

From repository root, in a Python 3.11+ development environment with the pinned test dependency:

```powershell
python -m pip install -r tests/contracts/requirements-qec.txt
python tests/contracts/validate_qec.py
```

Expected initial baseline: 7 schemas, 11 valid fixtures, 33 invalid fixtures, zero failures. This dependency is for contract tests only, not a dependency of the player Python runtime. No frontend, API or runner changes. Future event/result and worker-report manifests can use the same validator.
