# I5 — Extended lease, fencing and revocation acceptance

Baseline: December 14, 2026 P9B.8 restricted native smoke, all 5 scenarios passed, all 5 released without quarantine, no execution containers, zero outstanding attempts and zero pending executions. User confirmed Git push. Commit hash was not supplied. The overlay is deliberately test-only; the production code paths passed the pilot. No additional migration, schema, dependency lock, API port, worker ID, secret, persistent state volume or researcher execution rights are changed. The two replacements are exact post-P9B.8 source files with additional tests only; the installer refuses divergent baselines.

## Acceptance matrix

| Checkpoint | Deterministic coverage | Live coverage / required evidence |
|---|---|---|
| I5.1 repeated renewals | Existing observed-run timeout boundary and Rust split lease guard; new exact STOP_ONLY replay check | 32-second script with >=3 distinct durable RUN_ALLOWED grants, contiguous sequence, valid independent caps |
| I5.2 stale fences | Existing concurrent claim and assignment tests; new wrong-generation renewal at deadline and wrong key/request-ID Rust tests | Each receipt and private report bound to single fence 1; no duplicate attempt |
| I5.3 irreversible stop | Existing expiry and sticky gate tests; new lost-renewal/replay guard test | No RUN_ALLOWED after STOP_ONLY; no completion marker on cancelled/timed-out jobs |
| I5.4 cleanup ownership | Existing precise boundary assertions; STOP_ONLY replay cap cannot extend; cleanup renewal/ack | Independent split receipt on timeout, release strictly before durable ownership expires, no execution-labelled containers/volumes |
| I5.5 cancellation/deadline race | Three new cases: cancel 500 ms before, exactly at and 250 ms after deadline; same terminal reason, stable revision, bounded cleanup | Real cancellation and repeat cancel; actual 60-second deadline. Boundary order is deterministic in .NET, not inferred from wall-clock races |
| I5.6 temporary coordinator transport failure | Lost-response replay (Rust test harness) and backend unbound transport stop rejection | Dedicated optional fault worker loses ONE already-committed RUN_ALLOWED response after accepted RUNNING. Exact target, marker and durable receipt required. Reconciliation is containment, not successful settlement. Full partition, API restart and DB failure are separate I6 scenarios. |
| I5.7 no duplicate work | Existing concurrent claim tests; new simultaneous identical public replay requests and conflict check | Three parallel replays after original admission, exact receipt, one attempt/claim/start/READY, ordered QEC reports |
| I5.8 verified terminal settlement | Existing verified evidence and rejection tests; boundary cases settle same immutable stop authority | Result/event/history consistency, released fence, Docker inventory; independent journal/cgroup audit |

This is the complete I5 acceptance implementation package, not a claim that it has already passed locally. The fault case is a deliberately real transport-response loss at the trusted worker boundary, not a full network partition or arbitrary process kill. Do not treat `RECONCILING` as success or fabricate a result to clear it. Existing observed-run policy may require recovery for an unexplained local transport stop. I6 owns interrupted delivery and native recovery. If fault containment is proven but unresolved, preserve evidence and transition to I6 recovery before further execution.

## 0. Safety prerequisites

Use only the exclusive existing `quantdesk_m03_test` pilot, project `9366b902-5cd0-469a-890f-5cd18bf30fe9` (must have P9B8- name), worker `quantdesk-worker-01`, profile `python-default`, pinned environment `sha256:e6ed1cf7e7bc508601ebb347d4e3fb3744ad5a3c9f6b5189466baabb8248f3b5`. API HTTP 5144 / HTTPS 7257. Keep existing `C:\QuantDesk\p9b8` and `quantdesk-p9b8-worker-state`. No other submitter, worker, API or integration tests using this database at the same time. These drivers overwrite the disposable workspace via public API only. Existing researcher data must not be selected. Invalidate the previously exposed session, sign in fresh; manually paste only the fresh local cookie. Do not share transcripts containing the cookie. Never commit credentials, reports containing secrets, or export ZIPs.

## 1. Apply and regress

Extract ZIP outside repo. From PowerShell:

```powershell
Set-Location C:\QuantDesk-Trading-Simulation
powershell.exe -NoProfile -ExecutionPolicy Bypass -File <extracted-dir>\Apply-Overlay.ps1 -RepoRoot (Get-Location).Path -CheckOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File <extracted-dir>\Apply-Overlay.ps1 -RepoRoot (Get-Location).Path
git diff --check
```

