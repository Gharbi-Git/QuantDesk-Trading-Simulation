# Phase 9B — Immutable assignment transport acceptance (STOP_ONLY)

## Scope and baseline

Apply only after the verified prelaunch settlement checkpoint is committed and green. The previous commit for private evidence intake was `42aee54`; the latest prelaunch commit hash has not been supplied. The patch is based on the prelaunch ZIP, including the two Windows conditional compilation corrections already made by the developer. The archive does not replace those Rust source files or any EF migration.

This checkpoint closes a restricted transport gap. It **does not enable production dispatch, run Python, complete B3/B4/B6/B9/B10–B16 or constitute native end-to-end acceptance**. Default health remains `ready=false`. All pilot claims are durably stopped with `POLICY_REVOKED` before returning the job. The only lease issued by the pilot is `STOP_ONLY` with one bounded renewal ID. No real Python process start or exit evidence is synthesized. The normal result intake remains unchanged and only verified no-allocation evidence can settle.

The production worker authority and trusted native process observation pipeline still require implementation. In particular, Docker's container start time, gate release, and process exit are insufficient by themselves to establish Python exec and exit. Recovery grants, decline settlement and environment readiness/eviction coordination are not implemented here. Unresolved committed claims retain their capacity; neither elapsed time nor a lost response proves native cleanup. Do not use this acceptance switch on real research projects.

## Implemented

- `ResearchAssignmentAcceptanceOptions`, `IResearchAssignmentAcceptance`, exact `ResearchWorkerAssignment` Rust Job shape.
- Private HTTPS `claim`, `resolveClaim`, `progress`, `renew` transport integrated with the existing bearer-token boundary. The acceptance service reauthenticates the worker under the database authority transaction and worker row lock.
- Explicit Development-only switch, approved environment digest, nominated test project and worker, local PostgreSQL `quantdesk_m03_test` connection + actual database verification. In a non-Development environment, enabling the switch fails startup.
- Job reconstruction from the immutable **submitted revision** (not current editor head), including project/owner/archive/revision/entry-point binding, full ZIP verification, source digest, exact five-field M03 metadata and lowercase hex bytes. Validate fixed SCRIPT/mvp-001/standard profiles, no parameters/datasets and mandatory capabilities. Archive size is capped at 8 MiB. Source materialization is bounded but occurs inside the authority transaction for this local pilot; optimize/pre-stage before any production rollout.
- Claim receipt and attempt are persisted atomically with PREPARING and STOPPING events before response. One active/quarantined attempt per nominated worker and researcher, global cap 32, queue selection limited to nominated project. Claim ID uses the actual Rust `pid-nanos-claim-number` format. No-job claims remain no-job on replay. Conflicting requests and stale/released assignments are rejected. The replay revalidates archive integrity and scope.
- Resolve of an uncommitted claim persists a tombstone for the original claim ID, preventing a delayed request from allocating. Resolve of a committed attempt is only acknowledged as resolved after verified terminal publication and capacity release. Otherwise it remains unresolved; the Rust worker must preserve its journal. Resolve requests are tied to the claim's `-resolve` ID. This is not full worker restart recovery.
- Preparing progress is a read-only echo of current stop-only authority; there is no separate durable progress receipt or running-state transition. Only the original claim's `-lease-0` request can renew and only with STOP_ONLY. Lease replay uses the original expiration, not a fresh TTL; remaining milliseconds calculated after DB commit. Stale/fenced/expired authority fails closed. Existing stopAck and no-allocation terminal delivery persistence are reused without changes.
- Existing private `decline` and recovery operations continue to return 503. Use only a pre-approved ready environment when later exercising a real worker in the local pilot. A decline or interrupted assignment remains quarantined/unresolved and requires future recovery authority. Do not manually delete a production journal or release capacity.
- No schema changes, no new dependencies, no frontend changes. Runtime Rust production code unchanged; a new cross-language compatibility test parses the shared assignment/lease fixture using the actual Rust Job and Lease types and validates the real portable M03 archive and nested Unicode entry point. The C# unit test checks serialization of the same fixture. The HTTP integration test uses real PostgreSQL and the existing TestServer authentication boundary, verifies immutable revision after edit, source bytes, claim replay/conflict, tombstone, one attempt, wrong token/worker/fence, STOP_ONLY, decreasing renewal replay, stop acknowledgement, verified no-allocation settlement, release, result replay and ownership. The test supplies simulated trusted no-allocation evidence; it is not actual native execution.

## Validation on Windows (from repository root)

First commit the prior prelaunch checkpoint. Extract the changed-file ZIP in the repository root. Do not enable the assignment acceptance setting for normal app operation. Do not change the application database or create a migration for this package.

```powershell
Set-Location C:\QuantDesk-Trading-Simulation
git status --short
git diff --check
dotnet build .\apps\api\QuantDesk.sln -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$modules = '.\apps\api\src\QuantDesk.Modules'
$api = '.\apps\api\src\QuantDesk.Api'
dotnet ef migrations has-pending-model-changes --project $modules --startup-project $api --context QuantDeskDbContext
if ($LASTEXITCODE -ne 0) { throw 'EF model check failed' }
```

