# M05 Phase 9B — Coordinator persistence and prelaunch authority foundation

## Status and installation boundary

This is an incremental changed-files-only package **after the validated Phase 9 admission foundation**. It is not the full B1–B16 implementation and it does not enable the real worker to claim or execute jobs. The admission baseline ZIP must already be applied. The original 20261211170000 admission migration and all older migrations are preserved. No frontend, Rust, exchange, portfolio or public QEC schema files are changed.

New migration: `20261211180000_ResearchCoordinatorFoundation`.

The `.NET` SDK, PostgreSQL server and Docker are not available in the authoring environment. The C# compilation, EF model equivalence, new SQL migration execution and integration tests have **not** been run. The earlier validated admission baseline does not prove this new package compiles or passes. Review and validate on the local Windows development machine before committing. Do not apply to an application/production database yet.

## Implemented behavior

- Existing immutable logical execution specifications and owner/project/revision/archive references are retained.
- The new persistent worker registry stores an ID, a unique administrator-assigned host ID, an enabled flag, a unique SHA-256 verifier of a high-entropy service bearer token, and a bounded slot count. No plaintext service credential is stored. Authentication requires the named registered worker's credential and a HTTPS request, independent of browser role. It replaces the previous configuration-only health gate; the old `ResearchExecution:WorkerHealth:*` configuration no longer authenticates a worker.
- `health` uses the existing `qd-local-worker-v1` envelope. A valid registered worker receives the existing three-field health reply with `ready: false`. The real Rust daemon intentionally cannot start claims or journal recovery until all required authority/evidence operations are integrated. Other private operations remain rejected. The health ingress limit remains 64 KiB because this is not a general job/evidence transport.
- Physical attempt records bind a logical execution, owner, worker, immutable claim time, fixed preparation/absolute deadlines, renewable lease expiration, and quarantine/fence facts. The database enforces one attempt per execution, and one reserved attempt per researcher. An attempt remains reserved even when fenced. There is intentionally no release or re-execution method in this foundation.
- New claim/renewal receipt tables bind request identities and record accepted dispositions. A repeated claim can return its original identity only to the internal acceptance caller. A conflicting request is rejected. A repeated renewal does not extend the original expiry or revive an outdated run directive.
- `ResearchCoordinatorStore` is a direct **test-only prelaunch** service: it is not registered with API dependency injection, not exposed as an endpoint, returns no source payload or `Job`, and verifies a local dedicated `quantdesk_m03_test` database before mutating. It serializes with the existing admission advisory lock, selects an oldest eligible queued execution from the bounded queue, excludes expired/deleted projects and researchers with a reserved attempt, checks a caller-supplied fixture readiness set, checks configured worker slots and a conservative global attempt bound, and commits a synthetic attempt and claim receipt atomically. Readiness is a test input, not proof of a native dependency receipt. Do not wire this service into the Rust adapter.
- Renewable prelaunch leases and cancellation use server UTC with bounded fixed windows and the same transaction lock. A stage deadline that precedes/equalizes expiry latches the deadline stop; expiration or disabling the worker fences and quarantines the attempt. Renewal cannot release quarantine. Actual process-start/running/finalization timing is not implemented.
- Queued cancellation and expiry still publish the existing pre-claim QEC outcomes. Claimed cancellation records a stop intent and `STOPPING`, not a false terminal result. Expired claimed authority becomes `RECONCILING`. There are no post-claim terminal success/failure paths or native cleanup proofs in this package.
- Durable event rows replace reconstructed public events. The migration backfills the admission-only histories and stop request timestamps without changing prior public sequence numbers. New admission, cancellation, expiry, claim, stop and reconciliation events commit with the aggregate. Reads are bounded by the retrieved aggregate event sequence and reject an incomplete prefix. Retention/stream output and terminal worker reports are not implemented.
- The new unit and integration tests cover worker registration validation, mapping/indexes, real HTTPS test-host health authentication, invalid/foreign/revoked credentials, rejection of claim RPC, synthetic concurrent claims, conflict replay, bounded lease replay, cancellation, fencing, reservation retention and persistent event replay. The admission persistence test cleanup now removes the new event FK dependents first. Coordinator/admission persistence tests are serialized to avoid advancing each other's simulated clock through shared expiry scans.

