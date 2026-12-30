# QuantDesk M05 — FE15B + FE17 bounded file workflow

Complete repository-relative replacement files based on FE11R4, FE11R5, FE15A
and UX01–UX06/FE17A. This is an overlay, not a full repository.

## What is implemented

| Checkpoint | Delivered |
| --- | --- |
| FE15B | Separate administrator-only PyArrow acquisition, review, immutable lock/volume preparation, Parquet/ML/PNG smoke and offline activation/rollback. Existing exact FE15A pins retained. |
| FE17B (bounded) | Authorized Python bootstrap automatically exports small regular CSV, Parquet/PQT and PNG files under /outputs after ordinary successful script return or SystemExit(0). **Untrusted stdout frames**, not native trusted worker collection. |
| FE17C (bounded) | Existing authenticated execution/history/result/event APIs and PostgreSQL event persistence are reused. Complete ordered stdout and matching terminal evidence required. Download reconstructs bytes from the existing events. No new API or schema. |
| FE17D | Explorer Run outputs section, successful run selection, file list, refresh, download, Copy to project. Also visible in Results. |
| FE17E | Explorer upload to selected project folder, UTF-8 text/CSV/Python/JSON/Markdown; binary Parquet/PQT explicit .qdb64 sidecar. No silent overwrite. CSV table preview and Parquet signature screening. |
| FE17F (bounded) | Copy/import into a new working revision; read CSV normally and decode a Parquet sidecar with the included quantdesk_files.py helper. Existing module imports unchanged. |

QEC artifacts.status remains DISABLED. This feature is generated file
**exports**, not authoritative native artifacts. Source snapshots stay
read-only; no sandbox, worker lease, fencing, resource, environment integrity
or authorization policy has been relaxed. The stdout budget is shared with
these frames, so a large console stream can cause truncation or an output
limit stop. A script can produce its own frames; they never prove native file
identity, completeness, execution success or trusted cleanup.

The original full native FE17B-F implementation is NOT complete: separate
trusted worker artifact collection, persistent native blobs/descriptors,
artifact-specific download API, native dataset mount binding, and large
binary project imports require coordinated runtime/DB/protocol changes.

## Limits

- /workspace is still read-only; write output beneath /outputs, not beside
  your source. /scratch is temporary and is not collected.
- 8 export files, 128 KiB each, 256 KiB total decoded per run, 3 path
  segments and 256 scanned entries; safe portable ASCII names up to 100
  characters per segment. No symlinks, hardlinks or special files.
- Successful return only. Failure, cancellation, timeout, abrupt process
  exit and incomplete stdout do not yield usable generated exports. Files
  created only by late interpreter shutdown may be missed.
- CSV preview uses the existing 2,000-row / 32-column bounds. Safe CSV
  export neutralizes formulas; original bytes are downloadable as .txt.
- Parquet exact bytes are reconstructed, but screening checks only signature
  and footer length, not full contents. Inspect in PyArrow.
- PNG is screened by the existing PNG parser. Download is not execution.
- External upload: one file at a time, 1 MiB maximum, existing workspace
  quotas apply. Binary inputs use additional base64 source bytes and must
  be decoded via the included helper, not handed directly to pandas.
- Run outputs shows the latest 50 executions, and successful runs only.
  Reuse needs Save/Autosave and a new immutable committed revision.
- Existing event retention governs generated file availability. There is
  no independent artifact retention policy.

## 1. Apply and test

Extract outside the repository, review FE17-manifest.json. It identifies every
source file, whether new, SHA-256 and known preimage (LF-normalized) for
replacements. Compare independently changed files before replacing them.
Examples are project files to create/upload in Studio, not app source.
No modifications to Program.cs, Library Manager API, FE11R5 service.rs,
Start-I7FPilot.ps1, Vite/package files, resource profiles, schemas or API.

From the repo root (adjust the extraction path):

    cd C:\QuantDesk-Trading-Simulation
    $Extract = "C:\Users\YOUR_NAME\Downloads\QuantDesk_M05_FE15B_FE17_bounded_full_replacements"
    git status --short
    Copy-Item "$Extract\apps\web\src\*" ".\apps\web\src" -Recurse -Force
    Copy-Item "$Extract\services\strategy-runner\*" ".\services\strategy-runner" -Recurse -Force
    git diff --check
    cd apps/web
    npm test
    if ($LASTEXITCODE -ne 0) { throw "Frontend regression failed" }
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "Frontend build failed" }
    cd ../..
    py -3 services/strategy-runner/tools/acceptance/test_research_environment_parquet.py
    if ($LASTEXITCODE -ne 0) { throw "FE15B tooling tests failed" }

    cargo test --manifest-path services/strategy-runner/Cargo.toml --locked
    if ($LASTEXITCODE -ne 0) { throw "Rust regression failed" }
    cargo clippy --manifest-path services/strategy-runner/Cargo.toml --all-targets --locked -- -D warnings
    if ($LASTEXITCODE -ne 0) { throw "Clippy failed" }

