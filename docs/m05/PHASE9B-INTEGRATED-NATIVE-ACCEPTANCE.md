# P9B.8 — Integrated native acceptance: restricted live pilot

## Status and scope

Baseline: P9B.7 environment coordination, reported green by the developer. This package is the first executable **combined native acceptance driver**, not the completed 72-scenario suite and not a production enablement patch. It adds two Python files and this runbook; no C#, Rust, database schema, frontend or production configuration is changed. Existing production flags remain false. The driver never fabricates worker messages or directly creates execution/attempt/result rows. It submits through genuine authenticated PLAYER HTTP endpoints and audits actual PostgreSQL authority after settlement. It intentionally fails on uncertain results, even if that leaves a test attempt quarantined.

The pilot is still one approved project, one worker, one digest, on the local `quantdesk_m03_test` database. Tests use a disposable project named `P9B8-...`, and replace its entire workspace with a synthetic `main.py` for each case. Never use an existing research project or a normal application/production database. Its revisions, results and audit history are retained; there is no automatic deletion, migration rollback, prune, requeue or forced capacity release. The API, worker and test database must be dedicated to this run; no other tests or requests may run concurrently. `--confirm-disposable-test-project` acknowledges this behavior.

## 1. Baseline validation (Windows)

Commit the preceding P9B.7 checkpoint before extracting. From the repository root:

```powershell
Set-Location C:\QuantDesk-Trading-Simulation
git status --short
git diff --check
py -3 services/strategy-runner/tools/acceptance/test_p9b_native.py
if ($LASTEXITCODE -ne 0) { throw 'Acceptance driver tests failed' }
dotnet build .\apps\api\QuantDesk.sln -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$modules = '.\apps\api\src\QuantDesk.Modules'
$api = '.\apps\api\src\QuantDesk.Api'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet ef migrations has-pending-model-changes --project $modules --startup-project $api --context QuantDeskDbContext
if ($LASTEXITCODE -ne 0) { throw 'EF model check failed' }
foreach ($database in @('quantdesk_test','quantdesk_m03_test')) {
    'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 3;' | docker compose -f infra/compose/compose.yaml exec -T postgres psql -X -v ON_ERROR_STOP=1 -U postgres -d $database
    if ($LASTEXITCODE -ne 0) { throw "Migration verification failed: $database" }
}
```

Latest migration must be `20261212213000_ResearchRenewalOwnershipAuthority` in **both** for the split-authority checkpoint. This migration already exists in the uploaded backend. No additional migration is introduced by the split-authority overlay. If missing, follow the exact two-test-database procedure in `PHASE9B-ENVIRONMENT-COORDINATION.md`. Use the already configured test connections. Never apply these steps to production. Install no dependencies inside researcher containers. The Python driver uses stdlib plus the existing QEC development dependency (`jsonschema`, `referencing`) from `tests/contracts/requirements-qec.txt`.

```powershell
foreach ($suite in @('UnitTests','ArchitectureTests','IntegrationTests')) {
    dotnet test ".\apps\api\tests\QuantDesk.$suite" --no-build
    if ($LASTEXITCODE -ne 0) { throw "$suite failed" }
}
cargo fmt --manifest-path services/strategy-runner/Cargo.toml -- --check
if ($LASTEXITCODE -ne 0) { throw 'Rust formatting failed' }
cargo test --manifest-path services/strategy-runner/Cargo.toml --locked --offline
if ($LASTEXITCODE -ne 0) { throw 'Rust regression failed' }
cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked --offline -- -D warnings
if ($LASTEXITCODE -ne 0) { throw 'Rust Clippy failed' }
```

Expected existing counts (user reported green for previous checkpoint; verify actual logs): 980 unit, 7 architecture, 580 integration, total 1567 .NET; 467 portable Windows Rust; 388 existing QEC/reference checks. Ten new offline driver tests are separate from these counts.

## 2. Linux baseline

Follow the existing W8 and P9B.7 native acceptance prerequisites: rebuilt test and acceptance images, actual pinned runtime/provisioner, existing trusted Phase D lock/catalog/wheelhouse, isolated native test infrastructure. Run E75C and W8F on a clean dedicated acceptance host **before** starting the live worker. Never run the clean-host script on a host serving researchers. Stop on failures. Expected existing native markers: `M05_P9B_PINNED_PROCESS_OBSERVATION_OK`, `M05_P9B_ENVIRONMENT_INVENTORY_OK`, `M05_W8F_SELECTED_CHECKS_PASSED`. These separate native checks do not prove the combined pipeline.