## Scope by checkpoint

| B task | This package | Still required |
|---|---|---|
| B1 | Physical attempts, claim/renewal records, partial lifecycle, migration and event journal | Running/finalizing/verified claimed terminal state machine, full persistence constraints |
| B2 | Persistent registry and hashed bearer health authentication | Full service credential lifecycle, recovery authorization, authenticated mutating operations, operational provisioning/rotation audit |
| B3 | Existing health wire operation only | All mutating/recovery RPCs, large bounded payloads, exact cross-language compatibility and readiness split |
| B4 | Atomic test-only claim selection and immutable receipts | Production job assignment, source delivery, resolveClaim/decline RPC, readiness/ownership races with native allocations |
| B5 | Test-only per-owner, per-worker slot and global attempt bounds | Actual multi-resource budgets, worker capability checks, environment reservations, verified release |
| B6 | Test-only prelaunch renewal, deadline and lease persistence | Real renewal RPC, native monotonic/UTC reconciliation, actual running/finalization deadline authority |
| B7 | Sticky fence and retained quarantine | Full attempt/report/lease/recovery fencing, native race acceptance |
| B8 | Claimed cancellation stop intent and queued cancellation | stopAck, running/finalization arbitration and real termination proof |
| B9 | Reconciliation state and retained reservations | Recovery grants, trusted native reconciliation, reboot/crash acceptance, capacity release |
| B10 | Not implemented | Trusted native process-start/exit and cleanup evidence; independent worker-crash watchdog acceptance |
| B11 | Persistent public lifecycle events only | Private evidence/report ingestion, C# QEC terminal mapping and ordered report replay |
| B12 | Existing pre-claim result API preserved | Real stdout/stderr, trusted terminal publication and retention |
| B13 | Claim/renewal disposition persistence in test path | All worker delivery ACKs, ordered report/result receipt transaction and replay |
| B14 | Existing config-based environment identities unchanged | Authoritative immutable catalog, approval and readiness |
| B15 | Test-only readiness filtering, no mutation | Real pre-claim preparation protocol, readiness receipts, environment reservation/release, safe eviction |
| B16 | New test sources and offline reference regression | Full real API + native worker acceptance, actual benchmark and deployment tests |

## Important implementation limits

1. The Rust service currently reports `Preparing` and final native evidence but its private `Evidence` does not carry all independently observed process timestamps and durable evidence references required by `tools/worker/qec_terminal.py`. Do not invent them from receipt timestamps. The private protocol must be extended coherently on both sides.
2. The existing worker startup health operation blocks its recovery journal replay when `ready` is false. A future compatible protocol must distinguish recovery readiness from claim readiness. This package deliberately does not let an incomplete coordinator authorize a native attempt.
3. A committed claim cannot silently return to QUEUED under QEC MVP. Cold preparation must occur before a committed physical claim. The acceptance readiness set is synthetic and is not a production environment protocol.
4. The global advisory lock is a deliberately conservative implementation choice. Registration/disable/rotation operations must use the same lock before authority is exposed. The registry has no public administrative HTTP API. The current schema is a single-credential-per-worker model, not a multi-key audited credential rotation implementation.
5. Attempt capacity is permanently reserved in the foundation until future verified-recovery/terminal release is implemented. The unconditional unique owner index is appropriate for this nonterminal-only test path; future migration must introduce a release disposition and partial active-owner uniqueness. Never clear real attempt rows to free capacity.
6. Existing public API admission remains development-only and disabled by default. Do not turn it on in a production deployment. The test-only store does not authorize native Docker work, even when its lease disposition says RUN_ALLOWED.
7. Existing validated test-only synthetic claim and renewal states in the new acceptance tests do not demonstrate native execution. No claimed execution can publish a result in this package.
8. The manually authored EF snapshot and designer must be validated with `has-pending-model-changes` before migration execution; if the check fails, stop and compare the generated EF model rather than rewriting migration history or suppressing the check.

