# M05-FE19 / FE20 / FE21 / FE24 — native workspace publication

**Base:** validated FE18 native archive and project-file implementation (working-copy source bundle dated 2026-12-24 plus the FE18 full replacement overlay). This is a repo-root full-replacement package, not an entire repository and not a bootstrap installer.

## Scope and contract

| Phase | Changes |
|---|---|
| FE19 | Opt-in `mvp-003`: unique local Docker tmpfs-backed attempt volume with 64 MiB / 576 inodes, staged from the immutable admitted archive; a trusted keeper preserves the volume between staging, sandbox removal and bounded capture. The sandbox receives only its own writable workspace subpath. |
| FE20 | Trusted capture separate from stdout, gzip/GNU tar, 8 MiB compressed, 35 MiB decompressed framing ceiling, 2 MiB/file, 511 nodes, 32 MiB content, existing archive codec limits. Authenticated journaled result delivery, SHA-256 capture receipt, fenced settlement, project row lock and compare-and-swap, immutable new revision or no-op. Explicit conflict receipt and owner-only download. |
| FE21 | Persisted path in run configuration and admitted execution specification. Project root by default; selected existing saved folder otherwise. Entry script identity remains independent of cwd. Root, script parent and approved cwd are importable in the usual Python module search order. |
| FE24 | Automatic authoritative head refresh once a successful run settles; ordinary Explorer nodes instead of the historical Run outputs sidebar, native previews/downloads retained from FE18, native result publication receipt, dirty editor conflict protection. Legacy stdout exports remain available in historical Results. |

The policy is explicitly selected by the pilot API startup flag. Old `mvp-002` executions still use read-only workspace and existing previews. Native execution does NOT install packages, enable internet access, mount the host checkout, enable a terminal, or change the 4 CPU / 4 GiB fixed process profile. The user's normal `Path`, pandas, PyArrow, NumPy and Matplotlib APIs work inside the attempt. Writes outside `/workspace` are not project output; scratch and outputs mounts remain temporary. Absolute paths outside the workspace are not mapped into a project.

### Ownership and failure semantics

- No user code executes in the trusted keeper; GNU tar runs after verified sandbox closure/cgroup removal, without symlink dereference, and streams the owned subpath. The keeper's mount is writable for initialization but the collector's fixed command only reads it; no researcher can invoke it. The API rejects traversal, nonportable paths, case-fold collisions, missing parents, links, special entries, excessive lengths/expansion, and file/folder type substitutions. A regular file whose permissions prevent collection causes an unavailable capture, not a partial publication.
- The working volume persists only until collection/cleanup. Sender journal retains the bounded result bytes until acknowledgement; existing worker recovery deletes abandoned resources and cannot publish an uncertain attempt. Delivery replay uses the existing payload identity and committed receipt. A crash before the delivery is journaled can lose the candidate, not overwrite a project.
- `SUCCEEDED` means verified Python success; the separate receipt states `PUBLISHED` (new revision), `UNCHANGED` (no new revision), `CONFLICT` (head advanced), `REJECTED` (invalid tree/limits), `UNAVAILABLE` (capture failed), or `NOT_APPLICABLE` (unsuccessful observed run).
- No publication on failed/cancelled/timed-out/unverified attempts. Finalization and delivery acknowledgement commit with the project head mutation. Conflicting candidates have a 24-hour authorized retrieval window; the authenticated private delivery evidence is retained under the existing database retention behavior (expiry is an access limit, not physical deletion). The conflict download is a whole project ZIP, not a merge.
- Source node IDs are preserved for surviving paths of the same kind. Rename is represented as delete/add; new paths receive new server IDs. A successful script may modify/delete existing project files; this is intentional normal filesystem behavior. No-op runs avoid unnecessary revision writes. Existing revisions and historical run reproducibility never change.
- A separate trusted helper has its own existing bounded 256 MiB limit. The native tmpfs size is counted within the existing 256 MiB writable capacity envelope (64+16+128+1 MiB, plus read-only mqueue). This kernel/tmpfs behavior, cgroup accounting, cleanup and Docker Desktop compatibility need real host validation. No production enablement is intended by this pilot.

## Verification performed here

- TypeScript `tsc --noEmit`: passed.
- Frontend Vitest: 61 files / 1,984 tests passed with temporary equivalent runtime Ajv validator because the cached environment lacks esbuild; actual production Vite/esbuild build must be run on your machine. The temporary test config is not shipped.
- Python signal-gate regression: 9 existing tests passed with the local interpreter path substituted; additional native cwd/relative-write/import test passed with the same adaptation. Actual worker image's exact interpreter path is tested by the Linux image build.
- C# native gzip/tar decoder tests, persisted configuration tests, Rust native working-directory test, and frontend refresh/receipt tests are included. **.NET, Rust, Docker Engine, PostgreSQL and live pilot are not available in this authoring environment**: API build, EF migration verification, Linux executable build/Clippy/tests, live Docker volume and settlement acceptance are required before treating the checkpoint as green.
- The repository checkout excludes some generated/build files and original `src/bin` sources by the user's bundle rules; the ZIP assumes those unchanged files remain in your real checkout.

