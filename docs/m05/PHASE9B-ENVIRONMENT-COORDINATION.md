# P9B.7 — Restricted dependency environment coordination

## Scope and baseline

Changed-file patch based on P9B.6 recovery acceptance as delivered and reported green. No new packages, no frontend changes. **This is not full production P9B.7.** It adds preclaim coordination to the existing single-worker, single-project, single-digest local observed-run pilot; real multi-worker preparation/capacity/eviction authority is not implemented. Production remains disabled. Commit P9B.6 before extracting. Review the changed-file manifest; rerun `cargo fmt` because local formatting may differ. Keep old historical migrations unchanged.

## Authority and invariants

- Current administrator `ResearchExecution:ApprovedEnvironments` configuration is still the approval source. At first authenticated preflight the chosen environment's digest, environment ID, version, profile, Python version and pinned image are persisted as immutable identity. The same digest cannot silently change its identity, and the same environment ID/version cannot be reused for another digest. A removed approval fails the existing local database guard. No new automatic environment approval, profile aliasing, admin mutation endpoint or public catalog endpoint. Use distinct environment versions for different immutable lock digests. Do not change approval, worker identity, image, project, or pilot options while any attempt or recovery is outstanding.
- New optional `ResearchExecution:AssignmentAcceptance:EnableEnvironmentCoordination` requires observed-run acceptance. It is false by default. It works only within the existing explicit Development / loopback `quantdesk_m03_test` pilot. The environment-bound claim receipt uses a distinct intent-hash protocol; recovery requires the original unchanged pilot configuration. Enable only after legacy attempts and local journals are clean.
- `environmentSync` is authenticated before parsing and revalidated under the same database authority transaction as claims. The worker submits the exact configured digest, pinned image, `READY` or `MISSING`, and whether the locally trusted maintenance plan can prepare it. There are no remote paths, shell commands, package names, network installers, or administrator eviction requests. The request ID is the proposed claim ID with `-environment` appended. New preflights supersede prior receipts; nonidentical, stale and superseded receipt replays are rejected. A claim with no current READY receipt for its exact ID, digest, configuration and a 30-second freshness window cannot allocate an attempt. Replays of committed claims follow existing lease and fencing rules. No-demand WAIT polls grant no authority, and create no new receipt; they invalidate any old current receipt. Demand is checked against the saved immutable execution specification. The queue deadline is never extended for dependency work.
- An authenticated MISSING observation may receive `prepareDigest` only if demand exists, its identity is approved and the worker reports it can prepare. This does not allocate a physical attempt and never grants RUN_ALLOWED. Worker verifies its configured digest/image, refuses a malformed existing receipt, and verifies actual prepared cache volume with the existing native runtime. It then calls the existing `Maintenance.run_selected` through its trusted local config, with no pending claim, no task/reservation, empty journal, verified idle Docker/cgroup inventory and exclusive host ownership. Startup eager maintenance is disallowed in this opt-in mode. On completion, verify the environment and idle inventory again, then submit a NEW preflight before claiming. If preparation finishes after queue expiry, the immutable environment can remain warm, but the expired request cannot execute. A preparation error or uncertain resource inventory stops the worker; never infer READY. No dependency preparation after an accepted claim in this mode.
- The physical attempt and its immutable specification are the reservation record, rather than maintaining a separate fallible reference counter. All unreleased attempts for this worker, including quarantined attempts, block preflight/cache maintenance. Existing terminal/recovery settlement controls `ReleasedAtUtc` atomically; no elapsed-time release. The worker also waits for durable acknowledgement and empty journal before maintenance. The pilot has one registered worker per engine/host and one active attempt; local trusted maintenance may evict other approved reproducible caches only using existing exclusive W8 checks, never an arbitrary coordinator directive.
- Preparation deduplication is limited to exact current request replay and the serialized/exclusive trusted worker. This is not a distributed preparation lease, durable preparation outcome journal, multi-worker cache inventory, automatic recovery of interrupted cache-helper processes, or production approval revocation mechanism. Existing D/W8 host admin maintenance remains authoritative for local cache operations. A restart must pass the existing journal, host inventory and trusted receipt checks; unresolved helpers require the existing manual reconciliation path. Never bypass those checks or force-delete resources. Preflight receipt retention and operational escalation remain future work. Keep production dispatch disabled.

## Changes and acceptance

Migration `20261212170000_ResearchEnvironmentCoordination` creates `research_environment_identities` and `research_environment_preflights`, with immutable identity constraints, foreign keys and one current preflight per worker. Downgrade refuses to discard retained authority history. EF designer and snapshot are statically aligned; actual EF validation is mandatory.

New C# unit test and Rust compatibility test use the same assignment fixture extended with `environmentSync` request/reply. One new PostgreSQL HTTP theory scenario tests wrong credentials and digest/image, cold request replay/conflict, no physical attempt while cold, warm ticket expiry/supersession, claim binding, no maintenance with active reservation and no demand after verified settlement. Evidence in the HTTP scenario is synthetic; it does not run Docker. The existing real Linux W8 lazy-receipt test now exercises missing, invalid and verified-ready inventories against an approved dependency volume, and emits `M05_P9B_ENVIRONMENT_INVENTORY_OK`. The test uses an existing prepared volume with a temporarily absent receipt, not combined cold preparation through PostgreSQL and the real worker.