## 3. Prepare the actual pilot (manual administrator prerequisites)

The Python driver is not an API, Keycloak, Linux host or certificate installer. It deliberately cannot invent those host-specific configuration values. Follow the already verified W8 host configuration and P9B.5–7 runbooks.

1. Use a dedicated local test Keycloak PLAYER identity and a disposable server-backed project created by the real Research Studio project API/UI, named e.g. `P9B8-Live-Smoke`. Obtain the project GUID from its API response; the API must use the **same** `quantdesk_m03_test` database checked by the driver. Do not substitute a synthetic TestServer authentication handler. No other queued, active or quarantined executions may exist in this test database; the driver checks globally. Stop any unrelated API instances, workers, tests and cache administrators. Preserve and reconcile existing uncertain attempts before continuing.
2. Register one explicit test worker with its real unique worker ID, host ID and SHA-256 hash of a newly generated high-entropy ASCII token. The persistent registry requires `enabled=true` and `max_slots=1` for this pilot. The table is `research_execution_workers`, columns `id,host_id,token_sha256,enabled,max_slots`. Use the existing trusted administrative provisioning process or reviewed insert into the test database only; no credential rotation endpoint is provided. Never paste or log the raw token; store it only in the worker's private mode-0600 file, inaccessible to containers. Never overwrite an existing worker or use a different journal path to bypass authority.
3. Configure a real Development API (not TestServer), preserving its existing Keycloak/BFF settings. Set `ConnectionStrings__QuantDesk` to the previously verified M03 test connection (localhost, port 5433, database `quantdesk_m03_test`, user `qd_app`). Bind a trusted HTTPS loopback origin (e.g. `https://localhost:7257`), and arrange a private authenticated network path for the Linux worker to the same API with a certificate matching its own endpoint hostname. A loopback address on Windows is not reachable as `localhost` on another machine; network binding/routing and trusted TLS must be configured explicitly by the administrator. No public exposure, insecure TLS or HTTP downgrade. Use trusted certificates; configure the bridge `caFile` if needed. The API requires the existing Keycloak authority/client ID/client secret and a genuine PLAYER session. Keep secrets out of git, commands recorded in shared logs and the report.
4. The API pilot options below are actual source configuration keys; values must come from your validated local environment, not the placeholders. Use the usual local configuration mechanism (process-scoped environment variables or private development settings). There is no automatic pilot enablement in the ZIP.

```text
ResearchExecution__EnableAdmissionAcceptance=true
ResearchExecution__AssignmentAcceptance__Enabled=true
ResearchExecution__AssignmentAcceptance__EnableObservedRuns=true
ResearchExecution__AssignmentAcceptance__EnableRecovery=true
ResearchExecution__AssignmentAcceptance__EnableEnvironmentCoordination=true
ResearchExecution__AssignmentAcceptance__WorkerId=<exact registered worker ID>
ResearchExecution__AssignmentAcceptance__ProjectId=<actual disposable project GUID>
ResearchExecution__AssignmentAcceptance__EnvironmentDigest=<approved lock digest>
ResearchExecution__AssignmentAcceptance__RuntimeImageId=<actual pinned image ID>
ResearchExecution__ApprovedEnvironments__0__ProfileId=<approved profile>
ResearchExecution__ApprovedEnvironments__0__EnvironmentId=<approved identity>
ResearchExecution__ApprovedEnvironments__0__Version=<immutable version>
ResearchExecution__ApprovedEnvironments__0__Digest=<same approved lock digest>
ResearchExecution__ApprovedEnvironments__0__PythonVersion=<exact approved version>
```

Do not switch approval, project, worker, runtime, environment version or pilot flags with pending authority. If a pilot must be stopped during uncertainty, retain its identity/configuration and native journal for authorized reconciliation. Initial API setup may need to run without assignment flags to create the project; only enable after the isolated pilot is fully prepared. The user-facing API's admission gate is not itself a complete test-database guard, so operator verification of the real connection is essential.

