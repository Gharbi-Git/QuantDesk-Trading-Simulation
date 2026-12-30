# Phase 9B — Private evidence intake and terminal mapping checkpoint

## Status and baseline

Changed-files-only package, based on original archive commit `a970755`, the validated Phase 9 admission package (`93a59e1`) and the validated P9B coordinator foundation including the `Assert.Single` analyzer correction. This is **not complete P9B** or a native execution deployment. It introduces actual authenticated private evidence intake and a reference-compatible C# terminal mapper, not native dispatch. All prior migrations remain intact. No changes under `apps/web`, exchange engine, portfolio or settlement modules. No secret/configuration file included.

Migration: `20261211190000_ResearchWorkerEvidenceIntake` after `20261211180000_ResearchCoordinatorFoundation`.

## Implemented

- Parse the twelve existing `qd-local-worker-v1` request shapes from the Rust service: health, claim, resolveClaim, decline, progress, renew, stopAck, outputReport, result, reconciliationRequired, recoverGrant, recovered. Reject unknown and duplicate properties, incorrect identities, invalid counters, malformed Unicode, unsupported operation, oversized messages, mismatched output report IDs and sequence. HTTP admission still refuses unimplemented operations.
- Authenticate using the registered worker credential hash before accepting a large request body, then bind worker ID and recheck the credential under an authority transaction and worker row lock for intake.
- Keep `health` response `ready=false`. Do not expose claim, renewal, progress, stop acknowledgement or recovery-grant mutation RPCs before the remaining authority and native evidence requirements are met.
- Add durable private delivery records (`research_worker_deliveries`) with primary key `(worker_id,request_id)`, original UTF-8 JSON payload stored in `bytea`, SHA-256 hash, original attempt/fence, receipt disposition, sequence and receipt timestamp. `bytea` preserves exact lexical content, including escaped NUL and Unicode, without JSONB normalization. No public QEC sequence is assigned to these records.
- Private output candidates: only an already committed attempt with current authority, ordered contiguous sequence, deterministic Rust report ID, 16 KiB decoded per chunk, 4096 maximum candidates, 3 MiB decoded cumulative bound, 24 MiB stored raw cumulative bound; 128 KiB envelope ceiling. Exact replays can return their prior receipt without mutation after fencing. Conflicting duplicates, foreign identity and sequence gaps reject. An output candidate is not proof of native launch.
- Result candidate: verify immutable researcher/source/revision/entry/environment binding and reconstruct exact stdout/stderr from accepted private candidates when gate release was reported. Persist then fence and enter RECONCILING. Return HTTP 503, intentionally **not an accepted result ACK**, because no authoritative process-start/cleanup evidence resolver is implemented yet. The Rust worker must retain its original journal; this prevents false terminal publication and capacity release.
- ReconciliationRequired: persist the authenticated bound uncertainty record and quarantine, ACK its exact delivery only after commit. The Rust journal retains the attempt for recovery; no recovery grant or release is issued in this package. New stale deliveries reject; exact previously accepted receipts replay without new authority. One terminal candidate per attempt; later recovery requires a separate verified recovery protocol.
- Add `QecTerminalMapper`: pure C# initial-batch port of `qec_terminal.py`, with separately provided resolved facts, exact fractional UTC ordering, bounded Unicode scalar chunks, stop and cleanup checks, no invented timestamps or peak memory measurements, and deterministic report IDs. It deliberately does NOT accept evidence from a researcher, publish reports, arbitrate accepted prefixes, resolve facts, implement recovery or claim native success. The C# caller must eventually supply verified facts transactionally. The mapper is not currently wired to publication.
- Add ten shared synthetic mapper fixtures generated using the actual Python W8 mapper and validated with its QEC schema and semantic oracle. Add C# compatibility tests and private parser rejection tests, plus two cases of PostgreSQL/HTTP durable intake, output replay and quarantine. Existing coordinator acceptance-only claim store remains guarded to `quantdesk_m03_test` and is still not exposed to the worker adapter.

## Known limitations / remaining B tasks

| Task | Status after this patch |
|---|---|
| B1–B2 | Previously validated foundation; intake adds private delivery persistence and credential binding. Full active/released attempts and credential lifecycle still pending. |
| B3 | All 12 v1 request shapes parsed; only health/output/result/uncertainty handled. Other RPC handlers not implemented. |
| B4–B7 | Existing internal prelaunch claim/lease/fence foundation; no native dispatch, running deadline or full resource accounting. |
| B8–B9 | Existing stop intent and reconciliation; no full stop ACK/recovery grant/recovered path. |
| B10 | Actual verified Python exec/exit observation and durable cleanup evidence resolver still required. Docker container start is gate start, not Python exec. |
| B11 | Private candidate sequence and pure initial QEC mapper implemented; production QEC report ingestion and accepted-prefix arbitration still required. |
| B12 | Durable private captured text candidates; no public native stdout/stderr/result publication or retention yet. |
| B13 | Private intake receipts and exact replay implemented; no terminal result acceptance ACK or recovery grants. |
| B14–B15 | Persistent approved environment registry, pre-claim readiness, preparation, reservation release and eviction remain pending. |
| B16 | Source-level tests and reference regression only; real Rust/.NET/PostgreSQL/Linux execution acceptance remains pending. |

