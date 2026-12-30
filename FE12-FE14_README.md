# QuantDesk M05 — FE12–FE14 combined implementation

## Scope and prerequisites

Target branch: feature/m05-research-execution-frontend, with FE11R3 and FE11R4
source changes, FE10 active execution discovery, and the existing mvp-002 resource
profile. This archive contains complete replacement/new source files at repository-relative
paths. It is NOT a complete repository; do not delete existing files.

The user's last runtime check printed FE11R4_BOOTSTRAP_PRESENT: False. A successful
test image build does not update the running worker. FE12–FE14 require no runner
source changes, but correct FE11R4 deployment should be completed independently
before final acceptance. Never replace a worker with active, quarantined or
unsettled attempts. Use the existing audited offline pilot deployment procedure;
do not delete the PostgreSQL data, worker journal, source volumes or dependency
cache. Verify the actual running image/bootstrap, not merely the image tag.

## 1. Apply

1. Check out your current feature branch. Keep your existing uncommitted work safe.
2. Extract the archive into a staging directory and copy the included `apps`
   directory into the repository root, merging folders and replacing the named
   complete files only. All existing FE11 source stays intact.
3. The single integration seam in Program.cs is supplied as a narrow patch, not
   a full-file replacement. This deliberately avoids overwriting other developers'
   route registrations. From the repository root, after placing the archive's
   integration directory there or adjusting the path:

```powershell
git apply --check integration/FE13-map-endpoint.patch
git apply integration/FE13-map-endpoint.patch
```

If the patch context has changed, open the current file:

```powershell
code apps/api/src/QuantDesk.Api/Program.cs
```

Immediately after the existing `app.MapResearchExecutionEndpoints();`,
add the following one line (only once):

```csharp
app.MapResearchLibraryEndpoints();
```

No new npm or NuGet dependencies. No migrations. No changed resource limits,
worker budget, sandbox settings, admission behavior, or public QEC schemas.

## FE12 — Process console

- Console is the default view; stdout/stderr display in distinct sections.
- Adjacent captured chunks are concatenated without adding whitespace.
- Lifecycle and Raw events remain available; Raw events preserves sequence events.
- Search, wrap, raw selected-output copy and TXT download.
- Plot frame lines are represented by a readable marker in the process views.
  Raw events and the raw selected-output export retain the original.
- Existing diagnostics, submission retries, state observation and history remain.
- Result view displays total submission-to-completion elapsed milliseconds. This
  includes queue/preparation/settlement, not just Python wall clock.

The UI displays the retained evidence rather than a live shell. Output can be
reported in batches during finalization; there is no claim of real-time streaming.

## FE13 — Approved Library Manager

Authenticated read-only GET /api/research/execution-environments. Its source
of truth is the administrator-configured ApprovedEnvironments and each immutable
digest-addressed dependency lock. The endpoint validates the lock's SHA-256,
shape, Python version, package names, package versions, wheel filenames and hashes.
No arbitrary path is served. The API returns metadata only, never wheel paths,
host files, credentials or lock contents.

The local Development default is:

```text
%LOCALAPPDATA%\QuantDesk\dependency-cache\<64 hex digest>\lock.json
```

For a different trusted local cache path, set `ResearchExecution__EnvironmentLockDirectory`
to the absolute root in the API process environment. Restart the API with the
existing pilot configuration. Do not set admission overrides before running the
default-admission integration test suite.

The panel shows the verified lock, Python runtime identity/digest, configured
dispatch status, searchable pinned packages, pin copying, download of all lock
pins, and conservative comparison with the current workspace requirements.txt.
The default inspection selects python-default if present; inspection does NOT
switch execution environments. A verified lock is not proof that a native worker
is online or a dependency volume is currently mounted. If a lock is missing or
does not match, inventory is explicitly unavailable.

To declare a dependency, copy its exact pin into the root requirements.txt,
save the server revision and run using the existing approved environment. The
manifest is not a pip installer; the panel does not resolve arbitrary requirements
or install dependencies. Other packages must be approved and prepared through the
existing administrator dependency-cache pipeline before they can be imported.
An imported package that is absent from the approved environment is expected
to fail. No outbound internet or pip during Run.

## FE14 — Script-generated plots

A simple versioned application-level stdout preview frame is used:

```text
@@QUANTDESK_PLOT_V1@@ {"kind":"line","title":"Example","xLabel":"Day","yLabel":"Value","x":["1","2"],"series":[{"name":"NAV","values":[100,102]}]}
```

The Results view (including historical results) can load plots on demand. It
reads the validated paginated QEC events and requires matching terminal identity,
complete stdout bytes, contiguous event sequence, and bounded evidence. After
validation the frontend renders the actual numeric series in a canvas, provides
a readable chart data table, exports PNG, and generates CSV from the exact chart
data. Max eight previews, four series each, 1000 points each. Line labels are
categorical; x positions are evenly spaced. CSV text cells are escaped against
spreadsheet formula injection.

