# QEC v1.0 — Cross-language compatibility (3.8C)

Draft until 3.9. Test-only transport-independent serializers, not production DTOs, API handlers, Rust execution code or Python SDK. Requires the complete 3.7A–C and 3.8A–B packages. No preceding schema, manifest, fixture, dependency, or application source is overwritten.

## Verification

From repository root, using the existing Python contract-test virtual environment, Node and the frontend's installed TypeScript compiler, the existing .NET SDK (net10.0), and the existing Rust strategy-runner toolchain and lockfile:

```powershell
$python = "$env:LOCALAPPDATA\QuantDesk\qec-contract-tests\Scripts\python.exe"
& $python -B tests/contracts/validate_qec.py
& $python -B tests/contracts/test_qec_semantics.py
& $python -B tests/contracts/test_qec_lifecycle.py
& $python -B tests/contracts/test_qec_compatibility.py
```

Check each exit code before proceeding. The compatibility command defaults to all four languages; it fails on missing tools, compiler or adapter errors, changed values, unknown cases, or invalid schema output. It does not silently skip toolchains. To deliberately run a partial check, pass `--languages python typescript`; use `--tsc <path-to-typescript/bin/tsc>` only if needed. Partial runs identify omitted languages. Rust uses the existing locked runner dependencies and target directory; no new crate or NuGet package is required. TypeScript compilation and .NET build output are isolated in a temporary directory. If the local TypeScript compiler is missing, `npm ci` from `apps/web` restores it; don't change package versions. The .NET target assumes the repository's 10.0 SDK and the C# serializer options supported by it.

Expected combined baseline (after successful Windows full run): 175 structural, 92 semantic, 67 lifecycle, 272 compatibility round trips (68 cases x 4), totaling 606 checks. The 2 expected precision-gap observations are not included as passing compatibility checks. A green fixture suite alone does not allow contract freeze.

## Design and coverage

- Use every valid fixture in the three manifests: 60 payloads across 20 concrete root envelope schemas (the remaining three schemas define reusable types). The test runner fails if those counts change; update deliberately after review. Also exercise eight structurally valid in-memory boundary mutations: maximum safe event/state sequence, Unicode logs including an astral character and combining characters, 18-digit fractional timestamps, maximum safe fencing generation, nested optional nulls and numeric/string values, exact long financial decimal strings, explicit empty optional inputs, and maximum worker report sequence.
- C# System.Text.Json and Rust Serde use explicit test-only typed root envelopes (strings, signed 64-bit integers, booleans and JSON values/arrays). C# uses explicit property names and omits absent nullable fields; Rust explicitly names wire fields and omits absent options. Unknown root members are disallowed. String enums are checked by the independent schema validator, not by generated C#/Rust enum types. Nested payloads remain JSON values; do not treat these as complete production models.
- TypeScript uses typed top-level interfaces, string-literal enum unions, runtime root field checks, native `JSON.parse` and `JSON.stringify`. Python uses strict JSON with duplicate-member and nonfinite-number rejection. It models Python SDK wire values only, not an implemented SDK API.
- Each adapter independently consumes the exact same original raw JSON payloads. Batch wrappers carry payload strings so the Python coordinator does not round numbers before handing them to other languages. The independent validator checks every emitted payload against its schema and compares complete decoded value trees with exact decimal numeric equality. Object key order, escaping style, whitespace, numeric spelling and negative-zero sign are not contractual; array order, decoded string characters, null vs omission, boolean vs number, and exact decimal mathematical values are. These are fixture round trips, not live service interoperability or full nested typed DTO coverage.
- Timestamps stay strings at the wire boundary, preserving the original fractional precision. Do not round-trip through JavaScript `Date` or `DateTimeOffset` when sub-millisecond/sub-tick precision must be preserved. Parsing for chronology is separate. Financial decimal strings stay strings, including trailing zeros. Counts/IDs/enum strings retain exact values and case.

## Observed numeric contract gaps — must resolve before 3.9

The existing schema allows generic parameter numbers outside the exact JavaScript integer domain, and accepts decimal literals that ordinary binary64 parsers round. The harness explicitly reproduces `9007199254740993` and `0.10000000000000001` changing during native JS round trips; these are expected gap diagnostics, not successful compatible cases. Existing dedicated count schemas already cap values at `9007199254740991`.

Proposed policy for 3.8D: restrict integral JSON parameters to interoperable safe integers; specify finite IEEE-754 binary64 semantics for approximate non-integer measurements, and represent exact monetary values, high-precision decimals and larger integers as strings with documented interpretation. Decide the admission rule on the original numeric lexemes, before a lossy parser; explicitly decide precision-loss and underflow handling. Do not silently round values, coerce user strings to numbers, or assume JSON Schema alone prevents rounding. Update the schemas, semantic reference and regression fixtures as appropriate after approving the policy. The exact cross-language canonicalization/idempotency hash scheme is not defined by this test: compare normalized values for these fixtures only, not serialized bytes. Unicode NFC/casefold path collision parity and timestamp arithmetic across all four runtimes remain open and require dedicated testing or a single authoritative server implementation before relying on them.

## Current verification status

Python and compiled TypeScript ran successfully against all 68 cases in the preparation environment (136 round trips), and the two numeric precision gaps were reproduced. Rust and .NET were unavailable there; their adapters are supplied for the native Windows repository run and have not been compiled or executed in the preparation environment. The complete four-language result is an expected baseline, not a verified claim. No Python execution sandbox, auth, network transport, database, runtime resource enforcement or production SDK implementation is tested here.
