# P9B.6 — Restricted recovery authority acceptance

## Scope and baseline

Changed-file patch based on the delivered P9B.5 observed-run checkpoint, reported green by the developer. No new external dependencies, no frontend changes. This is **not production recovery or full P9B completion**. The existing single-worker, synthetic project, approved environment and loopback `quantdesk_m03_test` boundary remains in place. Recovery requires the additional default-false `ResearchExecution:AssignmentAcceptance:EnableRecovery` setting. Never turn on pilot configuration for production. Confirm P9B.5 was committed and its migration/native acceptance validated before extracting this patch. Formatting applied locally in previous steps may differ from the author's baseline; review your diff.

## Changes

* Recover grants are separate from normal run/stop leases. They bind the authenticated original worker, attempt and fence 1, researcher, immutable revision, source digest, approved environment and exact entry. Under the shared database authority lock, expire/fence the normal authority first; no grant before the previous lease has elapsed. Fence remains 2 on the server. Reconstruct immutable archive bytes using the original fence only for recovery. Existing journal exclusive-host lock and one registered worker per host are trusted deployment prerequisites, not remote attestation. Do not run two workers with different journals for the same identity/engine.
* Grants are persisted as private delivery receipts with a fixed 60-second expiry computed from the receipt timestamp. Exact replay returns remaining time, not another full TTL. No overlapping new grant for an attempt; bounded 128 grants per attempt. Normal execution requests do not regain authority. New recovery evidence must refer to the original grant ID plus `-evidence`, arrive within the grant window and contain the independently observed absence of execution/stage/verify containers, owned cgroup and source volume, as verified by the existing trusted native recovery implementation. Evidence timestamps are checked against the grant and receipt. Raw private evidence and grant records are retained. This is not a new public QEC report sequence.
* Lost claim responses can return a cleanup-only immutable job on `resolveClaim` after fencing and lease expiry. Rust persists its original record before clearing the inflight intent, and recovers rather than dispatching it. If no record can be reconstructed, it fails closed.
* Startup replays staged ordinary/recovery evidence first. A lost acknowledgement does not discard an already committed result. If replay fails or reports uncertainty, only a fresh recovery grant allows native cleanup. The worker retains the prior staged delivery until its replacement is synced and renamed. It clears the pending attempt only after an exact durable settlement acknowledgement. A partial temporary file still blocks recovery rather than being silently discarded.
* A verified recovery may atomically publish FAILED (or preserve the first committed cancellation/timeout/failure stop), terminal result and events, and release capacity **only** if launch is established by durable accepted Running observation, or nonlaunch is established by absence of any RUN_ALLOWED receipt in this guarded pilot. Known launched but unknown exit has no invented exit timestamp or code; output is UNAVAILABLE. Known nonlaunch has NOT_APPLICABLE output. If launch history is unknown, preserve cleanup proof without acknowledging completion, retain capacity and remain RECONCILING. Never infer success from cleanup or replay a claimed job. Keep the historical fence/quarantine marker after recovery; `ReleasedAtUtc` determines whether capacity is reserved.
* Migration `20261211220000_ResearchRecoveryAcceptance` extends two existing check constraints to accept recovery receipts and a release after fencing; no historical rows or migrations are rewritten. Downgrade refuses to remove recovery history. Migration designer and snapshot are edited statically and must be verified with actual EF.
* Three new PostgreSQL/TestServer theory cases cover lost claim, known launch with latched cancellation, and unknown launch. They check identity substitution, credential rejection, pre-expiry denial, grant expiry/replay, overlapping grant denial, stale renewal denial, missing grant/invalid observation rejection, terminal acknowledgement replay and capacity disposition. Native journal regression extends its existing Linux test. All evidence in the HTTP tests is synthetic. The native worker is not executed by the HTTP test.

## Validation instructions (PowerShell, repository root)