## Validation on Windows (PowerShell)

Extract the archive at `C:\QuantDesk-Trading-Simulation` only after committing/reviewing the validated admission baseline. Inspect `git status --short`, `git diff --check`, and the changed-file manifest. Existing `.env` files, secrets and the frontend must remain untouched.

```powershell
Set-Location C:\QuantDesk-Trading-Simulation
$modules = '.\apps\api\src\QuantDesk.Modules'
$api = '.\apps\api\src\QuantDesk.Api'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet build .\apps\api\QuantDesk.sln -warnaserror
```

Stop on any failure. Validate the model:

```powershell
dotnet ef migrations has-pending-model-changes --project $modules --startup-project $api --context QuantDeskDbContext
```

Inspect the migration SQL before applying it:

```powershell
dotnet ef migrations script 20261211170000_ResearchExecutionAdmission 20261211180000_ResearchCoordinatorFoundation --project $modules --startup-project $api --context QuantDeskDbContext --output "$env:TEMP\qd-p9b-coordinator.sql"
code "$env:TEMP\qd-p9b-coordinator.sql"
```

Reuse the previously configured session-local test connection strings; do not print them. Verify they are local and identify only the dedicated test DBs:

```powershell
foreach ($pair in @(@{Name='QD_M03_TEST_CONNECTION_STRING'; Database='quantdesk_m03_test'}, @{Name='QD_TEST_CONNECTION_STRING'; Database='quantdesk_test'})) {
    $value = [Environment]::GetEnvironmentVariable($pair.Name)
    if ([string]::IsNullOrWhiteSpace($value)) { throw "Missing $($pair.Name)" }
    $parsed = [System.Data.Common.DbConnectionStringBuilder]::new()
    $parsed.ConnectionString = $value
    if ($parsed['Database'] -ne $pair.Database -or $parsed['Host'] -notin @('localhost','127.0.0.1')) { throw 'Unexpected test database target' }
    Write-Host "$($pair.Name): verified local test target"
}
Remove-Variable value, parsed
```

Run separately and stop if either fails:

```powershell
dotnet ef database update --project $modules --startup-project $api --context QuantDeskDbContext --connection $env:QD_M03_TEST_CONNECTION_STRING
dotnet ef database update --project $modules --startup-project $api --context QuantDeskDbContext --connection $env:QD_TEST_CONNECTION_STRING
```

Use stdin to preserve SQL quoting on Windows PowerShell:

```powershell
foreach ($database in @('quantdesk_test','quantdesk_m03_test')) {
    'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 2;' | docker compose -f infra/compose/compose.yaml exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d $database
    if ($LASTEXITCODE -ne 0) { throw "Migration verification failed for $database" }
}
```

Both should show `20261211180000_ResearchCoordinatorFoundation`.

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build
dotnet test .\apps\api\tests\QuantDesk.ArchitectureTests --no-build
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build --filter 'FullyQualifiedName~ResearchCoordinatorFoundation|FullyQualifiedName~ResearchExecutionAdmission' --logger 'console;verbosity=normal'
```

Then, if green, full integration regression:

```powershell
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build
```

The package adds two unit tests and two integration tests, and adjusts one existing integration test's cleanup/collection. Expected counts if the earlier baseline is unchanged are 969 unit, 7 architecture, 565 integration tests. These are expected counts, NOT observed results. Native worker acceptance is not part of this package; do not start real dispatch or claim full Phase 9B completion.