Do not change `ready` to true, enable dispatch, fake timestamps, acknowledge ordinary unverified results, or clear a worker journal to bypass this gate. A quarantined attempt may remain indefinitely; do not run this checkpoint as a production execution service. The existing one-attempt owner uniqueness remains intentional until verified capacity release is implemented. Because a native result cannot currently settle, this package is appropriate only for the controlled development/test checkpoint. The raw payload contains researcher output: do not log or expose it; retention policy remains to be implemented.

## Validation already performed in the authoring environment

- Existing QEC JSON schema validation: 23 schemas, 60 valid + 115 invalid fixtures passed.
- Semantic checks: 92 passed.
- Lifecycle: 67 passed.
- Wire policy: 39 passed.
- W8 Python reference: 14 tests passed (13 existing plus one new fixture parity test covering 10 batches and 55 schema-validated reports).
- Snapshot/new designer: exact static model-body comparison. This does not replace EF Core runtime model validation.
- No .NET SDK, PostgreSQL, Docker or Rust toolchain in authoring environment. New C# tests, compilation and database migration were not executed. Python checks are not a substitute for these acceptance checks.

## Windows acceptance instructions

Extract at `C:\QuantDesk-Trading-Simulation` after reviewing the previous commit and uncommitted files. Keep only intended changes. Run in PowerShell from the repository root. Do not enable the real worker or production admission.

```powershell
Set-Location C:\QuantDesk-Trading-Simulation
git status --short
git diff --check
dotnet build .\apps\api\QuantDesk.sln -warnaserror
```

Stop on any failure. Then:

```powershell
$modules = '.\apps\api\src\QuantDesk.Modules'
$api = '.\apps\api\src\QuantDesk.Api'
dotnet ef migrations has-pending-model-changes --project $modules --startup-project $api --context QuantDeskDbContext
```

Expect no changes. If the manually authored snapshot differs, inspect the exact model mismatch; do not remove the previous migration. Generate migration SQL and review it:

```powershell
dotnet ef migrations script 20261211180000_ResearchCoordinatorFoundation 20261211190000_ResearchWorkerEvidenceIntake --project $modules --startup-project $api --context QuantDeskDbContext --output "$env:TEMP\qd-p9b-evidence.sql"
code "$env:TEMP\qd-p9b-evidence.sql"
```

Verify that both test variables point to their exact dedicated local databases before running migrations. Do not display the credentials.

```powershell
$expected = @{ QD_TEST_CONNECTION_STRING = 'quantdesk_test'; QD_M03_TEST_CONNECTION_STRING = 'quantdesk_m03_test' }
foreach ($name in $expected.Keys) {
    $value = [Environment]::GetEnvironmentVariable($name)
    if ([string]::IsNullOrWhiteSpace($value)) { throw "$name missing; load the previously configured local test connection strings." }
    $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
    $builder.ConnectionString = $value
    if ($builder['Host'] -notin @('127.0.0.1','localhost') -or $builder['Database'] -ne $expected[$name] -or [int]$builder['Port'] -ne 5433) { throw "Unexpected test database for $name" }
    Write-Host "$name verified" -ForegroundColor Green
}
```

```powershell
dotnet ef database update --project $modules --startup-project $api --context QuantDeskDbContext --connection $env:QD_M03_TEST_CONNECTION_STRING
if ($LASTEXITCODE -ne 0) { throw 'M03 migration failed' }
dotnet ef database update --project $modules --startup-project $api --context QuantDeskDbContext --connection $env:QD_TEST_CONNECTION_STRING
if ($LASTEXITCODE -ne 0) { throw 'General test migration failed' }
foreach ($database in @('quantdesk_test','quantdesk_m03_test')) {
    Write-Host "Checking $database"
    'SELECT * FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 3;' | docker compose -f infra/compose/compose.yaml exec -T postgres psql -U postgres -d $database
}
```

Both histories should contain `20261211190000_ResearchWorkerEvidenceIntake`. Only dedicated test DBs may be updated. Down migration refuses to delete existing private evidence.

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build --filter 'FullyQualifiedName~ResearchWorkerEvidenceTests' --logger 'console;verbosity=normal'
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build --filter 'FullyQualifiedName~ResearchCoordinatorFoundation|FullyQualifiedName~ResearchExecutionAdmission' --logger 'console;verbosity=normal'
```

New unit cases expected: 7 (one fixture parity test, one chronology/rejection test, four malformed message theory cases, one operation/identity test). New integration cases expected: 2. If targeted tests pass, run all three suites. Expected count relative to 969/7/565 baseline: 976 unit, 7 architecture, 567 integration (1550 total), subject to actual discovery.

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build
dotnet test .\apps\api\tests\QuantDesk.ArchitectureTests --no-build
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build
```

Optional local reference verification:

```powershell
Push-Location .\services\strategy-runner\tools\worker
python -m unittest test_qec_terminal test_cache_maintenance test_qec_terminal_fixtures
Pop-Location
```

Review and commit only after actual checks pass. The commit must be described as evidence-intake and QEC mapper checkpoint, not as complete P9B. Keep native dispatch disabled and frontend untouched.