Ensure both test DBs have `20261211200000_ResearchVerifiedPrelaunchSettlement` already applied. Verify the session-local direct connection strings without displaying passwords (the earlier PowerShell DbConnectionStringBuilder approach failed in the developer's environment):

```powershell
$expected = @{ QD_TEST_CONNECTION_STRING = 'quantdesk_test'; QD_M03_TEST_CONNECTION_STRING = 'quantdesk_m03_test' }
foreach ($name in $expected.Keys) {
    $value = [Environment]::GetEnvironmentVariable($name)
    $prefix = "Host=127.0.0.1;Port=5433;Database=$($expected[$name]);Username=qd_app;Password="
    if ([string]::IsNullOrWhiteSpace($value) -or -not $value.StartsWith($prefix) -or $value.Substring($prefix.Length) -notmatch '^[a-fA-F0-9]+$') { throw "Unexpected local test connection: $name" }
    Write-Host "$name verified"
}
Remove-Variable value,prefix
foreach ($database in @('quantdesk_test','quantdesk_m03_test')) {
    'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1;' | docker compose -f infra/compose/compose.yaml exec -T postgres psql -v ON_ERROR_STOP=1 -U postgres -d $database
    if ($LASTEXITCODE -ne 0) { throw "Migration verification failed: $database" }
}
```

If the session variables are missing, reconstruct them from the existing hexadecimal `QD_APP_DB_PASSWORD` in `infra/compose/.env` as in the previously validated instructions, without printing the password. No fresh DB migration is introduced.

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build --filter 'FullyQualifiedName~ResearchWorkerEvidenceTests' --logger 'console;verbosity=normal'
if ($LASTEXITCODE -ne 0) { throw 'Unit acceptance failed' }
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build --filter 'FullyQualifiedName~LocalAssignmentTransportBindsImmutableRevisionAndNeverGrantsRunAuthority' --logger 'console;verbosity=normal'
if ($LASTEXITCODE -ne 0) { throw 'Assignment acceptance failed' }
cargo fmt --manifest-path services/strategy-runner/Cargo.toml -- --check
cargo test --manifest-path services/strategy-runner/Cargo.toml --locked --offline --test worker_assignment_compatibility
if ($LASTEXITCODE -ne 0) { throw 'Rust compatibility failed' }
cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked --offline -- -D warnings
if ($LASTEXITCODE -ne 0) { throw 'Clippy failed' }
```

If rustfmt reports formatting changes, run `cargo fmt --manifest-path services/strategy-runner/Cargo.toml` and inspect the diff. Then run the complete .NET and Windows Rust regressions, stopping on failure:

```powershell
dotnet test .\apps\api\tests\QuantDesk.UnitTests --no-build
dotnet test .\apps\api\tests\QuantDesk.ArchitectureTests --no-build
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests --no-build
cargo test --manifest-path services/strategy-runner/Cargo.toml --locked --offline
```

Expected change: +1 .NET unit, +1 .NET integration, +1 Windows Rust test. If the previous baseline was 977 unit, 7 architecture, 571 integration and 464 Windows Rust, the expected counts are 978, 7, 572 (=1557 .NET) and 465 Rust. Actual counts must be confirmed by the developer. No native runtime code is modified. Linux compatibility suite and existing native regression should still be run before enabling later real native execution.

## Validation performed during packaging

23 QEC schemas; 175 valid/invalid fixture cases; 92 semantic checks; 67 lifecycle cases; 39 wire-policy cases; 15 Python worker tests (388 cases total). All passed. The new shared assignment fixture was separately verified in Python against exact existing ZIP and metadata bytes, SHA-256, CRC, entry count, uncompressed size, nested Unicode entry identity and stop-only lease binding. The new C# and Rust test sources were not compiled here; .NET, Cargo and Docker are not installed in this environment. No claim that the added integration/compatibility tests are green until the developer runs them.

## Manual acceptance switch (not needed for automated tests)

The integration fixture configures the acceptance service only for its synthetic test project, registered worker and test environment. Keep ordinary app configuration disabled. A future manual pilot must run Development, `ResearchExecution:EnableAdmissionAcceptance=true`, `ResearchExecution:AssignmentAcceptance:Enabled=true`, `WorkerId`, `ProjectId` and `EnvironmentDigest` under that section, and the existing `ApprovedEnvironments` entry matching the actual verified worker environment. The database must be `quantdesk_m03_test` on loopback. Use a dedicated synthetic project and dedicated worker journal, never the production host/journal. This is a STOP_ONLY preflight and not a Python execution demonstration. Do not turn this into a RUN_ALLOWED feature by changing a Boolean or removing the stop latch.

## Next required work

Trusted host-observed Python exec and exit with attempt-bound observations, authenticated preclaim environment inventory and preparation, production assignment transaction, bounded running-stage leases, actual process/output/cleanup evidence validation and ordered terminal publication, durable recovery grants and all native acceptance scenarios. Do not proceed to frontend integration before real Python execution and recovery are verified.
