# P9B — Native cleanup observation and verified prelaunch settlement

## Scope

Changed-file overlay based on the validated admission, coordinator (`36c6672`), and private evidence intake packages, including the previously accepted xUnit correction. The last evidence migration is `20261211190000_ResearchWorkerEvidenceIntake`. Apply only after that checkpoint is committed. This package is **not complete P9B or a deployable execution service**. No frontend or financial module changes.

New migration: `20261211200000_ResearchVerifiedPrelaunchSettlement`.

## Implemented

- Rust's trusted native execution owner attaches an optional version-1 `cleanupObservation` to the existing durable Evidence: `version`, `method`, `unixSeconds`, `nanoseconds`. Observations originate only on the existing no-allocation, verified sandbox/source removal, or verified recovery-inventory-absence paths. The latter two remain historical candidates; neither proves whether Python started. No Docker timestamp or gate signal is relabeled as Python exec time. Uncertain results do not settle. This is a trusted worker attestation, not cryptographic hardware attestation or an independently verified process-start observation.
- Old persisted journals remain deserializable: the optional field is omitted when absent. New Rust evidence is not accepted by the old strict C# parser: update backend first. The extension is versioned inside the private v1 envelope, not a change to frozen public QEC v1.0. Do not run mixed worker/backend versions for real execution.
- C# validates the extension strictly (method, version, exact nanoseconds, supported time range and consistency with native flags). The original payload remains durably stored and digest-bound to the worker, request and attempt.
- Only a current, authenticated, non-fenced attempt with `NEVER_ALLOCATED`, a verified pre-mutation failure/stop outcome, no launch, no output, no exit, no resource statistics, no runtime image and no contradictory native resource disposition may settle. The observation must be within the authoritative claim/receipt time interval; clock skew fails closed. The first persisted stop reason is authoritative; an attached stop directive must match it exactly. A worker's generic `neverAllocated` flag without the new observation cannot settle.
- Restricted initial QEC batch is mapped with the existing `QecTerminalMapper`. It is persisted in `research_worker_deliveries.qec_reports_json`, linked to the original raw payload and hash. Cleanup reference identifies the persisted candidate. Stop reference identifies the durable stop revision; report observedAt is the actual coordinator acceptance time, separate from the worker's cleanup observation time. This is not a general report journal and does not support accepted-prefix reconciliation.
- Atomic transaction: PREPARING/STOPPING -> FINALIZING -> FAILED/CANCELLED/TIMED_OUT, with public state/result/completion events, immutable result JSON and `released_at_utc` on the original attempt. Existing queued terminal histories keep their original sequence convention. One logical execution still has at most one attempt; released attempts no longer consume scheduler capacity, quarantined ones still do. No requeue. Only exact accepted delivery replay returns the original acknowledgement after release. New stale mutations reject.
- Durable `stopAck` endpoint now accepts only the current STOPPING directive revision, with worker/attempt/fence binding and exact replay. Stop acknowledgement alone neither proves termination nor releases capacity. The delivery terminal unique index is restricted to result/uncertainty operations so stop acknowledgements coexist with result history. Cross-operation request identities reject conflicts in the acceptance store.
- Earlier output and uncertain result paths remain unchanged in principle: launched results, even with verified resource removal observation, cannot publish success or receive a terminal acceptance ACK. Expired, fenced, invalid or uncertain results cannot release capacity. Health remains `ready=false`; claim/renew/progress/resolveClaim/recovery grants are not exposed to native dispatch. No production execution is authorized by this checkpoint.
- New C# tests: one parser/observation unit case; four PostgreSQL settlement cases (failure, cancellation with stop ACK/replay, future clock observation, expired lease), release and capacity reuse, immutable original result, conflicting replay, and preservation of launched quarantine. Existing C# launched-intake regression now includes cleanup observation. One Rust unit test for backward-compatible serialization, observation and contradictory flags. New Python reference test covers failure/cancellation batch, QEC lifecycle, result schema and reference capacity reuse.

## Outstanding blockers

N1 exact trusted Python exec and exit observations; N2 independently verifiable process/cgroup/cleanup binding and native acceptance; N3 real claim/resolveClaim/progress/renew/decline; N4 running-stage deadlines and complete authority; N5 recovery grants and recovered publication, crash-independent termination; N6 general QEC report journal, accepted-prefix arbitration, launched outputs and successful terminal publication; N7 persistent approved environment registry/readiness/preparation/reservations; N8 end-to-end real .NET/Rust/Linux acceptance. Neither this patch nor existing synthetic tests prove full native execution. No API or runtime deployment should be enabled yet.

