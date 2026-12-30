# P9B.5 — Local observed Python execution acceptance

## Scope and safety boundary

This is a complete changed-file patch for the next restricted acceptance checkpoint, not completed P9B or production execution. Baseline: validated immutable assignment acceptance, with prior Windows conditional-compilation fixes. No frontend changes or new external dependencies. Keep ordinary application and worker acceptance flags disabled. The existing stop-only acceptance remains the default when the assignment switch is enabled without observed runs. Production dispatch is not authorized by this patch.

The new local pilot is limited to Development, an explicitly nominated worker and synthetic project, an approved environment digest, configured immutable runtime image ID and loopback PostgreSQL `quantdesk_m03_test`. The worker must advertise `observed-process-v1` explicitly. The image is checked against the configured ID at terminal settlement; the trusted worker must also be configured with the matching verified image before launch. There is no claim that this provides remote attestation.

### Implementation

- The immutable assignment handshake can issue a bounded RUN_ALLOWED lease in the separately enabled pilot. The claim receipt binds the pilot scope; renewal IDs are sequential and replay cannot renew an expired or revoked grant. Old stop-only clients cannot obtain run authority. One active or quarantined attempt per nominated worker. Existing archive verification and ownership checks remain mandatory.
- Linux native process observation uses the already pinned process directory, exact released Python command line, and cgroup membership. Observation during the gate release RPC and subsequent polling does not mistake signal acknowledgement or Docker container start for Python launch. Verified initial-process exit is separately observed. Evidence includes version, method, runtime container identity, host PID, Unix seconds and nanoseconds. Timestamps describe observations, not exact kernel transition times. A very short execution can exit before a trusted start is observed; it remains uncertain and is not published as success.
- Durable authenticated Running progress is bound to the committed claim and attempt; matching observation and run-lease evidence are required before terminal publication. An accepted stop cannot be undone by delayed progress. Running authority is bounded by the preparation/absolute deadlines and the running observation window; the native execution watchdog remains independent. Stop-only cleanup authority is bounded. Missing or contradictory evidence cannot release capacity.
- A verified result must match the accepted start, same pinned process/initial exit, source revision, environment, runtime image, output candidates and native cleanup. The coordinator's already committed stop wins. Terminal mapper generates ordered QEC reports. Result, output events, finalization, completion, durable receipt and capacity release are committed together. Replays do not duplicate public effects. Uncertain results are fenced and remain RECONCILING. stdout/stderr publication occurs at finalization, not streaming.
- Future prelaunch settlements no longer emit terminal STATE_CHANGED (QEC uses EXECUTION_COMPLETED for terminal state); existing historical records are preserved. A new migration updates five check constraints, permitting RUNNING, SUCCEEDED, progress receipts, output events and terminal batches. It does not rewrite earlier migrations or historical results. Downgrade that would discard incompatible history is intentionally rejected.
- New portable Rust test checks exact released argv. New ignored Linux native test exercises actual Docker Python launch/exit observation with a three-second script, output and cleanup. E75A/E75C acceptance selects this test. Four PostgreSQL/TestServer cases supply synthetic trusted evidence to check success, cancellation, absent start and wrong image. One .NET unit test verifies observation shape and chronology. **The actual Rust worker-to-API-to-Python pipeline is not yet proven by these separate tests.**

## Windows verification

First commit the validated prior checkpoint. Extract into the root, review changes, and run the following commands from the repository root. Stop on any error. Do not enable pilot settings for routine tests.

```powershell
Set-Location C:\QuantDesk-Trading-Simulation
git status --short
git diff --check
dotnet build .\apps\api\QuantDesk.sln -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$modules = '.\apps\api\src\QuantDesk.Modules'
$api = '.\apps\api\src\QuantDesk.Api'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet ef migrations has-pending-model-changes --project $modules --startup-project $api --context QuantDeskDbContext
if ($LASTEXITCODE -ne 0) { throw 'EF model check failed' }
dotnet ef migrations script 20261211200000_ResearchVerifiedPrelaunchSettlement 20261211210000_ResearchObservedRunAcceptance --project $modules --startup-project $api --context QuantDeskDbContext --output "$env:TEMP\qd-p9b-observed-run.sql"
if ($LASTEXITCODE -ne 0) { throw 'Migration script failed' }
code "$env:TEMP\qd-p9b-observed-run.sql"
```

Review the migration SQL. Apply to the two local **test databases only**. Use the existing direct connection strings from prior acceptance; do not print passwords. If missing, reconstruct them from `QD_APP_DB_PASSWORD` in `infra/compose/.env` using the previously verified direct string method (the generated hexadecimal password is required for the guard below).

```powershell
$expected = @{ QD_TEST_CONNECTION_STRING = 'quantdesk_test'; QD_M03_TEST_CONNECTION_STRING = 'quantdesk_m03_test' }
foreach ($name in $expected.Keys) {
    $value = [Environment]::GetEnvironmentVariable($name)
    $prefix = "Host=127.0.0.1;Port=5433;Database=$($expected[$name]);Username=qd_app;Password="
    if ([string]::IsNullOrWhiteSpace($value) -or -not $value.StartsWith($prefix) -or $value.Substring($prefix.Length) -notmatch '^[a-fA-F0-9]+$') { throw "Unexpected test connection: $name" }
    Write-Host "$name verified"
}
Remove-Variable value,prefix
foreach ($name in $expected.Keys) {
    dotnet ef database update --project $modules --startup-project $api --context QuantDeskDbContext --connection ([Environment]::GetEnvironmentVariable($name))
    if ($LASTEXITCODE -ne 0) { throw "Migration failed: $name" }
}
foreach ($database in @('quantdesk_test','quantdesk_m03_test')) {
    'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 2;' | docker compose -f infra/compose/compose.yaml exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d $database
    if ($LASTEXITCODE -ne 0) { throw "Migration verification failed: $database" }
}
```

