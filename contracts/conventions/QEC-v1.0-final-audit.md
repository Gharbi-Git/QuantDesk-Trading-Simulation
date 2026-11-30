# QEC v1.0 — Final contract audit (3.8D)

Status: freeze candidate; not a production security approval. This addendum supersedes the numeric-gap and canonicalization sections of the 3.8A–C conventions and the provisional numeric representation in 3.3. All other existing rules remain applicable. Review and merge only after full local four-language regression and shared contract review.

## Audit findings and changes

| Finding | Resolution in this checkpoint | Remaining obligation |
|---|---|---|
| Generic numbers can exceed interoperable integer range | Bound parameter and both public/user metric numeric schemas to ±9007199254740991 | Enforce raw ingress before ordinary JSON parsing |
| A fractional number may silently round or underflow | Raw lexical reference guard rejects values that cannot preserve their decimal value through binary64 shortest decimal serialization | Implement and test equivalent guards on all trust boundaries |
| Submission model compares omitted defaults differently from explicit empty values | Canonical submission digest normalizes omitted `parameters` and `datasets` to empty; coordinator reference uses it | ASP.NET transactional implementation and golden vector parity |
| Unicode path collision and timestamp rules may differ by platform | Single server-owned portable path policy and exact UTC chronology; regression tests | Choose/pin Unicode data version and test native archive staging; do not rely on case-insensitive OS behavior |
| Previous compatibility report was partial | Add numeric boundary case to all adapters; full run required | Rust and .NET verification on Windows |

## Wire number policy

All numeric JSON tokens in QEC messages are finite, within the inclusive range [-9007199254740991, 9007199254740991], and preserve their mathematical decimal value when converted to binary64 and serialized as its shortest round-trip decimal representation. The reference uses Python `float` and `repr` and exact `Decimal` comparison; other implementations must pass shared boundary fixtures, not assume arbitrary binary64 operations are exact. Integers in dedicated integer fields additionally follow their schema bounds. Numeric tokens are limited to 128 characters. Exact monetary values, prices requiring decimal precision, large integer values and values outside the numeric range must use strings where the field permits them (or appropriate dataset/artifact formats). Generic parameters preserve strings as strings; no implicit conversion. Metrics allow decimal strings with their existing grammar. No silent rounding, overflow, underflow, NaN or Infinity. Negative zero has the same numeric meaning as zero. Values such as `0.1` are approximate in binary64 despite passing the decimal round-trip rule. This wire policy is not a limit on Python computation, NumPy arrays or CSV/Parquet artifact numeric types. Financial algorithms must use their appropriate numeric representation independently.

Examples: `9007199254740991`, `0.1`, `1.25e-6` accepted; `9007199254740993`, `0.10000000000000001`, `1e-400`, `1e400` rejected. Exact decimal string `"9007199254740993.00001"` preserved. If a binary64 producer's shortest serialization is outside the permitted domain, it must report a validation failure or explicitly choose a string where allowed.

The API and trusted worker ingestion must apply a strict UTF-8, duplicate-key, finite-number, numeric lexeme and Unicode-scalar check to original bytes **before** binding DTOs or using lossy numeric parsers. User structured output requires the same validation before accepting it. Enforce endpoint-specific byte/depth/node limits and then JSON Schema and semantic validation. The test-only `qec_wire_policy.read_wire` provides a reference (default byte cap 2 MiB; submission 128 KiB). The production parser must bound depth and resources before materializing untrusted JSON; the reference does not establish parser DoS resistance. A client that has already lost numeric precision cannot recover the original user input; exact inputs should remain strings from entry through submission. The tightened schema provides range checks only; it does not detect lost raw fractional precision by itself.

## Canonical submission fingerprint

Canonicalization is server-owned, not a browser-generated signature. Authenticate and validate the original raw submission structurally and semantically before canonicalizing. Scope idempotency mapping by authenticated owner and operation; compare canonical client intent, not resolved defaults or current workspace head. Check current replay visibility and use the same durable transaction for first admission and its mapping.