5. On the dedicated Linux native host, use `services/strategy-runner/tools/worker/worker.example.json`, `coordinator.example.json` and existing W8 settings. Actual worker config has `settings.observedRunAcceptance=true`, `settings.environmentCoordinationDigest` equal to the approved digest, and capacity for one standard job (slots=1, perResearcher=1, cpuMillicores=1000, memoryBytes=1073741824, writableBytes=268435456, processes=32, outputBytes=1048576). Keep existing validated heartbeat/margin/poll/drain and absolute trusted paths. Configure one environment matching the exact approved lock, receipt, pinned image, Python version and base reference. For cold preparation configure the existing trusted `dependencyMaintenance` object (`python`, `script`, `configuration`, `onDemand=true`); use the existing approved maintenance plan with no arbitrary package installation. Use one fixed mode-0700 journal, verified engine, cgroup v2 and existing host inventory checks. The bridge points to the real `/internal/worker-adapter` HTTPS endpoint and private token file. Do not use `worker-coordinator-fixture` for this test. Build the real Linux binary from current source using the established native build workflow, then invoke it on the authorized host with `--config /absolute/trusted/worker.json`. Native Windows binary cannot perform this role. Keep the actual worker running during the live test; confirm readiness from its own logs. Never give researcher processes Docker or coordinator credentials.
6. Authenticate through the real browser login on the test API. In browser developer tools inspect the test API request's cookie header. Copy only the `QuantDesk.Session=...` and, if present, `QuantDesk.SessionC1=...`, etc., cookie pairs. Do not send them to ChatGPT or save them in a file. Paste into the local driver's hidden prompt only; driver obtains genuine CSRF cookie/token itself, uses a verified TLS connection and refuses redirects/proxies. Sign out of the test account when finished. If the session expires, stop and inspect authority; do not automatically resubmit.

## 4. Execute the integrated driver

From the Windows repository root, after actual API and worker startup. Replace all placeholders with actual values from step 3. Use a new absolute report path outside the repository, e.g. in your temporary directory. The first success case is warm unless explicitly using `--expect-cold`. Only use `--numerical` if the approved environment actually contains NumPy. To test the genuinely cold path, choose a verified missing environment with a trusted on-demand plan before starting, not a manually removed receipt/volume. Do not delete a warm environment to force the test; use the existing authorized idle-host maintenance and safe new test setup.

```powershell
py -3 services/strategy-runner/tools/acceptance/p9b_native.py `
    --origin https://localhost:7257 `
    --project '<actual-project-guid>' `
    --worker '<actual-worker-id>' `
    --environment '<actual-sha256-lock-digest>' `
    --profile '<actual-profile-id>' `
    --report "$env:TEMP\qd-p9b8-live-01.jsonl" `
    --confirm-disposable-test-project
```

Add `--ca-file` with the actual trusted PEM if the Python trust store cannot validate the development certificate. Add `--expect-cold` to require a PREPARE receipt during the first run, `--include-timeout` to exercise the actual script deadline, and `--numerical` for the approved numerical profile. Use a new report path each invocation. The local test must allow genuine Python startup observation: the synthetic scripts intentionally sleep, rather than using a fast script that the existing pinned observation mechanism might miss. A real `RECONCILING` result, unexpected state, TLS/HTTP failure, missing receipt, invalid QEC schema or timeout fails the driver and stops the remaining cases. It does not retry an uncertain submission. It prints the idempotency key and revision before submission and execution ID after admission, for authorized diagnosis; it never logs raw source, output, session, token or connection string. The report only includes synthetic test identifiers, state and timings.

## 5. Assertions and evidence

- Before mutating: loopback HTTPS, known migration, registered worker, globally idle test DB, matching project identity/revision through API and DB, explicit disposable name. Verify unauthenticated workspace access rejected, missing CSRF rejected by actual guard.
- Each scenario saves a new immutable source revision through the real workspace API, submits using a unique idempotency key, verifies exact replay and conflicting-intent rejection, polls actual state, and retrieves result and complete paginated events. Validates receipt/status/result/event page against the frozen QEC schemas; no contract relaxations.
- Default scenarios: first success, second warm success, nonzero exit 7, running cancellation. Success uses unique stdout and stderr markers; optional approved NumPy exercise. Optional timeout script exceeds actual 60-second standard policy. Cancellation requires a RUNNING observation, then calls the real cancel endpoint. Requires authoritative launched process, expected exit code/stop reason, immutable digest/revision and exact environment. Verifies output markers, event chronology by sequence and one terminal completion/result event; no inference from Docker exit alone.
- Read-only PostgreSQL audit verifies single attempt/claim/start and bound READY receipt, RUN_ALLOWED lease, no quarantine, released capacity, result equality, event count, contiguous private QEC report sequences and exact attempt/fence binding, exit and cleanup report, terminal proposal match. Cold flag requires a PREPARE receipt before claim; subsequent warm cases reject a PREPARE receipt. The worker is trusted, not independently remotely attested. Audit is read-only, fixed test DB, with validated IDs only. It does not prove local cgroup/volume absence independently; that is the host check below.
- PASS marker only emitted after all selected live cases pass: `M05_P9B8_RESTRICTED_NATIVE_SMOKE_OK`. JSONL report includes submit-to-first-RUNNING-poll latency and full submit-to-verified-result latency (includes polling/audit overhead). Two success runs are smoke measurements, not statistically valid throughput or load certification. Report absence/partial report means incomplete acceptance.