Retain the current image BEFORE retagging the acceptance image:

    $OldImage = (docker inspect quantdesk-p9b8-worker --format '{{.Image}}').Trim()
    docker tag $OldImage quantdesk-strategy-runner:m05-pre-fe17-retained
    if ($LASTEXITCODE -ne 0) { throw "Could not retain existing image" }

    docker build --target test -f infra/docker/strategy-runner.Dockerfile -t quantdesk-strategy-runner:m05-fe17-test .
    if ($LASTEXITCODE -ne 0) { throw "Linux regression failed" }

    docker run --rm --network none --entrypoint /usr/bin/python3 quantdesk-strategy-runner:m05-fe17-test /repo/services/strategy-runner/tests/generated_file_export_acceptance.py
    if ($LASTEXITCODE -ne 0) { throw "Generated file export tests failed" }

    $CliImage = (docker image inspect docker:cli --format '{{index .RepoDigests 0}}').Trim()
    docker build --build-arg "CLI_IMAGE=$CliImage" --build-arg "TEST_IMAGE=quantdesk-strategy-runner:m05-fe17-test" -f infra/docker/strategy-runner-acceptance.Dockerfile -t quantdesk-strategy-runner:m05-perf-acceptance .
    if ($LASTEXITCODE -ne 0) { throw "Acceptance image build failed" }

    docker run --rm --network none --entrypoint /usr/bin/python3 quantdesk-strategy-runner:m05-perf-acceptance -c "from pathlib import Path; assert b'@@QUANTDESK_FILE_V1@@' in Path('/opt/quantdesk/bin/quantdesk-strategy-runner').read_bytes(); print('FE17_EXPORT_BOOTSTRAP_PRESENT')"
    if ($LASTEXITCODE -ne 0) { throw "New launcher missing" }

## 2. Deploy new worker FIRST, still using FE15A

