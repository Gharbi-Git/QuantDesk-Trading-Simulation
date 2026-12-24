# QuantDesk M05 — FE15A: approved visualization and ML environment

## Scope

Install the first expansion of the existing immutable, approved Python 3.12.16
pilot environment: **Matplotlib and scikit-learn** with their complete compatible
wheel dependency closure. Preserve the exact resolved preexisting NumPy, pandas,
SciPy and transitive wheel artifacts (name, version, filename, SHA-256), not merely
their version ranges. The new environment gets a new content-addressed digest and
volume; the original digest, wheelhouse, lock, prepared volume and historical
execution evidence remain intact.

The broader proposed packages (PyArrow, Plotly, Seaborn, statsmodels, arch,
CVXPY, QuantLib, XGBoost and LightGBM) are deferred to a separate reviewed
environment checkpoint. Current policy permits 64 distributions, 512 MiB of
installed files and 24,000 entries; expanding all at once could exceed that
budget or violate the wheel integrity policy. This checkpoint does not relax it.

FE12–FE14 already support the new environment without frontend changes. FE13 will
read the active digest's verified lock, and FE14 will render actual Matplotlib PNG
and numeric chart frames. Real filesystem artifact collection remains separate.

## 1. Install the complete source files

Target: existing feature/m05-research-execution-frontend, with FE11R3/FE11R4
actually deployed, 4 CPU / 4 GiB worker, FE12–FE14 and local Windows Docker Desktop.
This is an overlay, not a whole repository. Extract into staging, then merge the
included services directory into the repository; replace only the named files.

```powershell
cd C:\QuantDesk-Trading-Simulation

code services/strategy-runner/tools/acceptance/research_environment.py
code services/strategy-runner/tools/acceptance/test_research_environment.py
code services/strategy-runner/tools/acceptance/Start-I7FPilot.ps1
```

New: research_environment.py and its tests. Complete replacement:
Start-I7FPilot.ps1 (derived from your FE11R3 script, retains prior guards and
now reads the selected digest from the actual mounted worker configuration).
No .NET, Rust or frontend source replacements and no worker image rebuild.

Run pure tooling regression first:

```powershell
py -3 services/strategy-runner/tools/acceptance/test_research_environment.py
if ($LASTEXITCODE -ne 0) { throw "FE15A tooling tests failed" }

git diff --check
git status --short
```

## 2. Stop the idle local pilot safely

Stop submitting executions. Verify active and pending counts both zero first:

```powershell
@'
SELECT
    (SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL) AS active_attempts,
    (SELECT count(*) FROM research_executions WHERE state NOT IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT')) AS pending_executions;
'@ | docker exec -i quantdesk-postgres-1 psql -X -v ON_ERROR_STOP=1 -U postgres -d quantdesk_m03_test
```

Then:

```powershell
py -3 services/strategy-runner/tools/acceptance/i5_host_audit.py
if ($LASTEXITCODE -ne 0) { throw "Host must be clean before environment switch" }
docker stop -t 200 quantdesk-p9b8-worker
if ($LASTEXITCODE -ne 0) { throw "Worker stop failed" }
```

Stop the dedicated API terminal with Ctrl+C. Verify no listeners:

```powershell
Get-NetTCPConnection -State Listen -LocalPort 5144,7257 -ErrorAction SilentlyContinue
```

Keep PostgreSQL, Keycloak and Docker Desktop running. Do not remove containers,
volumes or database rows, do not evict the original environment, and do not
retag or rebuild the verified FE11R4 worker. The script uses existing r6.idle()
guards for each phase, including offline journal and cgroup verification.

## 3. Acquire candidate wheels

```powershell
py -3 services/strategy-runner/tools/acceptance/research_environment.py acquire --confirm-exclusive-offline-pilot
if ($LASTEXITCODE -ne 0) { throw "Candidate acquisition stopped; preserve evidence" }
```

This copies the existing exact hash-verified approved wheels into a new wheelhouse and
runs a trusted, bounded network-enabled **pip download** helper using the already
pinned Linux Python runtime. It does not install packages, run sdists, build
packages, or expose a Docker socket or project files. The actual research
execution containers remain network-isolated. Candidate downloads require
internet connectivity from the trusted acquisition helper.

The script creates a new stage under the existing read-only Phase D mount:

```text
C:\QuantDesk\phase-d\fe15a-research\
    wheelhouse\
    requirements.in
    request.json
    base.json
    catalog.json
```

Expected: FE15A_CANDIDATES_READY_REVIEW_REQUIRED.

All new wheel entries start **revoked**. The copied previously approved
artifacts retain approval only if both the original catalog and exact hash agree.
If acquisition stops or times out, do not delete or rerun over its staging
directory. Inspect the error, the staged files and any residual named
quantdesk-fe15a-acquire-* helper before deciding how to recover.

## 4. Explicit administrator review

```powershell
code C:\QuantDesk\phase-d\fe15a-research\catalog.json

(Get-Content -Raw C:\QuantDesk\phase-d\fe15a-research\catalog.json | ConvertFrom-Json).wheels |
    Format-Table filename, sha256, status -AutoSize
```

Review each new distribution's exact upstream filename, SHA-256, producer,
version compatibility, license and security status. Review transitive wheels too.
For reviewed acceptances, change only the corresponding status from revoked
to approved in the catalog and save it. Do not blanket approve everything, edit
hashes to match unexpected bytes, or modify the generated request. If a required
artifact is rejected, preparation should fail rather than use it.

