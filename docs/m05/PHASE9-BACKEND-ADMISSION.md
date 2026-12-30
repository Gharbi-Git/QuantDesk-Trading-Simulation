# M05 Phase 9 — backend admission foundation (PARTIAL, NOT NATIVE INTEGRATION)

Baseline: a970755d01a4dcd91985d49c61d8bd3e1b8f83cf, feature/m05-isolated-execution-infrastructure. This changed-file overlay does not modify apps/web, Rust, C++, Python SDK, QEC schemas or Developer 2 business logic. Do not merge as completed Phase 9. It deliberately cannot issue a claim or native launch authority. Do not enable on a public or production application. No real worker is needed for this package's acceptance.

## Scope and acceptance status

| Roadmap | Implemented source in this overlay | Not implemented / required before closure |
|---|---|---|
| I1.1 | Existing StrategyRegistry boundary and QEC MVP admission review | Shared contract freeze, complete private/public translation |
| I1.2–I1.4 | Logical execution, immutable resolved specification, QUEUED to CANCELLED/TIMED_OUT, state revision, deadline, terminal immutability at domain API | Full attempt identity/state machine, stop latching after claim, FINALIZING/RECONCILING, terminal arbitration after launch |
| I1.5 | No attempt can be issued; DB constraint explicitly restricts states | Physical attempt, fence, native evidence and lease persistence |
| I1.6–I1.8 | EF mapping, migration + designer + model snapshot, exact revision/archive and owner FKs, unique idempotency, indexed queue, result projection | Full attempt/report/events model; validate hand-authored migration with EF before applying |
| I1.9 | New domain/model and guarded PostgreSQL test sources | Compile and run all on Windows/local PostgreSQL |
| I2.1–I2.11 | Bounded strict SCRIPT submission, PlayerOnly and CSRF, ownership, current saved revision, archive verification, Python entry point, config-based approved environment, standard limits, stable submission fingerprint for supported empty inputs, transaction quotas, reads/cancel/history, error envelope | General QEC semantic parity, full API security tests, active-attempt cancellation, history pagination, storage/retention quotas; unsupported parameters/datasets explicitly denied |
| I3 | Separate HTTPS bearer hash and worker-ID check, bounded health envelope; returns ready=false | Durable registration, rotation, worker DTOs, interoperability, all other worker RPCs |
| I4 | Transactional admission with PostgreSQL advisory lock; queue indices and timeout | Claiming, scheduling, capacity, durable claim receipt and uncertainty resolution |
| I5 | Queue deadline and preclaim cancellation arbitration | All execution leases, stop acknowledgements, fencing, recovery and capacity quarantine |
| I6 | Preclaim result and deterministic public event projections | Native output ingestion, trusted process/cleanup evidence, ordered reports, terminal arbitration, outbox acknowledgements, retention |
| I7 | Admin-supplied immutable environment identity captured at admission; empty default | Persistent approved registry, availability, preparation/eviction coordination and native acceptance |
| I8 | None | Entire frontend intentionally excluded |
| I9 backend | Status, bounded project history, result and replay for never-claimed executions | Native results, output, full history pagination/retention and all frontend |
| I10 | Added test source and migration validation instructions | Integrated .NET/Rust/Docker run, benchmarking, native deployment and security acceptance |

## Critical integration blockers identified in actual source

* `services/strategy-runner/src/worker/contracts.rs` `Evidence` lacks independently observed process start/exit timestamps and trusted cleanup evidence references. `report_batch.rs` builds private stdout/stderr candidates, not authoritative QEC terminal reports. `tools/worker/W8.md` explicitly requires real evidence resolution and forbids synthetic timestamps, fabricated cleanup proof, and success inferred from uncertain/recovered attempts.
* `service.rs` W8 on-demand maintenance learns of a missing environment after a committed claim via `EnvironmentNotReady`. QEC lifecycle forbids requeue/redispatch after committed claim. A compliant solution needs readiness coordination before claim, or a distinct explicitly approved terminal no-allocation disposition. Do not silently authorize a replacement.
* The private `resolveClaim`, `renew`, `stopAck`, `outputReport`, `result`, `reconciliationRequired`, `recoverGrant`, `recovered` and `decline` RPCs require transactional authoritative semantics and real compatibility tests. Health is deliberately false; all other operations fail closed. Never alter health to true merely to make a daemon startup test pass.
* A bounded independent watchdog surviving worker process loss must be demonstrated, not assumed. No native dispatch until these gaps, recovery authority and durable evidence are closed.

## Apply overlay

Extract the ZIP into `C:\QuantDesk-Trading-Simulation` (root paths inside ZIP start with apps/ and docs/). Confirm current baseline and clean working tree first. Review `git status --short`, `git diff --check`, and migration changes. The ZIP includes complete changed files, not deletion instructions; do not replace unrelated repository files or install packages from this archive.

## Mandatory validation on local Windows toolchain

The authoring environment has no .NET SDK, PostgreSQL service, Docker Engine, Rust toolchain or PowerShell; C# compilation and migration execution have NOT been performed. The migration and snapshot are hand-authored against the original existing snapshot; use the pending-model check as a hard gate. If it fails, send the exact output, and do not apply the migration. Do not generate a second migration blindly. All existing contract checks listed in the validation log are existing reference tests, not proof that new C# source compiles.

From repository root (PowerShell):