## 1 — Apply and run regression, before deploying

Extract this ZIP **into the repository root** `C:\QuantDesk-Trading-Simulation`, retain paths, overwrite only listed files. Preserve all unrelated local changes. Review the manifest and the diffs first. In PowerShell:

```powershell
cd C:\QuantDesk-Trading-Simulation
git status --short
git diff --check
$Modules = ".\apps\api\src\QuantDesk.Modules"
$Api = ".\apps\api\src\QuantDesk.Api"

dotnet test apps/api/tests/QuantDesk.UnitTests --filter "FullyQualifiedName~NativeWorkspaceCaptureTests|FullyQualifiedName~NativeWorkingDirectoryIsPersistableAndValidated"
if ($LASTEXITCODE -ne 0) { throw "Native workspace unit tests failed" }

dotnet ef migrations has-pending-model-changes --project $Modules --startup-project $Api --context QuantDeskDbContext
if ($LASTEXITCODE -ne 0) { throw "EF model mismatch" }

Push-Location apps/web
try {
    npm ci
    if ($LASTEXITCODE -ne 0) { throw "npm ci failed" }
    npm test
    if ($LASTEXITCODE -ne 0) { throw "Frontend tests failed" }
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "Production frontend build failed" }
} finally { Pop-Location }

docker build --target test -f infra/docker/strategy-runner.Dockerfile -t quantdesk-strategy-runner:m05-fe19-fe24-test .
if ($LASTEXITCODE -ne 0) { throw "Linux build/tests/Clippy failed" }

docker run --rm quantdesk-strategy-runner:m05-fe19-fe24-test cargo test --locked --offline --test sandbox_specification native_workspace_binds_only_a_saved_directory
if ($LASTEXITCODE -ne 0) { throw "Native policy specification test failed" }
```

Run the normal API unit and integration regressions against your established isolated test database configuration, NOT against production. Apply the new migration to each dedicated test database that the integration tests require; see step 2 for the pilot. Do not start the new API with an unmigrated database.

## 2 — Offline swap and migration (exclusive pilot)

Keep the pilot isolated. First verify no active attempts or nonterminal executions:

```powershell
@'
BEGIN READ ONLY;
SELECT (SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL) AS active_attempts,
       (SELECT count(*) FROM research_executions WHERE state NOT IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT')) AS pending_executions;
COMMIT;
'@ | docker exec -i quantdesk-postgres-1 psql -X -v ON_ERROR_STOP=1 -U postgres -d quantdesk_m03_test
py -3 services/strategy-runner/tools/acceptance/i5_host_audit.py
```

Both counts must be zero, audit green. Back up the pilot database using the existing backup procedure. Stop the idle worker and stop the **verified pilot API process** (not an unknown PID). Ensure both ports 5144/7257 are unbound. Do not remove worker state/volume or prune images.

```powershell
$OldImage = (docker inspect quantdesk-p9b8-worker --format '{{.Image}}').Trim()
docker tag $OldImage quantdesk-strategy-runner:m05-pre-native-retained
if ($LASTEXITCODE -ne 0) { throw "Old image preservation failed" }

docker stop -t 200 quantdesk-p9b8-worker
Get-NetTCPConnection -State Listen -LocalPort 5144,7257 -ErrorAction SilentlyContinue
# If either port still listens, identify the process (Get-Process -Id ...),
# stop only the QuantDesk pilot API, then repeat the listener check.

if (-not $env:QD_M03_TEST_CONNECTION_STRING) { throw "Pilot test connection is missing" }
# Confirm the connection targets quantdesk_m03_test on localhost without printing credentials.
dotnet ef migrations script 20261224010000_ResearchNativeSourceArchive 20261224023000_ResearchRunWorkingDirectory --project $Modules --startup-project $Api --context QuantDeskDbContext --output "$env:TEMP\qd-fe19-fe24.sql"
if ($LASTEXITCODE -ne 0) { throw "Migration SQL generation failed" }
code "$env:TEMP\qd-fe19-fe24.sql"
# Review SQL before proceeding.
dotnet ef database update --project $Modules --startup-project $Api --context QuantDeskDbContext --connection $env:QD_M03_TEST_CONNECTION_STRING
if ($LASTEXITCODE -ne 0) { throw "Pilot migration failed" }

dotnet build $Api
if ($LASTEXITCODE -ne 0) { throw "API build failed" }

$CliImage = (docker image inspect docker:cli --format '{{index .RepoDigests 0}}').Trim()
docker build --build-arg "CLI_IMAGE=$CliImage" --build-arg "TEST_IMAGE=quantdesk-strategy-runner:m05-fe19-fe24-test" -f infra/docker/strategy-runner-acceptance.Dockerfile -t quantdesk-strategy-runner:m05-perf-acceptance .
if ($LASTEXITCODE -ne 0) { throw "Acceptance image build failed" }

docker run --rm --network none --entrypoint /usr/bin/python3 quantdesk-strategy-runner:m05-perf-acceptance -c "from pathlib import Path; b=Path('/opt/quantdesk/bin/quantdesk-strategy-runner').read_bytes(); assert b'mvp-003' in b and b'Native workspace capture' in b; print('FE19_NATIVE_WORKER_PRESENT')"
if ($LASTEXITCODE -ne 0) { throw "Native executable not verified" }

py -3 services/strategy-runner/tools/acceptance/perf_deploy.py --confirm-exclusive-offline-pilot
if ($LASTEXITCODE -ne 0) { throw "Offline worker swap failed" }

# Only unblock the reviewed startup script if Windows marked the extracted file as downloaded.
Unblock-File -LiteralPath .\services\strategy-runner\tools\acceptance\Start-I7FPilot.ps1
.\services\strategy-runner\tools\acceptance\Start-I7FPilot.ps1 -Mode All -AllProjects -NativeWorkspace
```