On the native host, independently inspect actual Docker containers/volumes by `io.quantdesk.worker` and `io.quantdesk.execution` labels, existing cgroup root and fixed journal. Example read-only commands (replace worker ID):

```bash
docker ps -a --filter 'label=io.quantdesk.worker=<actual-worker-id>'
docker volume ls --filter 'label=io.quantdesk.worker=<actual-worker-id>'
```

Confirm no attempt-labelled native resources remain, no unresolved pending journal or pending claim, and the approved reusable dependency environment remains ready. Wait for actual worker acknowledgement/idle state; a PostgreSQL terminal commit alone is not evidence the worker has finished journaling the acknowledgement. Use the existing trusted inventory/journal checks. Stop worker gracefully after confirmed idle, then disable the pilot flags and stop the local API. Never delete journal files, cgroups, containers or volumes to manufacture a pass.

## 6. Remaining P9B.8 acceptance and production blockers

| A task | Coverage in this patch | Still required |
| --- | --- | --- |
| A1 automated harness | Real public API and DB driver with manual setup | Automated isolated service orchestration and CI provisioning |
| A2 authenticated API/Rust transport | Exercised by live smoke when executed | Actual successful live log and native TLS validation |
| A3 actual Python | Success, failure, output and result assertions | Fast scripts, nested imports, broader input/output cases |
| A4 dependencies | Optional cold and numerical, warm reuse | Interrupted prep, multiple approved digests, distributed coordination |
| A5 concurrency | Single-attempt authority checked | Concurrent researchers/workers, throughput and fairness |
| A6 resource limits | Optional deadline | CPU, memory, PID, disk, inode, output, network and read-only adversarial tests |
| A7 cancellation | Running cancellation | All stop and terminal race windows |
| A8 worker failure | Existing synthetic recovery tests retained | Native daemon kill/restart, cleanup and unknown-launch handling |
| A9 API/network | No injection; fail-closed driver | Real API restart, partition, DB loss, lost acknowledgements |
| A10 fencing and security | Replay/conflict, auth, CSRF; receipts and fence | Credential rotation/recovery authentication and revocation races |
| A11 cleanup | DB reports and release, manual host check | Automated independent native inventory, reservation races |
| A12 benchmark | Per-run smoke latency | Repeatable cold/warm/concurrent p50/p95, throughput and resource overhead |
| A13 production readiness | No production flags changed | Actual production dispatch design and independent security review |
| A14 documentation | This runbook and recorded smoke results | Full 72-case acceptance matrix with evidence and deployment signoff |

The previously identified fast-script trusted launch proof, unknown-launch resolution, independent recovery credentials and credential rotation, durable automatic interrupted preparation, distributed scheduling/reservations/eviction authority and deployment remain blockers. Do not declare full P9B.8 or P9B production-ready from these smoke tests. Do not start frontend integration on the assumption that the production pipeline is already accepted.

## 7. Packaging validation

Authoring baseline reconstructed from the uploaded original repository and ordered Phase 9 patches through the exact supplied P9B.7 archive. User-side formatting and latest commit hash are not independently verified. Ten offline Python driver tests pass, including actual schema fixture loading, guard and event pagination checks, and rejection of incomplete settlement. They do not exercise a real HTTP connection, PostgreSQL or native worker. The existing reference tests are run separately. No .NET/Rust/Docker/live PostgreSQL toolchains are available here. Actual live setup, native execution and all remaining scenarios must be performed and recorded locally. No new migration, dependency lock or frontend change.