## Validation (PowerShell, repository root)

Only apply migrations to the two test databases. Stop on any error.

```powershell
Set-Location C:\QuantDesk-Trading-Simulation
$modules = '.\apps\api\src\QuantDesk.Modules'
$api = '.\apps\api\src\QuantDesk.Api'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
git status --short
git diff --check
dotnet build .\apps\api\QuantDesk.sln -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
dotnet ef migrations has-pending-model-changes --project $modules --startup-project $api --context QuantDeskDbContext
if ($LASTEXITCODE -ne 0) { throw 'EF model check failed' }
dotnet ef migrations script 20261211220000_ResearchRecoveryAcceptance 20261212170000_ResearchEnvironmentCoordination --project $modules --startup-project $api --context QuantDeskDbContext --output "$env:TEMP\qd-p9b-environment.sql"
if ($LASTEXITCODE -ne 0) { throw 'Migration SQL generation failed' }
code "$env:TEMP\qd-p9b-environment.sql"
```

Review generated SQL. Apply the existing migration before integration tests, using the known local test connections and generated hexadecimal development password. Never print credentials or share them in logs.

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

Latest migration in both must be `20261212170000_ResearchEnvironmentCoordination`, immediately above recovery.

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build --filter 'FullyQualifiedName~EnvironmentPreflightFixtureIsBoundAndStrict'
if ($LASTEXITCODE -ne 0) { throw 'Fixture test failed' }
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build --filter 'FullyQualifiedName~ObservedRunTransportCommitsOnlyBoundEvidence' --logger 'console;verbosity=normal'
if ($LASTEXITCODE -ne 0) { throw 'Environment integration acceptance failed' }
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build
if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed' }
dotnet test .\apps\api\tests\QuantDesk.ArchitectureTests --no-build
if ($LASTEXITCODE -ne 0) { throw 'Architecture tests failed' }
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build
if ($LASTEXITCODE -ne 0) { throw 'Integration tests failed' }
cargo fmt --manifest-path services/strategy-runner/Cargo.toml
cargo test --manifest-path services/strategy-runner/Cargo.toml --locked --offline --test worker_assignment_compatibility
if ($LASTEXITCODE -ne 0) { throw 'Rust fixture tests failed' }
cargo test --manifest-path services/strategy-runner/Cargo.toml --locked --offline
if ($LASTEXITCODE -ne 0) { throw 'Rust regression failed' }
cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked --offline -- -D warnings
if ($LASTEXITCODE -ne 0) { throw 'Rust Clippy failed' }
```

Expected 8 targeted HTTP theory cases, 2 Rust assignment compatibility tests, +1 .NET unit and +1 integration test relative to prior baseline. Counts must be confirmed by actual execution. The native test extension does not add a new test count.

## Linux and restricted manual pilot

Use the existing clean, dedicated acceptance environment, not a production host. Follow P9B.5/P9B.6 and W8 image/Phase D input prerequisites. Rebuild images from changed source, rather than reusing old ones.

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

Expected additional native marker `M05_P9B_ENVIRONMENT_INVENTORY_OK` along with existing W8F markers. Do not enable the pilot until acceptance is green. For a later manual isolated run, use the P9B.5 and P9B.6 exact configuration, actual approved environment digest, actual pinned runtime image, exclusive host and trusted W8 lazy maintenance plan. In API configuration add `ResearchExecution:AssignmentAcceptance:EnableEnvironmentCoordination=true`; in worker `settings` add `environmentCoordinationDigest` equal to the single approved digest, with `observedRunAcceptance=true`. Use `dependencyMaintenance.onDemand=true` if preparation is needed. Keep existing auth, source and recovery constraints. No placeholders should be treated as approved digest values. Observe WAIT, PREPARE, fresh READY, claim, running, settlement, and check that no attempt is allocated during preparation. Actual combined acceptance is not provided by the synthetic tests.

## Packaging checks and next work

Reconstructed the baseline from supplied repository ZIP and the seven ordered P9 patches through P9B.6. All 388 existing offline reference checks passed (175 schema, 92 semantics, 67 lifecycle, 39 wire, 15 worker reference). Static migration designer/snapshot parity, whitespace, fixture integrity and ZIP integrity checked. .NET, Rust, Docker and live PostgreSQL unavailable in authoring environment; new tests and migration unexecuted here. The exact user-side recovery commit hash/formatting is not independently verified.

Remaining: production catalog administration and version/revocation workflows, multi-worker readiness and scheduling, distributed preparation deduplication/fencing, durable preparation completion and eviction authorization, automatic interrupted-helper reconciliation, full environment reservations per worker/digest across multiple simultaneous attempts, unknown-launch recovery, independent recovery credentials and rotation, combined real worker/API cold/warm and failure acceptance, production dispatch hardening, performance/throughput and deployment. Do not treat this restricted patch as completion of all D1–D12 or production readiness. Frontend remains untouched.