Before running backend integration tests, verify pilot idle (zero active and pending from the last audit, repeat if necessary), verify host audit, gracefully stop the actual idle worker (`docker stop --time 200 quantdesk-p9b8-worker`) and stop the pilot API with Ctrl+C in its terminal. Do not stop if active or uncertain. Keep database/Keycloak and volume intact. Test process only: set admission and assignment flags false to avoid leaking pilot flags into default-disabled tests (the previous 400/503 mismatch). Use existing verified test connection settings, do not print connection strings.

```powershell
py -3 -m unittest discover -s services/strategy-runner/tools/acceptance -p 'test_*.py'
if ($LASTEXITCODE -ne 0) { throw 'Python acceptance driver regression failed' }
$env:ResearchExecution__EnableAdmissionAcceptance = 'false'
$env:ResearchExecution__AssignmentAcceptance__Enabled = 'false'
dotnet build apps/api/QuantDesk.sln -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
dotnet test apps/api/tests/QuantDesk.IntegrationTests --no-build --filter 'FullyQualifiedName~ResearchCoordinatorFoundationTests'
if ($LASTEXITCODE -ne 0) { throw 'Coordinator tests failed' }
dotnet test apps/api/QuantDesk.sln --no-build
if ($LASTEXITCODE -ne 0) { throw 'Full backend regression failed' }
Push-Location services/strategy-runner
cargo test --locked
if ($LASTEXITCODE -ne 0) { Pop-Location; throw 'Rust regression failed' }
cargo clippy --all-targets --locked -- -D warnings
if ($LASTEXITCODE -ne 0) { Pop-Location; throw 'Rust Clippy failed' }
Pop-Location
docker build --target test -f infra/docker/strategy-runner.Dockerfile -t quantdesk-strategy-runner:m05-i5-test .
if ($LASTEXITCODE -ne 0) { throw 'Linux regression/Clippy failed' }
py -3 tests/contracts/validate_qec.py
if ($LASTEXITCODE -ne 0) { throw 'validate_qec failed' }
py -3 tests/contracts/test_qec_semantics.py
if ($LASTEXITCODE -ne 0) { throw 'test_qec_semantics failed' }
py -3 tests/contracts/test_qec_lifecycle.py
if ($LASTEXITCODE -ne 0) { throw 'test_qec_lifecycle failed' }
py -3 tests/contracts/test_qec_wire_policy.py
if ($LASTEXITCODE -ne 0) { throw 'test_qec_wire_policy failed' }
```

The new Linux-only tests live in the existing `#[cfg(test)]` service module. Windows cannot exercise those tests. Linux test target includes release build and test/clippy, and is intentionally tagged separately: the established running acceptance image is not replaced. No production behavior changed by this overlay, so the previously validated live binary is sufficient for these new acceptance drivers. For reproducibility archive the actual running image ID plus `git rev-parse HEAD`, and do not claim cryptographic build provenance. If the installer detects differences, merge consciously rather than replacing local work.

## 2. Live authority gate (no fault injection)

Restart the original pilot API in its **previous configured terminal** (original HTTPS profile, previous approved environment and assignment options, not the disabled test flags). Use `dotnet run --project .\apps\api\src\QuantDesk.Api --no-build --launch-profile https`. Verify `https://localhost:7257/health`, then `docker start quantdesk-p9b8-worker` and `docker logs --tail 30 quantdesk-p9b8-worker` (Ready capacity=1). Do not recreate state. If the API was not stopped, no restart is needed. Then in a fresh terminal:

```powershell
Set-Location C:\QuantDesk-Trading-Simulation
$project = '9366b902-5cd0-469a-890f-5cd18bf30fe9'
$worker = 'quantdesk-worker-01'
$environment = 'sha256:e6ed1cf7e7bc508601ebb347d4e3fb3744ad5a3c9f6b5189466baabb8248f3b5'
$profile = 'python-default'
$report = Join-Path $env:TEMP ('qd-i5-live-' + [Guid]::NewGuid() + '.jsonl')
py -3 services/strategy-runner/tools/acceptance/i5_native.py `
    --origin https://localhost:7257 --project $project --worker $worker `
    --environment $environment --profile $profile --report $report `
    --confirm-disposable-test-project
if ($LASTEXITCODE -ne 0) { throw 'I5 live gate failed; preserve report and evidence' }
Get-Content $report
py -3 services/strategy-runner/tools/acceptance/i5_host_audit.py
```