A PNG preview is also supported. The second example uses genuine Matplotlib
with Agg, saving the plot to an in-memory PNG and emitting Base64 bytes in the
frame. The frontend checks signature, bounded dimensions (1600x1200), chunk
lengths, CRCs, allowed chunk types and size (384 KiB encoded source bytes before
Base64) and renders via a disposable PNG blob URL. PNG export returns the
original bytes. Unsupported/incomplete frames are not displayed.

This is a deliberately bounded preview protocol over persistent stdout, not
a new QEC structured-result or filesystem artifact collection service. It does
not support arbitrary CSV files, arbitrary images/HTML, `plt.show()` interception,
or collecting files from the sandbox. PNG support requires matplotlib already
present in the approved environment. The stdlib chart works without third-party
packages. The genuine server-side structured results and artifacts remain
DISABLED until a separately designed and tested artifact collection milestone.

## 2. Automated acceptance (PowerShell)

Run from the repository root with the normal test environment and without
pilot admission overrides.

```powershell
dotnet test apps/api/QuantDesk.sln --filter FullyQualifiedName~ResearchLibraryLockTests
if ($LASTEXITCODE -ne 0) { throw "FE13 lock tests failed" }
dotnet test apps/api/QuantDesk.sln
if ($LASTEXITCODE -ne 0) { throw "API regression failed" }

cd apps/web
npm test -- src/features/strategies/tests/researchConsolePresentation.test.ts src/features/strategies/tests/researchLibraryCatalog.test.ts src/features/strategies/tests/researchPlots.test.ts
if ($LASTEXITCODE -ne 0) { throw "FE12–FE14 targeted tests failed" }
npm test
if ($LASTEXITCODE -ne 0) { throw "Frontend regression failed" }
npm run build
if ($LASTEXITCODE -ne 0) { throw "Frontend build failed" }
cd ../..
git diff --check
git status --short
```

Restart the verified pilot API after the build, using your existing FE11R3/R4
startup workflow with `-AllProjects` for the test project. Confirm there are no
unsettled jobs before restarting the worker. Verify the binary marker on the
running worker:

```powershell
docker exec quantdesk-p9b8-worker /usr/bin/python3 -c "from pathlib import Path; print('FE11R4_BOOTSTRAP_PRESENT:', b'--qd-script-bootstrap-v1' in Path('/opt/quantdesk/bin/quantdesk-strategy-runner').read_bytes())"
```

Expected True after FE11R4 has actually been deployed.

## 3. Browser end-to-end acceptance

1. Open a server-backed project. In Workbench, paste the full source from
   examples/fe14_research_plot.py into pipeline.py. Save and run.
2. Expect SUCCEEDED and a readable multi-line console with final equity and
   return. Try stdout, lifecycle, raw events, Wrap, search, copy and TXT export.
3. Results → Plot previews → Load plots. The chart should show two distinct
   30-point series. Expand data and download CSV and PNG. Open both downloaded
   files and compare the values to the Python output. Return to a historical
   run and load the same plot.
4. Library Manager → inspect python-default. Confirm its digest equals the
   terminal result's environment digest and the package inventory is verified.
   Search a package, copy a pin, paste into requirements.txt and save.
   An unavailable lock is not a fake package list: inspect the backend config.
5. Only if matplotlib is in the verified inventory, paste and run
   examples/fe14_matplotlib_plot.py. Load the plot and download the original PNG.
   Otherwise use the stdlib example now and separately prepare an approved
   environment containing matplotlib through the already-existing admin pipeline.
6. Run an ordinary failing script and a script with an incomplete frame. Confirm
   diagnostics, FAILED/CANCELLED/TIMED_OUT semantics and raw output still work.
   Malformed frames must not crash the console/Results.
7. Run the established host audit:
   `py -3 services/strategy-runner/tools/acceptance/i5_host_audit.py`.

## Verification performed in the preparation workspace

- Executed both Python examples locally (including installed Matplotlib 3.10.8).
- Exercised the actual TS console transformation, catalog validation, numeric
  preview decoder, actual Matplotlib PNG validation, and matching/mismatching
  terminal-event evidence via Node 24's type stripping. Passed.
- Full Vite/Vitest/TypeScript and .NET build and live Docker pilot were not
  available in this workspace. The automated and browser commands above must
  be executed on the real repository before committing or merging.

Suggested commit after all checks:
```powershell
git add apps/web/src/features/strategies apps/api/src/QuantDesk.Api/Research/ResearchLibraryEndpoints.cs apps/api/src/QuantDesk.Api/Program.cs apps/api/tests/QuantDesk.IntegrationTests/ResearchLibraryLockTests.cs
git diff --cached --check
git commit -m "feat(m05-fe): deliver research console, approved library catalog and plot previews"
```
