# QuantDesk M05 — FE11R5 idle coordinator recovery

## Scope

Replace only these complete files, using the current FE11R4 worker and FE15A
starter as the bases:

- services/strategy-runner/src/worker/service.rs
- services/strategy-runner/tools/acceptance/Start-I7FPilot.ps1

No API, database, frontend or sandbox policy change. Existing 4 CPU/4 GiB and
single-slot limits remain. The original environment digest retains version
0.1.0; any other selected verified digest uses 0.1.0-lock-<full hex digest>.
This prevents the backend's existing unique environment/version constraint
from rejecting a newly activated lock. This patch does not install libraries.

Evidence from the December 23 pilot: the latest verified execution finished
11:13:09 UTC, the idle worker exited at 11:17:40 UTC with active=0,
uncertain=false, exit code 1 and OOMKilled=false. The next execution queued at
11:25:27 and timed out unlaunched. The previous logging discarded the specific
fault category. No exact underlying RPC failure has been proven. Empty-queue
WAIT preflights are intentionally not persisted by the coordinator; absence
of database receipts between jobs is not itself evidence of an outage.

Before a claim intent exists, only a clean idle worker may retry known
communication/unavailability errors using fresh preflight IDs with 1, 2, 4, 8,
then 10-second capped delays. A validated response restores normal dispatch.
The bridge's generic HTTP-other category also pauses without authority (it
may represent a persistent failure; inspect its API-side cause). HTTP 400,
401, 403, 409, TLS errors and invalid reply/binding still fail closed. Once
a claim intent exists, its exact replay and journal recovery rules remain
unchanged. No claim is sent while waiting for the coordinator. Logs contain
fixed categories, never response bodies, credentials or source content.

## 1. Install and verify source files

Extract this overlay into staging and copy the two supplied files to their
matching repository paths. Do not overwrite other FE15A files.

```powershell
cd C:\QuantDesk-Trading-Simulation
code services/strategy-runner/src/worker/service.rs
code services/strategy-runner/tools/acceptance/Start-I7FPilot.ps1

git diff --check
if ($LASTEXITCODE -ne 0) { throw "Whitespace check failed" }
git status --short

cargo test --manifest-path services/strategy-runner/Cargo.toml --locked
if ($LASTEXITCODE -ne 0) { throw "Rust regression failed" }

cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked -- -D warnings
if ($LASTEXITCODE -ne 0) { throw "Clippy failed" }
```

## 2. Confirm the pilot is idle and preserve the current image

Do not submit new work until deployment and the restart test finish.

```powershell
@'
SELECT
  (SELECT count(*) FROM research_execution_attempts
   WHERE released_at_utc IS NULL) AS active_attempts,
  (SELECT count(*) FROM research_executions
   WHERE state NOT IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT')) AS pending_executions;
'@ | docker exec -i quantdesk-postgres-1 psql -X -v ON_ERROR_STOP=1 -U postgres -d quantdesk_m03_test
```

Both counts must be zero. Otherwise stop and use the established recovery
procedure, not routine deployment. The present evidence reports the worker
exited, but confirm its current status. If running, stop gracefully only
after verifying both counts are zero.

```powershell
docker inspect quantdesk-p9b8-worker --format 'Status={{.State.Status}} Image={{.Image}}'
py -3 services/strategy-runner/tools/acceptance/i5_host_audit.py
if ($LASTEXITCODE -ne 0) { throw "Host audit failed" }

$OldImage = (docker inspect quantdesk-p9b8-worker --format '{{.Image}}')
docker image inspect $OldImage --format '{{.Id}}'
if ($LASTEXITCODE -ne 0) { throw "Existing image missing; preserve evidence, do not deploy" }

docker tag $OldImage quantdesk-strategy-runner:m05-fe11r4-retained
if ($LASTEXITCODE -ne 0) { throw "Existing image could not be preserved" }
```

Stop the dedicated pilot API terminal with Ctrl+C. If the worker is still
running, stop it first using `docker stop -t 200 quantdesk-p9b8-worker` after
the idle checks, then audit again. Verify both API ports have no listeners:

```powershell
Get-NetTCPConnection -State Listen -LocalPort 5144,7257 -ErrorAction SilentlyContinue
```

Do not prune any images, volumes, journals or cgroups.

## 3. Build and deploy FE11R5

```powershell
docker build --target test `
  -f infra/docker/strategy-runner.Dockerfile `
  -t quantdesk-strategy-runner:m05-fe11r5-test .
if ($LASTEXITCODE -ne 0) { throw "Linux regression failed" }

docker run --rm --network none quantdesk-strategy-runner:m05-fe11r5-test `
  cargo test --locked --offline --lib worker::service::tests::idle_sync_retry
if ($LASTEXITCODE -ne 0) { throw "Idle recovery unit tests failed" }

$CliImage = (docker image inspect docker:cli --format '{{index .RepoDigests 0}}').Trim()
if ($LASTEXITCODE -ne 0 -or -not $CliImage) { throw "CLI image not available" }

docker build `
  --build-arg "CLI_IMAGE=$CliImage" `
  --build-arg "TEST_IMAGE=quantdesk-strategy-runner:m05-fe11r5-test" `
  -f infra/docker/strategy-runner-acceptance.Dockerfile `
  -t quantdesk-strategy-runner:m05-perf-acceptance .
if ($LASTEXITCODE -ne 0) { throw "Acceptance image build failed" }

py -3 services/strategy-runner/tools/acceptance/perf_deploy.py `
  --confirm-exclusive-offline-pilot
if ($LASTEXITCODE -ne 0) { throw "Worker deployment failed; retain existing evidence" }

.\services\strategy-runner\tools\acceptance\Start-I7FPilot.ps1 -Mode All -AllProjects
```

Expect M05_PERF_WORKER_DEPLOYED, M05_PILOT_ENVIRONMENT_VERSION=0.1.0,
M05_I7F_PILOT_READY and M05_ALL_PROJECT_DISPATCH_READY. The old digest should
still be selected for this test. If an environment expansion already took
place, stop and verify the registered identity before continuing.

## 4. Live acceptance (not yet performed)

Use the workbench editor, not PowerShell, for the Python script:

```python
print("FE11R5_BEFORE_RESTART_OK", flush=True)
```

Save and Run. Expect SUCCEEDED and terminal evidence confirmed. Audit again
and verify zero active and pending database counts. While the running worker
is idle, stop only the API with Ctrl+C in its dedicated terminal. Wait at
least 20 seconds, without submitting runs. In a separate PowerShell terminal:

```powershell
docker inspect quantdesk-p9b8-worker --format 'Status={{.State.Status}} Started={{.State.StartedAt}}'
docker logs --timestamps --tail 30 quantdesk-p9b8-worker
```

Expect running with WaitingForCoordinator and a recognized communication
category. Restart only the API in a dedicated terminal:

```powershell
cd C:\QuantDesk-Trading-Simulation
.\services\strategy-runner\tools\acceptance\Start-I7FPilot.ps1 -Mode Api -AllProjects
```

Then verify in a different terminal that the worker is still the same running
container/process (StartedAt unchanged), and logs include
coordinator_recovered=true. If it exited or reports an authority error, retain
logs and stop acceptance; do not bypass authority checks.

Create a new Python file in a different project:

```python
print("FE11R5_AFTER_RESTART_OK", flush=True)
```

Save and Run. Confirm SUCCEEDED. Finally run the host audit and verify zero
active/pending counts again. Check the worker remains running after 5–10
minutes idle and run one more script.

Only after this passes should FE15A expanded environment activation proceed.
The corrected starter gives the new lock a digest-derived version; the
original remains 0.1.0. No changes to historical results.

## Verification limitations

Generated against the previously supplied FE11R4 / FE15A replacements.
Two Rust unit tests cover the backoff/reset and retryable versus authority
failure categories. Static diff and archive integrity checks were run; Rust,
Docker, PowerShell and live API tests require the user's Windows pilot.
No claim is made that the precise earlier failure was an RPC outage.