Expected `M05_I5_LIVE_AUTHORITY_OK` and `M05_I5_HOST_AUDIT_OK`. This checks a normal longer run, repeat cancellation, actual timeout. The live driver uses `p9b_native` QEC schemas, SQL guard, verification helpers and HTTP client unchanged. It intentionally reads the cookie with a visible manual input, so only share the JSONL report, not the whole terminal history. If HTTPS trust fails, provide the known local PEM using `--ca-file`, never disable TLS. It never retries unknown submissions.

## 3. I5.6 fault gate — exclusive test deployment, run last

Run only after both normal markers pass. No new secrets, ports, runtime images or journal. The PowerShell helper checks the exact established worker config, idle database, clean host, then stops/renames the original worker and starts an identical container from the same image ID with two extra test-only mounts: the original bridge and a fresh external control directory. If it detects configuration mismatch, do not loosen guards; inspect and adapt trusted setup separately. No two live workers, no container/volume removal. The test wrapper is never mounted in a researcher sandbox. It forwards normal traffic unchanged through the original HTTPS bridge and drops exactly one successfully received `RUN_ALLOWED` reply for the explicitly armed execution after a committed RUNNING progress acknowledgment. It records only IDs/directive (not auth, request body, response body, or outputs).

```powershell
$control = Join-Path 'C:\QuantDesk\p9b8' ('i5-fault-' + [Guid]::NewGuid())
powershell.exe -NoProfile -ExecutionPolicy Bypass -File services/strategy-runner/tools/acceptance/Start-I5FaultWorker.ps1 -ControlDirectory $control
docker logs --tail 30 quantdesk-p9b8-worker
```

After `Ready capacity=1`:

```powershell
$faultReport = Join-Path $env:TEMP ('qd-i5-fault-' + [Guid]::NewGuid() + '.jsonl')
py -3 services/strategy-runner/tools/acceptance/i5_native.py `
    --origin https://localhost:7257 --project $project --worker $worker `
    --environment $environment --profile $profile --report $faultReport `
    --fault-control $control --confirm-disposable-test-project
$faultExit = $LASTEXITCODE
Get-Content $faultReport
```

- `M05_I5_FAULT_SETTLED_OK`, exit 0: verified actual terminal failure (not success, user cancel or timeout), no completion marker, released authority and no native execution-labelled resources. Check host audit and restore original worker using `Restore-I5Worker.ps1` (same script directory). Retain fault report and control files.
- `M05_I5_FAULT_CONTAINED_REQUIRES_I6`, exit 2: exact dropped response backed by durable receipt, no false terminal result, fence 2, quarantine and retained capacity, no execution-labelled containers or volumes. This demonstrates fail-closed containment, **not** completion of I5 settlement. Do not restart, resubmit, restore or delete anything until authorized I6 reconciliation. Share only JSONL, marker and redacted worker logs. If exact replay was observed the report records it; absence means the real worker did not retry before termination, not a claimed replay pass.
- Exit 1: any missing evidence, absent fault, unexpected outcome, mismatched receipt or other failure. Preserve state. No automatic retry. The test does not weaken backend settlement rules to force green.

After a clean fault settlement only:

```powershell
py -3 services/strategy-runner/tools/acceptance/i5_host_audit.py
powershell.exe -NoProfile -ExecutionPolicy Bypass -File services/strategy-runner/tools/acceptance/Restore-I5Worker.ps1
docker logs --tail 30 quantdesk-p9b8-worker
```

Verify ready, DB idle and host clean. The old fault container and control directory are retained. Reconciliation containment may require I6 before restoration and before full I5 signoff. The full 72-case system acceptance, real long network partition, API/DB restart, native recovery, cold environment lifecycle, frontend and production are not covered by this restricted phase.

## 4. Commit after gates

Review `git diff --check`, `git status --short`, stage explicit paths in manifest (exclude untracked ZIPs and external reports), then commit `test(m05): extend I5 authority and native fault acceptance`. Do not mark tests as passed until actual results are received. No API migration required. All changes are tests, pilot-only acceptance tooling, or documentation.