No third-party packages or automatic approvals are bundled. Future actual
version choices are resolved by the administrator's reviewed wheel set and
become exact pins in the new immutable lock.

## 5. Prepare and verify the expanded lock

```powershell
py -3 services/strategy-runner/tools/acceptance/research_environment.py prepare --confirm-exclusive-offline-pilot
if ($LASTEXITCODE -ne 0) { throw "Environment not approved/prepared; preserve evidence" }
```

Expected:

```text
FE15A_NUMERICAL_AND_PNG_NATIVE_SMOKE_OK
FE15A_APPROVED_ENVIRONMENT_PREPARED sha256:...
```

The script checks approved wheel size and entries conservatively, invokes the
existing network-disabled Phase D administrator to resolve, install, seal, and
verify the exact lock, refuses any changed base wheel, then launches a separate
bounded nonroot native smoke with the prepared volume mounted read-only. The
smoke imports numerical packages, fits a simple regression and actually writes a
Matplotlib PNG in memory. Normal on-demand reconstruction retains your existing
three-package smokeImports list for compatibility with the existing worker image;
the new packages are verified during explicit prepare and activate and the
immutable wheel and tree verification remains mandatory on subsequent use.

The authoritative policy may still reject a real wheel, a dependency closure,
or an installed tree on the user's actual machine (including prohibited
startup hooks or bytecode, incompatible versions, paths or budgets). This is
intentional. No limits are raised, no failed volume is force-removed, no new
digest is activated if verification fails. Report the exact output.

## 6. Activate the verified environment

```powershell
py -3 services/strategy-runner/tools/acceptance/research_environment.py activate --confirm-exclusive-offline-pilot
if ($LASTEXITCODE -ne 0) { throw "Do not start pilot; inspect activation and backup" }
```

Activation re-verifies the exact prepared lock and smoke, rechecks offline
worker identity, retains backup copies of the original control configuration,
and updates only the one worker's selected environment digest, lock/receipt paths
and maintenance plan. This does NOT recreate or rename the worker container or
modify its resource budget, image, journal, bridge or credentials. Existing
API policy remains one active dispatchable environment; old result history
retains its original immutable digest. Startup refuses inconsistent worker/
maintenance settings (including interrupted two-file edits).

Expected: FE15A_PROFILE_ACTIVATED_OFFLINE; note the original digest, new digest
and the printed rollback backup directory.

Restart:

```powershell
.\services\strategy-runner\tools\acceptance\Start-I7FPilot.ps1 -Mode All -AllProjects
```

Expected: M05_PILOT_ENVIRONMENT=sha256:<new digest>,
M05_NATIVE_CGROUP_ROOT_READY, M05_I7F_PILOT_READY, M05_ALL_PROJECT_DISPATCH_READY.

If an API instance is already running, do not use Worker-only startup for
a profile change: stop that API and use Mode All with the same selected profile.
Run the existing host audit again after startup.

## 7. Research Studio acceptance

1. Open Library Manager and confirm its verified digest equals the new startup
   digest, with matplotlib and scikit-learn in its actual package inventory.
2. Paste the entire included examples/fe15a_matplotlib_ml.py into a new Python
   file in your server-backed project. Save and Run. It imports real NumPy,
   pandas, sklearn, and Matplotlib, fits a chronological train/test regression
   on synthetic prices, reports RMSE, returns a real Matplotlib PNG and a
   second numeric plot.
3. Results -> Plot previews -> Load plots. Inspect both charts.
4. Download original PNG and download the numeric chart CSV. Check the 20 rows
   of held-out observations. Return to Runs, choose this historical execution,
   and reload both plot previews. No rerun should be needed.
5. Verify execution result's source/revision and environment digest. The old
   FE14 successful run must still retain its original environment digest.
6. Test normal script cancellation and run the host audit.

The plotting script uses the existing bounded /scratch writable area only. PNG
and chart-derived CSV are supported; arbitrary filesystem artifact collection
still requires its own implementation.

## Rollback (only if needed)

Stop submissions, verify DB/host idle and stop the worker then API as above.
Use the exact backup path printed by activation (do not invent one):

```powershell
py -3 services/strategy-runner/tools/acceptance/research_environment.py rollback --backup "<printed backup directory>" --confirm-exclusive-offline-pilot
```

The original prepared lock and volume must still be available. If rollback
fails, do not restart or delete any resources. On success use the same updated
Start-I7FPilot.ps1 -Mode All -AllProjects; it derives the restored digest from
the restored trusted configuration.

## Validation completed in the authoring workspace

- Four tooling unit tests passed: unchanged base, missing new package rejection,
  substituted wheel rejection, and pinned requirements preservation.
- Local Python executed the included ML and plotting example with already
  installed packages; its PNG and 20-point numerical chart both passed the
  actual FE14 plot decoder. Local library versions differ from your pilot.
- The native-smoke Python body passed locally, not in the target Docker sandbox.
- Docker Desktop, the real approved wheelhouse, Windows PowerShell, and actual
  package acquisition were unavailable in this workspace. Native preparation,
  version resolution, startup configuration, and live acceptance remain to be
  verified on your machine. The supplied files deliberately fail closed.