1. Decode valid strict JSON preserving original exact decimal numeric values. Reject duplicate decoded keys and invalid Unicode scalar values. Omitted `parameters` and `datasets` normalize to `{}` and `[]`; explicit profile selectors remain distinct from omission. Do not normalize arbitrary user strings, keys, array order, or omitted vs null fields.
2. Serialize compact UTF-8 JSON. Sort object keys by Unicode scalar value (not UTF-16 order); preserve array order. No whitespace outside strings; strings use ordinary JSON escaping for quote, backslash and control characters, short escapes for backspace/formfeed/newline/carriage-return/tab, lowercase hex for other C0 controls; all other Unicode scalars emitted literally. Booleans/null remain JSON literals. Numbers use exact Decimal coefficient digits without leading/trailing zeros, followed by `e` and signed decimal exponent without plus sign if exponent nonzero; otherwise coefficient alone. Zero is `0`; negative sign preserved for nonzero. Examples `100.00` -> `1e2`, `0.10` -> `1e-1`. Decimal strings are unchanged.
3. SHA-256 of ASCII `QEC/1.0/submission`, one NUL byte, and canonical UTF-8 bytes. Store lowercase `sha256:` digest. A hash is not authorization. Store normalized intent or equivalent collision-safe evidence as required by production policy. This format is specific to QEC, not RFC 8785. Reference helper expects a structurally valid object; tests also use minimal fragments to demonstrate serialization. Production must reproduce the golden digest and collision/conflict cases before enabling submissions. Existing worker report/claim/renewal deduplication remains semantic equality with authenticated attempt identity; no new wire hash field or client hash requirement.

## Paths, timestamps and namespace

Keep the existing offline `https://quantdesk.invalid/contracts/json-schema/` IDs stable at v1.0. They are identifiers, not network destinations. Use local registry resolution only. Do not move schemas or add new external references.

Source and artifact paths are portable, relative, NFC, case-preserving; collision detection uses full Unicode case folding, not locale-sensitive comparison. Reject non-NFC names rather than rename; reject reserved names, traversal and unsupported entries. ASP.NET workspace/snapshot validation is the authoritative name-policy implementation; the runner must independently enforce safe extraction, actual archive content, no links/escapes and integrity. Pin Unicode tables/version in Phase 4–6 and validate interoperability including actual Windows/Linux paths; the current Python reference tests stable examples only. Parameter and log strings are not filename-normalized. Keep timestamps as UTC text on the wire, with chronological comparisons using exact fractional time; do not round to JavaScript millisecond or .NET tick precision. Enforce date-time validity and existing length cap. Production chronology parity remains to be tested.

## Traceability and release gates

| Architecture requirement | Contract evidence | Production acceptance still required |
|---|---|---|
| QEC-R01 request/job authority | Closed schemas, injection rejection | Keycloak ownership and worker authentication |
| QEC-R02 immutable snapshot | Resolved source/digest and model snapshot tests | PostgreSQL revisions, archive/dataset bytes and retention |
| QEC-R03 mode rejection | Semantic capability tests | Admission service denies unimplemented modes |
| QEC-R04 ordered/idempotent lifecycle | Reference coordinator, replay/fencing, canonical regressions | Atomic DB transactions and crash consistency |
| QEC-R05 timeout/cancel | Deadline, stop and recovery reference scenarios | Linux process-tree termination, watchdog and cleanup |
| QEC-R06 immutable approved environment | Job/specification fields and limit checks | Real environment digest and entitlement enforcement |
| QEC-R07 tenant isolation | Authority contract only | Adversarial isolation, egress and host security tests |
| QEC-R08 bounded outputs | Artifact/log schema and semantic budgets | Real byte/size enforcement and safe delivery |
| QEC-R09 reproducibility | Snapshot/environment/dataset references, matching results | Replay controlled inputs and record provenance |
| QEC-R10 trading authority | User result provenance restrictions | Trusted engine authorization, no portfolio/arena side effects |
| QEC-R11 compatibility | Four-language harness and numeric regression | Full adapter run plus production nested DTOs and ingress parity |
| QEC-R12 end-to-end script | Contract definition only | Real isolated CPython execution, output, result and cleanup |

No changes to application frontend, database, Rust runner behavior, SDK, trading modules or Docker. Reference tests are not runtime tests. Recovery success without durably verified staged result stays deferred; no automatic post-claim redispatch. Provider licensing, actual worker sizing, environment versions, transport and artifact storage remain decisions for later phases.

Run all five test scripts from repository root with existing contract virtualenv. Expected counts: 175 structural (23 schemas, 60 valid, 115 invalid), 92 semantic, 67 lifecycle, 39 wire/audit regression, 69 cases per compatibility adapter (276 full; 138 Python+TypeScript partial). Totals 511 with two adapters, 649 with all four, excluding two repeated precision probes from the compatibility harness. Default compatibility execution must not skip languages. Phase 3.9 requires the complete Windows run and review; do not claim the contract frozen with a partial run. The schema and reference corrections are intentionally pre-freeze breaking restrictions for previously unsupported unsafe numeric payloads.