Do not submit more work throughout the offline procedure. Check both counts:

    @'
    SELECT
      (SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL) AS active_attempts,
      (SELECT count(*) FROM research_executions WHERE state NOT IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT')) AS pending_executions;
    '@ | docker exec -i quantdesk-postgres-1 psql -X -v ON_ERROR_STOP=1 -U postgres -d quantdesk_m03_test

Both must be zero. Otherwise stop and use existing recovery, not database
edits or deletion of resources. While the API and worker are healthy:

    py -3 services/strategy-runner/tools/acceptance/i5_host_audit.py
    if ($LASTEXITCODE -ne 0) { throw "Host audit failed" }

Stop the worker gracefully, stop the dedicated API terminal with Ctrl+C;
confirm no API listeners before deployment:

    docker stop -t 200 quantdesk-p9b8-worker
    Get-NetTCPConnection -State Listen -LocalPort 5144,7257 -ErrorAction SilentlyContinue

    py -3 services/strategy-runner/tools/acceptance/perf_deploy.py --confirm-exclusive-offline-pilot
    if ($LASTEXITCODE -ne 0) { throw "Worker deployment failed" }

Do not bypass idle guards. Preserve printed worker names, retained images
and journals. Keep API and worker stopped for FE15B. Alternatively skip
FE15B initially and start the pilot to test CSV and PNG only.

## 3. FE15B acquisition, review and activation

Separate admin script; FE15A original remains intact. Existing 512 MiB /
24,000-entry policy and exact prior approved wheel pins are preserved.
PyArrow may not fit the unchanged dependency budget; failure must stop
activation. No blanket approval or security-policy relaxation.

    py -3 services/strategy-runner/tools/acceptance/research_environment_parquet.py acquire --confirm-exclusive-offline-pilot
    if ($LASTEXITCODE -ne 0) { throw "Acquisition failed" }

Expected FE15B_CANDIDATES_READY_REVIEW_REQUIRED. New wheel candidates are
revoked by default. Screen exact SHA256, yanked status, licenses, provenance
and advisories, as in FE15A. Example PowerShell screening:

    $Stage = "C:\QuantDesk\phase-d\fe15b-parquet"
    $Catalog = Get-Content -Raw "$Stage\catalog.json" | ConvertFrom-Json
    $Review = foreach ($Wheel in $Catalog.wheels | Where-Object status -eq 'revoked') {
        $Parts = $Wheel.filename -split '-'
        $Package = $Parts[0] -replace '_','-'
        $Version = $Parts[1]
        $Release = Invoke-RestMethod "https://pypi.org/pypi/$Package/$Version/json" -ErrorAction Stop
        $Published = @($Release.urls | Where-Object { $_.filename -ceq $Wheel.filename })
        $Local = (Get-FileHash -Algorithm SHA256 -LiteralPath "$Stage\wheelhouse\$($Wheel.filename)").Hash.ToLowerInvariant()
        [PSCustomObject]@{
            Package=$Package; Version=$Version
            CatalogMatch=($Wheel.sha256 -eq "sha256:$Local")
            PyPIMatch=($Published.Count -eq 1 -and $Published[0].digests.sha256 -eq $Local)
            Yanked=if($Published.Count -eq 1){$Published[0].yanked}else{"Unknown"}
            Advisories=if($Release.PSObject.Properties['vulnerabilities']){@($Release.vulnerabilities | Where-Object {$null -ne $_}).Count}else{"Unknown"}
            License=$Release.info.license_expression
        }
    }
    $Review | Format-Table -AutoSize

These are screening checks, not a complete security audit. Review the actual
license text and advisories before approving exact candidates. Do not change
hashes or old locks. If unresolved, continue with FE15A/CSV/PNG only.

    code C:\QuantDesk\phase-d\fe15b-parquet\catalog.json

After review only:

    py -3 services/strategy-runner/tools/acceptance/research_environment_parquet.py prepare --confirm-exclusive-offline-pilot
    if ($LASTEXITCODE -ne 0) { throw "FE15B preparation failed; do not activate" }

Expect FE15B_NUMERICAL_PNG_PARQUET_SMOKE_OK and
FE15B_APPROVED_ENVIRONMENT_PREPARED with a new digest.

    py -3 services/strategy-runner/tools/acceptance/research_environment_parquet.py activate --confirm-exclusive-offline-pilot
    if ($LASTEXITCODE -ne 0) { throw "FE15B activation failed" }

Preserve the printed backup path (bound to the newly deployed container's
ID). Offline rollback if needed:

    py -3 services/strategy-runner/tools/acceptance/research_environment_parquet.py rollback --backup "<printed backup directory>" --confirm-exclusive-offline-pilot

Do not rename worker containers before using this backup. Older worker image
rollback is a separate offline operation with the existing guarded process.

## 4. Start and smoke-test

Restart Vite after applying frontend files. Keep current FE11R5 starter;
it derives the selected environment digest from the actual mounted config.

    .\services\strategy-runner\tools\acceptance\Start-I7FPilot.ps1 -Mode All -AllProjects
    docker inspect quantdesk-p9b8-worker --format 'Status={{.State.Status}} Started={{.State.StartedAt}}'
    Invoke-RestMethod https://localhost:7257/health

If PowerShell blocks the reviewed local script from the ZIP, use the prior
per-file unblock procedure, not a global execution-policy downgrade.
Check Library Manager for the actual approved PyArrow version if activated.

## 5. Test the full bounded workflow

Create a server-backed project FE17-File-Integration. Create folders and
import or paste the files from examples/fe17-file-integration:

    main.py
    reuse.py
    quantdesk_files.py
    requirements.txt
    data/prices.csv
    models/__init__.py
    models/analytics.py

Use Explorer Upload into the selected folder; wait for autosave. Run main.py.
It creates normal files under /outputs/research, without manually printing
base64. Expected SUCCEEDED and PROJECT_CSV_READ_OK, PROJECT_MODULE_IMPORT_OK,
CSV_ROUNDTRIP_OK, PARQUET_ROUNDTRIP_OK (if FE15B activated), and
FE17_FILE_GENERATION_OK. Without FE15B expect PARQUET_NOT_AVAILABLE instead.

1. Open Results → Generated files. Download analytics.csv (spreadsheet-safe),
   analytics.parquet (exact bytes) and equity.png. Raw event export keeps frames.
2. Explorer → Run outputs; select successful run. Select data/ in the workspace,
   then Copy to project for analytics.csv and analytics.parquet. Binary will
   be saved as analytics.parquet.qdb64. Confirm saved revision.
3. Run reuse.py. Expected CSV_REUSE_OK, PARQUET_REUSE_OK, FE17_REUSE_OK and
   10 rows × 6 columns. Without FE15B skip Parquet reuse.
4. Switch projects/back or refresh. Historical run outputs reconstruct from
   persisted execution events. Re-copy into the same folder; duplicate must
   reject rather than overwrite. Upload external CSV/Parquet using same UI.
5. Generate 129 KiB CSV and a small valid CSV; oversized file must be omitted.
6. Cancel a run before success; no reusable exports. Run another script;
   verify worker remains ready and host audit passes.
7. Check autosave, charts, Library Manager, multiproject dispatch and idle
   recovery. Commit only after all required live tests are green.

## Full-native follow-up — NOT included

Use explicit QEC version/capability negotiation for worker-owned artifact
collection. Implement attempt-owned output volume identity, freeze after
process-tree quiescence, bounded non-following descriptor-relative collection
by the trusted worker, cleanup and crash recovery using existing fencing.
A post-exit tmpfs read is not reliable. Deliver immutable content-addressed
blobs and descriptors in replay-safe fenced transactions; implement
owner/project/result-scoped download, quotas, retention and garbage collection.
Implement verified dataset identities and read-only CSV/Parquet mounts
without silently changing text-only source archive v1. Only then present
authoritative native-artifact records. The bounded preview workflow is
separate and must not falsely certify file identity or process success.

## Verification

See FE17_VALIDATION.md. The source was assembled from previous overlays, not
a live checkout of your local Windows branch. Docker/Rust/.NET and actual
Windows browser acceptance still need to be performed locally. No production
environment or dependency catalog was modified during package creation.