```powershell
git status --short
git diff --check
dotnet --version
dotnet ef --version
dotnet build .\apps\api\QuantDesk.sln -warnaserror
# Stop if nonzero.
dotnet ef migrations has-pending-model-changes --project .\apps\api\src\QuantDesk.Modules --startup-project .\apps\api\src\QuantDesk.Api --context QuantDeskDbContext
# Stop if pending model changes or any failure.
dotnet test .\apps\api\tests\QuantDesk.UnitTests\QuantDesk.UnitTests.csproj --no-build
dotnet test .\apps\api\tests\QuantDesk.ArchitectureTests\QuantDesk.ArchitectureTests.csproj --no-build
```

Review the migration SQL before applying it. Use existing dedicated local test databases and secrets, not a production database. Verify `$env:QD_M03_TEST_CONNECTION_STRING` is set to localhost/127.0.0.1 and database `quantdesk_m03_test`, and `$env:QD_TEST_CONNECTION_STRING` to local `quantdesk_test`, without printing values. Set `ASPNETCORE_ENVIRONMENT` to Development. Apply migration to **test DB first**:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$modules = '.\apps\api\src\QuantDesk.Modules'
$api = '.\apps\api\src\QuantDesk.Api'
dotnet ef migrations script 20261201125955_ResearchBlueprintProvenance 20261211170000_ResearchExecutionAdmission --project $modules --startup-project $api --context QuantDeskDbContext --output "$env:TEMP\qd-m05-admission.sql"
code "$env:TEMP\qd-m05-admission.sql"
# After SQL review and local database identity verification:
if ([string]::IsNullOrWhiteSpace($env:QD_M03_TEST_CONNECTION_STRING)) { throw 'Missing local M03 test connection' }
if ([string]::IsNullOrWhiteSpace($env:QD_TEST_CONNECTION_STRING)) { throw 'Missing local general test connection' }
# Do not echo secrets or use these commands on any non-test database.
dotnet ef database update --project $modules --startup-project $api --context QuantDeskDbContext --connection $env:QD_M03_TEST_CONNECTION_STRING
# Stop if nonzero.
dotnet ef database update --project $modules --startup-project $api --context QuantDeskDbContext --connection $env:QD_TEST_CONNECTION_STRING
# Stop if nonzero.
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests\QuantDesk.IntegrationTests.csproj --no-build --filter 'FullyQualifiedName~ResearchExecutionAdmission'
# Run full suite only after new tests pass; all existing test DB requirements still apply.
dotnet test .\apps\api\tests\QuantDesk.IntegrationTests\QuantDesk.IntegrationTests.csproj --no-build
```

Run the new persistence test in an isolated test DB (no separate admission service running): it uses a controlled clock to exercise queue expiry and shared queue quotas. It creates its own randomly identified user/project and removes only those test-owned records using the existing database guard. The test's dummy environment digest is not a real approved environment and is never used for execution. The migration downgrade refuses to discard existing execution history. Do not force-delete real data to roll back.

## Admission-only local API smoke (optional, after tests pass)

Admission is disabled by default and only enabled in Development with `ResearchExecution__EnableAdmissionAcceptance=true`. The config section `ResearchExecution:ApprovedEnvironments` defaults empty; provide real verified environment identities later. Never add a fake approved digest to development or production settings just to make a job execute. To run only an admission fixture, use the provided integration test with its isolated fake identity. It does not dispatch anything. Existing PLAYER and CSRF protections are reused. No live native execution endpoint is enabled.

Endpoint routes:
- POST `/api/research/projects/{projectId}/executions`, QEC 1.0 body + `Idempotency-Key` + CSRF
- GET `/api/research/projects/{projectId}/executions?limit=100`
- GET `/api/research/executions/{executionId}`
- POST `/api/research/executions/{executionId}/cancel` + CSRF
- GET `/api/research/executions/{executionId}/result`
- GET `/api/research/executions/{executionId}/events?afterSequence=0&limit=100`
- POST `/internal/worker-adapter` HTTPS health only; no configured token by default, returns ready=false even with valid configured credential. Never configure it as a real ready coordinator.

Idempotency keys are restricted to existing ASCII identifier rules (1–128) and hashed before persistence. Unsupported nonempty parameters and datasets fail closed; no general canonical JSON hashing claim is made. The initial receipt is replayed even after cancellation, with the current status separately queryable. The MVP pre-claim event sequence is derived deterministically from immutable execution/result timestamps and IDs. No native output exists. History has a bounded limit only, no full cursor/retention implementation. Queue admission uses a single PostgreSQL transaction advisory lock (not a process-local mutex), but this is not the future worker claiming scheduler. Source/project deletion remains protected by restrictive references; existing soft deletion hides inaccessible history.

## Next backend integration work (not in this archive)

1. Extend attempt persistence and full QEC lifecycle; resolve current code evidence gaps and agree the private/public wire mapping.
2. Implement trusted process observation and persist exact evidence through worker journal/outbox, with native tests. Establish watchdog survival/cleanup guarantee and real preclaim environment readiness protocol.
3. Implement durable worker registration and credential lifecycle, transactional claims, leases, fencing, stop arbitration and recovery grants. Test stale/lost acknowledgements, no-redispatch and uncertain cleanup.
4. Implement ordered QEC report ingestion and actual terminal result publication, verify output limits and idempotent acknowledgements, add persistent environment registry and daemon cold preparation acceptance.
5. Run full backend-to-worker acceptance and integrated regression before any frontend work. Do not mark I1–I7 or I9/I10 complete based on this package.
- GET `/api/research/projects/{projectId}/executions/active` — complete outstanding execution set, independent of historical pagination; returns HTTP 503 if the active set exceeds the defensive 200-entry response ceiling.