## Validation already run by package author

- 23 public QEC schemas, 60 valid + 115 invalid fixtures: 175 pass.
- 92 semantic checks, 67 lifecycle checks, 39 wire-policy checks: pass.
- 15 Python W8/fixture/reference tests (14 prior + 1 new): pass. The new case validates both outcomes and public result schema against the Python reference, not the compiled C# implementation.
- Static migration designer/snapshot body equality, check-string alignment, git whitespace check, archive integrity. No .NET SDK, Rust compiler, PostgreSQL or Docker available in authoring environment. C# build, EF model, SQL migration, Rust compile, Clippy, and native execution remain unverified until the following tests pass.

## Local acceptance (PowerShell from repository root)

```powershell
Set-Location C:\QuantDesk-Trading-Simulation
git status --short
git diff --check
dotnet build .\apps\api\QuantDesk.sln -warnaserror
```

Stop on failure. Reuse the existing validated test connection strings. Do not print passwords. The earlier generic `DbConnectionStringBuilder` indexing failed in Windows PowerShell, so validate known directly constructed strings using exact expected prefix. If variables are missing, reconstruct them as in the last validated session from local `infra/compose/.env` (hexadecimal generated password). Do not use the production DB.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$modules = '.\apps\api\src\QuantDesk.Modules'
$api = '.\apps\api\src\QuantDesk.Api'
$expected = @{ QD_TEST_CONNECTION_STRING = 'quantdesk_test'; QD_M03_TEST_CONNECTION_STRING = 'quantdesk_m03_test' }
foreach ($name in $expected.Keys) {
    $value = [Environment]::GetEnvironmentVariable($name)
    $prefix = "Host=127.0.0.1;Port=5433;Database=$($expected[$name]);Username=qd_app;Password="
    if ([string]::IsNullOrWhiteSpace($value) -or -not $value.StartsWith($prefix,[StringComparison]::Ordinal) -or $value.Substring($prefix.Length) -notmatch '^[a-fA-F0-9]+$') {
        throw "Unexpected test connection configuration for $name"
    }
    Write-Host "$name verified"
}
Remove-Variable value,prefix
dotnet ef migrations has-pending-model-changes --project $modules --startup-project $api --context QuantDeskDbContext
dotnet ef migrations script 20261211190000_ResearchWorkerEvidenceIntake 20261211200000_ResearchVerifiedPrelaunchSettlement --project $modules --startup-project $api --context QuantDeskDbContext --output "$env:TEMP\qd-p9b-prelaunch.sql"
code "$env:TEMP\qd-p9b-prelaunch.sql"
```

Expect no pending changes. Review SQL then apply both dedicated test migrations:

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

New migration should be present in both histories. Down migration explicitly refuses to discard settlement/stop history.

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build --filter 'FullyQualifiedName~ResearchWorkerEvidenceTests' --logger 'console;verbosity=normal'
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build --filter 'FullyQualifiedName~ResearchCoordinatorFoundation|FullyQualifiedName~ResearchExecutionAdmission' --logger 'console;verbosity=normal'
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build
dotnet test .\apps\api\tests\QuantDesk.ArchitectureTests --no-build
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build
```

Expected counts relative to 976/7/567: 977 unit, 7 architecture, 571 integration (1555 total); targeted 8 unit and 10 integration. Actual discovery and successful results must be verified.

Rust has changed. Run formatting (review any changes), locked compilation/test and Clippy as in W8. Windows does not exercise Linux-only runtime modules. Then use the already established dedicated native acceptance host and W8F procedure from `services/strategy-runner/tools/worker/W8.md`. Do not run native host acceptance concurrently or use actual production worker credentials.

```powershell
cargo fmt --manifest-path services/strategy-runner/Cargo.toml
cargo test --manifest-path services/strategy-runner/Cargo.toml --locked --offline
cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked --offline -- -D warnings
Push-Location .\services\strategy-runner\tools\worker
python -m unittest test_qec_terminal test_cache_maintenance test_qec_terminal_fixtures test_verified_prelaunch_settlement
Pop-Location
```

Python reference expected: 15 tests. Native W8F uses the existing `w_native_acceptance.ps1 -Checkpoint W8F -CleanHostServiceAcceptance` only with the established isolated host configuration. Native acceptance is regression against fixture coordinator, not evidence of actual backend dispatch. No new Cargo dependencies or runtime image changes in this overlay.

Review all changed files and actual results before commit. Do not describe this commit as complete P9B; preserve native dispatch disabled.