Stop on errors. Never apply migrations to the production/application DB for this acceptance checkpoint.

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
dotnet ef migrations script 20261211210000_ResearchObservedRunAcceptance 20261211220000_ResearchRecoveryAcceptance --project $modules --startup-project $api --context QuantDeskDbContext --output "$env:TEMP\qd-p9b-recovery.sql"
if ($LASTEXITCODE -ne 0) { throw 'Migration script failed' }
code "$env:TEMP\qd-p9b-recovery.sql"
```

Review the SQL. Configure both known local test connections directly (not with PowerShell's generic builder). The following expects the existing generated hexadecimal development password; never print it or share it in logs.

```powershell
$dbPassword = ((Get-Content .\infra\compose\.env | Where-Object { $_ -match '^QD_APP_DB_PASSWORD=' } | Select-Object -First 1) -replace '^QD_APP_DB_PASSWORD=', '').Trim()
if ($dbPassword -notmatch '^[a-fA-F0-9]+$') { throw 'Missing or unexpected local password format' }
$env:QD_TEST_CONNECTION_STRING = "Host=127.0.0.1;Port=5433;Database=quantdesk_test;Username=qd_app;Password=$dbPassword"
$env:QD_M03_TEST_CONNECTION_STRING = "Host=127.0.0.1;Port=5433;Database=quantdesk_m03_test;Username=qd_app;Password=$dbPassword"
Remove-Variable dbPassword
foreach ($name in @('QD_TEST_CONNECTION_STRING','QD_M03_TEST_CONNECTION_STRING')) {
    dotnet ef database update --project $modules --startup-project $api --context QuantDeskDbContext --connection ([Environment]::GetEnvironmentVariable($name))
    if ($LASTEXITCODE -ne 0) { throw "Migration failed: $name" }
}
foreach ($database in @('quantdesk_test','quantdesk_m03_test')) {
    'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 2;' | docker compose -f infra/compose/compose.yaml exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d $database
    if ($LASTEXITCODE -ne 0) { throw "Migration verification failed: $database" }
}
```

Expected latest migration in both: `20261211220000_ResearchRecoveryAcceptance`, above `20261211210000_ResearchObservedRunAcceptance`.

```powershell
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build --filter 'FullyQualifiedName~ObservedRunTransportCommitsOnlyBoundEvidence' --logger 'console;verbosity=normal'
if ($LASTEXITCODE -ne 0) { throw 'Observed-run and recovery acceptance failed' }
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build
if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed' }
dotnet test .\apps\api\tests\QuantDesk.ArchitectureTests --no-build
if ($LASTEXITCODE -ne 0) { throw 'Architecture tests failed' }
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build
if ($LASTEXITCODE -ne 0) { throw 'Integration regression failed' }
cargo fmt --manifest-path services/strategy-runner/Cargo.toml
cargo test --manifest-path services/strategy-runner/Cargo.toml --locked --offline
if ($LASTEXITCODE -ne 0) { throw 'Windows Rust tests failed' }
cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked --offline -- -D warnings
if ($LASTEXITCODE -ne 0) { throw 'Windows Clippy failed' }
```

Expected 7 targeted theory cases total; 979 unit, 7 architecture, 579 integration (1565 .NET), 466 Windows Rust. Actual totals must be confirmed. No new Windows Rust test; the journal test extension is Linux-only.

## Linux validation

Use the existing verified dedicated Docker Desktop acceptance environment only, not a host serving real users. Rebuild the test image (this executes cargo tests and strict Clippy on Linux). Follow the previous P9B.5 document and W8 guide for image prerequisites. Rebuild the acceptance image; run both E75C and W8F. Do not reuse stale acceptance images.

```powershell
docker build --target test -f infra/docker/strategy-runner.Dockerfile -t quantdesk-strategy-runner:m05-test .
if ($LASTEXITCODE -ne 0) { throw 'Linux test image failed' }
docker run --rm quantdesk-strategy-runner:m05-test cargo test --locked --offline --lib worker::journal::tests::lock_and_pending_marker_survive_restart
if ($LASTEXITCODE -ne 0) { throw 'Journal test failed' }
$CliImage = (docker image inspect docker:cli --format '{{index .RepoDigests 0}}').Trim()
docker build --build-arg "CLI_IMAGE=$CliImage" --build-arg "TEST_IMAGE=quantdesk-strategy-runner:m05-test" -f infra/docker/strategy-runner-acceptance.Dockerfile -t quantdesk-strategy-runner:m05-acceptance .
if ($LASTEXITCODE -ne 0) { throw 'Acceptance image failed' }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\services\strategy-runner\tests\e7_native_acceptance.ps1 -Checkpoint E75C
if ($LASTEXITCODE -ne 0) { throw 'E7 native acceptance failed' }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\services\strategy-runner\tests\w_native_acceptance.ps1 -Checkpoint W8F -CleanHostServiceAcceptance
if ($LASTEXITCODE -ne 0) { throw 'W8F native acceptance failed' }
```

These native checks are not a combined coordinator crash test. No new native marker is claimed by this patch. Existing marker `M05_P9B_PINNED_PROCESS_OBSERVATION_OK` should be present in E75C.

## Packaging verification and unresolved blockers

388 existing reference checks passed here (175 schema fixtures, 92 semantic, 67 lifecycle, 39 wire, 15 worker reference); new C# and Rust tests were not executed. .NET, Rust, Docker and a live PostgreSQL test database are unavailable in the authoring environment. Static migration/model comparison matched; ZIP paths, checksums and whitespace checked. Do not merge as production-ready.

Remaining: production worker identity/credential rotation and separately authenticated recovery service; recovery when project/environment configuration or credentials change; full process-history representation for unknown launch; grant admission and recovery readiness independent of claim configuration; journal/temp-file repair and safe restart scheduling; complete native fault injection (API/worker process crash, network partition, lost responses, revocation race); retention and reconciliation escalation; handling decline and cold environment coordination; native combined end-to-end tests and benchmarking. Recovery depends on trusted exclusive host/journal ownership and synchronized clocks. Unknown or revoked authority remains blocked, never forcibly clear journals, release capacity or re-execute the original claimed job. Production dispatch remains disabled. Frontend stays out of scope.