Check worker Ready, API health, then restart the frontend. The existing approved environment including pandas/Matplotlib/PyArrow remains unchanged. Confirm the library manager still shows the matching environment identity. A rollback to the old runtime while native work is pending is not supported; first settle/recover and verify no pending or unreleased attempts, then disable native admission. Do not change the database manually.

## 3 — Live proof, in a new disposable project

Create saved folders `data` and `models`; add `models/helper.py` and root `main.py` directly in the workbench (not PowerShell).

`models/helper.py`:

```python
def prices():
    return [100.0, 101.5, 99.25, 104.0]
```

`main.py`:

```python
from pathlib import Path
import pandas as pd
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from models.helper import prices

out = Path("data")
out.mkdir(exist_ok=True)
frame = pd.DataFrame({"day": [1,2,3,4], "price": prices()})
frame.to_csv(out / "prices.csv", index=False)
frame.to_parquet(out / "prices.parquet", index=False)
fig, ax = plt.subplots(figsize=(7, 4))
ax.plot(frame.day, frame.price, marker="o")
ax.set(xlabel="Day", ylabel="Synthetic price", title="Native workspace smoke")
fig.tight_layout()
fig.savefig(out / "prices.png", dpi=96)
plt.close(fig)
print("FE19_FE20_NATIVE_PUBLICATION_OK", Path.cwd())
```

Run File from root. Expected: SUCCEEDED and publication PUBLISHED, new saved revision, Explorer automatically shows `data/prices.csv`, `data/prices.parquet`, `data/prices.png` with no copy action and no .qdb64. Open PNG, download Parquet and CSV, reload browser, export project ZIP: all paths and original bytes remain. Create a new root `reuse.py`, save, run:

```python
from pathlib import Path
import pandas as pd
a = pd.read_csv("data/prices.csv")
b = pd.read_parquet("data/prices.parquet")
pd.testing.assert_frame_equal(a, b)
assert Path("data/prices.png").read_bytes().startswith(b"\x89PNG\r\n\x1a\n")
print("FE20_NATIVE_REUSE_OK")
```

Expected UNCHANGED for this read-only run. Create a persisted run configuration selecting root `reuse.py`, select `data` as working directory, then use a separate root script:

```python
from pathlib import Path
from models.helper import prices
assert Path.cwd().name == "data"
Path("nested").mkdir(exist_ok=True)
Path("nested/mean.txt").write_text(str(sum(prices())/len(prices())))
print("FE21_CWD_OK", Path.cwd())
```

Use that script as configuration entry point. Expected `data/nested/mean.txt`, not a root file. Reload and verify configuration persists. Try selecting a removed folder, expecting blocked execution.

Negative tests in disposable project:
1. Write a marker file, then raise an exception. No new project revision or marker.
2. Write a marker, then sleep 30 seconds, cancel after RUNNING. No marker. A subsequent simple run succeeds without journal deletion.
3. Run a script that writes a marker after 10 seconds, and save a concurrent edit from another tab/client before the run finishes. Expected CONFLICT, editor head wins, candidate ZIP available for authorized owner. Attempt unauthorized access with another researcher account: denied.
4. Same but leave unsaved dirty editor changes: no silent discard. Reconcile or explicitly reload.
5. Create a symlink or >2 MiB file in the disposable sandbox: publication REJECTED or UNAVAILABLE, original project untouched. Do not run these in a valuable project.
6. Generate a binary/text file named under a Unicode folder. Export project ZIP and reimport, verify exact contents. Rename/delete ordinary files through Explorer and through successful scripts.
7. Run an old historical result; legacy previews/downloads still work, normal Explorer contains saved project files only.
8. Check that database has no active attempts/pending executions and host audit returns `M05_I5_HOST_AUDIT_OK` with all counts zero after every negative test. If reconciliation is unresolved, stop submitting new executions and diagnose; do not clear journal or database rows.

After tests, inspect `workspacePublication` in the result API, and `reproducibility.workingDirectory`. Verify old execution's revision ID is still the input revision, and the receipt identifies a new output revision. Only commit when all local and live acceptance gates are green.