Both histories should show `20261211210000_ResearchObservedRunAcceptance` above `20261211200000_ResearchVerifiedPrelaunchSettlement`. No production/application database update is required.

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build --filter 'FullyQualifiedName~ResearchWorkerEvidenceTests'
if ($LASTEXITCODE -ne 0) { throw 'Unit acceptance failed' }
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build --filter 'FullyQualifiedName~ResearchCoordinatorFoundation|FullyQualifiedName~ResearchExecutionAdmission' --logger 'console;verbosity=normal'
if ($LASTEXITCODE -ne 0) { throw 'Coordinator acceptance failed' }
cargo fmt --manifest-path services/strategy-runner/Cargo.toml
cargo test --manifest-path services/strategy-runner/Cargo.toml --locked --offline
if ($LASTEXITCODE -ne 0) { throw 'Windows Rust regression failed' }
cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked --offline -- -D warnings
if ($LASTEXITCODE -ne 0) { throw 'Windows Clippy failed' }
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build
dotnet test .\apps\api\tests\QuantDesk.ArchitectureTests --no-build
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build
```

Expected increments over previous reported counts: one .NET unit, four .NET integration and one portable Rust test. Expected totals 979 unit, 7 architecture, 576 integration (1562 .NET), 466 Windows Rust. Counts and passes must be established by the actual toolchains.

## Linux native acceptance

Use the established trusted Docker Desktop Linux acceptance workflow and existing verified provisioner/runtime/dependency images. Rebuild test and acceptance images; do not run with stale images. See `services/strategy-runner/tools/worker/W8.md` for prerequisites. Use only the dedicated acceptance environment, never the production host. The W8F clean-host script must not be run against a host serving research users.

```powershell
docker build --target test -f infra/docker/strategy-runner.Dockerfile -t quantdesk-strategy-runner:m05-test .
if ($LASTEXITCODE -ne 0) { throw 'Linux test image failed' }
$CliImage = (docker image inspect docker:cli --format '{{index .RepoDigests 0}}').Trim()
docker build --build-arg "CLI_IMAGE=$CliImage" --build-arg "TEST_IMAGE=quantdesk-strategy-runner:m05-test" -f infra/docker/strategy-runner-acceptance.Dockerfile -t quantdesk-strategy-runner:m05-acceptance .
if ($LASTEXITCODE -ne 0) { throw 'Acceptance image failed' }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\services\strategy-runner\tests\e7_native_acceptance.ps1 -Checkpoint E75C
if ($LASTEXITCODE -ne 0) { throw 'E7 native acceptance failed' }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\services\strategy-runner\tests\w_native_acceptance.ps1 -Checkpoint W8F -CleanHostServiceAcceptance
if ($LASTEXITCODE -ne 0) { throw 'W8F native acceptance failed' }
```

New marker: `M05_P9B_PINNED_PROCESS_OBSERVATION_OK`. Verify real output, pinned process identity, native exit evidence and cleanup. Windows success alone does not exercise Linux-only code.

## Manual combined pilot — gated follow-up after automated acceptance

Keep flags off until the above passes. Use a dedicated synthetic project, dedicated test worker identity and journal, verified ready Python Core environment and matching pinned runtime image, trusted TLS and synchronized clocks. API Development connection `ConnectionStrings__QuantDesk` must point to `quantdesk_m03_test` on loopback. The API options are `ResearchExecution:EnableAdmissionAcceptance=true`, `ResearchExecution:AssignmentAcceptance:Enabled=true`, `EnableObservedRuns=true`, `WorkerId`, `ProjectId`, `EnvironmentDigest`, `RuntimeImageId` under AssignmentAcceptance; `ResearchExecution:ApprovedEnvironments` must contain the verified environment. The worker has a default-false `observedRunAcceptance` setting (camel case in its settings JSON). Configure matching verified runtime image before authorizing any assignment. Use a real authenticated researcher API submission of the saved immutable test revision (e.g. `import time; print("QD pilot"); time.sleep(3)`). Observe durable RUNNING, stdout, terminal state and result; check attempt release and journal acknowledgement. This document does not provide a fully automated combined native acceptance harness. Do not manually clear a journal, bypass TLS, force capacity release or retry an uncertain committed attempt. A fast exit, missing proof, invalid capture, clock skew, restart or transport interruption can leave a quarantined attempt requiring future recovery authority. NUL-containing output and other unsupported output representations still require acceptance/hardening.

## Packaging validation and remaining work

All 388 existing Python contract/reference cases passed in the authoring environment: 175 schema fixtures across 23 schemas, 92 semantic checks, 67 lifecycle tests, 39 wire policy tests and 15 worker reference tests. These do not compile or validate the new C#/Rust implementation. The authoring environment has no .NET, Rust or Docker toolchains. No live database migration or native execution was performed here. The new migration designer/snapshot were generated by static changes, not by running EF; verify with EF locally.

Production dispatch, complete trusted fast-exit proof, scoped recovery grants, worker restart/partition reconciliation, production dependency readiness/preparation/reservations, comprehensive resource and race acceptance, combined authenticated HTTPS native acceptance, benchmarking and deployment remain incomplete. Frontend integration remains out of scope. Do not merge as production-ready.
