# QuantDesk M05 — Native archive and project file integration

## Overlay baseline and status

Built against the uploaded working-copy source bundle, branch
`feature/m05-research-execution-frontend`, base commit
`26c929f08afb18120b620c90db580f36c41d0f3f`. The bundle is an overlay of complete
changed/new files, not a clean checkout, and does not replace the user's existing
unrelated work. Back up the local working copy before extracting it.

| Phase | Implementation in this overlay |
| --- | --- |
| FE18 | Live byte-aware source/archive model, SQL constraint migration, authenticated workspace JSON transport, Rust reader, shared fixture. Local .NET/Rust acceptance required. |
| FE19 | Not implemented: bounded writable isolated per-attempt filesystem and trusted quiescent collector. |
| FE20 | Not implemented: fenced durable upload/atomic publication with terminal settlement. |
| FE21 | Partial: nested file and project-root Python imports. Entry-specific working-directory configuration remains open. |
| FE22 | Native uploads, actual filenames, native downloads, safe PNG preview, revision/history handling, and historical generated-file import preserving relative paths. |
| FE23 | Authenticated project ZIP import/export of committed source revisions with original paths/bytes. |
| FE24 | Partial: historical exports no longer require sidecar conversion for copied native binary files; legacy Run outputs retained until trusted automatic publication is ready. |

This deliberately does NOT allow scripts to write into the immutable shared source
cache. It does not promote stdout file frames into authoritative filesystem
evidence, auto-save run outputs, or change cancellation/lease semantics. Existing
sidecars are not silently converted. Use new native imports instead.

## Native archive format

- Version 1.0 continues to be written for text-only workspaces; no existing
  revisions are rewritten.
- Version 2.0 is selected only for a workspace containing binary nodes.
  Its manifest uses the existing stable ID/parent/name structure plus kind
  `binary`. The raw file bytes are stored in `source/<project-relative-path>`.
  The archive SHA-256, ZIP CRC, exact inventory, entry sizes, Unicode/path
  rules and v1 structural constraints continue to apply. This is intentionally
  different from the prototype v2 manifest with per-file byte SHA fields.
- HTTP uses canonical base64 for binary content only; browser and server enforce
  decoded byte limits, and the actual archive contains native bytes.
- The Rust reader checks metadata and manifest version correspondence and
  rejects binary files as runnable Python entry points.
- Existing caps are unchanged: 511 nodes, 2 MiB per file, 32 MiB expanded
  archive including manifest, 8 MiB compressed archive and 100:1 ratio.
- ZIP import accepts a deliberately restricted regular-file/directory ZIP
  subset. ZIP64, encryption, comments, extra fields, data descriptors, symlinks
  and other special files are rejected. A valid archive made by another ZIP tool
  may therefore be rejected. Export downloads only a saved server revision.
- For a CSV download from Explorer, the original bytes are intended for Python
  use. Treat externally sourced spreadsheet content as untrusted before opening
  in spreadsheet software. Historical safe-CSV export remains available.

## Validation performed here

- TypeScript no-emit: passed.
- Frontend Vitest: 61 files / 1,975 tests passed, using a temporary equivalent
  schema-validator test config because esbuild is not installed in this
  workspace. The production Vite config is unchanged; run the actual test
  and build commands on Windows.
- 22 existing native workspace reference tests passed (reference only).
- Three Linux Python gate tests passed with the local interpreter substituted
  in the test harness: nested project-root imports, nested Unicode sibling
  imports, multiprocessing main identity. This is not container acceptance.
- Added C# unit tests and Rust fixture compatibility tests. Not executed here:
  .NET, Cargo/Rust and Docker are not installed.
- ZIP fixture contains real Parquet bytes, and its digest and inventory were
  verified locally. Docker test stage includes the v2 shared fixture.

## Local verification (PowerShell; before migration, deployment or commit)

From repository root. Run against your normal isolated test configuration.
Do not proceed on a failing step.

```powershell
cd C:\QuantDesk-Trading-Simulation
git status --short
git diff --check

dotnet test apps/api/tests/QuantDesk.UnitTests --filter FullyQualifiedName~ResearchNativeArchiveTests
if ($LASTEXITCODE -ne 0) { throw "Native archive tests failed" }

dotnet test apps/api/QuantDesk.sln
if ($LASTEXITCODE -ne 0) { throw "API regression failed" }

$Modules = ".\apps\api\src\QuantDesk.Modules"
$Api = ".\apps\api\src\QuantDesk.Api"
dotnet ef migrations has-pending-model-changes --project $Modules --startup-project $Api --context QuantDeskDbContext
if ($LASTEXITCODE -ne 0) { throw "Migration model mismatch" }

Push-Location apps/web
try {
    npm ci
    if ($LASTEXITCODE -ne 0) { throw "npm ci failed" }
    npm test
    if ($LASTEXITCODE -ne 0) { throw "Frontend regression failed" }
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "Frontend build failed" }
} finally { Pop-Location }

docker build --target test -f infra/docker/strategy-runner.Dockerfile -t quantdesk-strategy-runner:m05-fe18-native-test .
if ($LASTEXITCODE -ne 0) { throw "Linux worker regression failed" }

docker run --rm quantdesk-strategy-runner:m05-fe18-native-test cargo test --locked --offline --test native_source_archive_compatibility
if ($LASTEXITCODE -ne 0) { throw "Native archive interoperability failed" }
```

The Docker build includes full cargo tests and Clippy. Run the complete
project-specific worker and API integration acceptance as usual.

## Pilot deployment ordering (only after the regression gate is green)

1. Ensure no active/unreleased attempts and no pending executions. Run
   `i5_host_audit.py` while the current worker and API are healthy. Stop the
   idle worker and the pilot API. Preserve the existing worker image by tag.
   Back up the pilot database following your existing procedure.
2. Build the acceptance image from the new test image (do NOT redeploy the old
   FE11R5 image). Build command:

   ```powershell
   $CliImage = (docker image inspect docker:cli --format '{{index .RepoDigests 0}}').Trim()
   docker build `
     --build-arg "CLI_IMAGE=$CliImage" `
     --build-arg "TEST_IMAGE=quantdesk-strategy-runner:m05-fe18-native-test" `
     -f infra/docker/strategy-runner-acceptance.Dockerfile `
     -t quantdesk-strategy-runner:m05-perf-acceptance .
   if ($LASTEXITCODE -ne 0) { throw "Acceptance image failed" }
   ```

3. Confirm that `QD_M03_TEST_CONNECTION_STRING` targets ONLY the intended
   pilot test database; do not print credentials. Review the migration script,
   then apply the migration with your established test DB command:

   ```powershell
   if (-not $env:QD_M03_TEST_CONNECTION_STRING) { throw "Pilot test DB connection is missing" }
   dotnet ef database update --project $Modules --startup-project $Api --context QuantDeskDbContext --connection $env:QD_M03_TEST_CONNECTION_STRING
   if ($LASTEXITCODE -ne 0) { throw "Database migration failed" }
   ```

4. Build the API with `dotnet build $Api`. Deploy the new worker through
   `py -3 services/strategy-runner/tools/acceptance/perf_deploy.py --confirm-exclusive-offline-pilot`
   with both API and old worker offline. Preserve state; do not remove the journal.
   Only then start with the normal pilot startup script and its correct scope
   (`-Mode All -AllProjects` for all-project pilot).
5. Start the new web build/development server. Only now create v2 revisions.
   Never run an old v1-only worker against a new native revision; downgrade is
   not supported once v2 rows exist without an explicit migration/restore plan.

## Live acceptance checklist

1. Existing text-only project still saves and runs successfully.
2. Upload an actual small CSV and Parquet into a selected `data` folder.
   Verify names (no .qdb64), open binary preview, download, compare SHA-256
   to originals, reload project and verify persistence.
3. Add `models/read_data.py`, then run:

   ```python
   import pandas as pd
   from pathlib import Path

   root = Path(__file__).resolve().parents[1]
   print(pd.read_csv(root / "data/prices.csv").head())
   print(pd.read_parquet(root / "data/prices.parquet").head())
   print("FE18_NATIVE_REUSE_OK")
   ```

4. Save, export project ZIP from Explorer, inspect archive paths and bytes.
   Import into an empty test project, save and repeat step 3. Include nested
   directories and empty folders. Attempt a collision: no overwrite.
5. Run a nested module import and test after refresh and cancellation. Audit
   with `i5_host_audit.py`. Check no active attempts, no unexpected resources.
6. Legacy generated files from a successful FE17 run can be explicitly copied
   at their original relative path (not flat). This is still manual, not an
   automatic output publication test.

## Required next integration

FE19/20 must introduce a bounded attempt-scoped writable copy and transfer
only a trusted, quiescent filesystem manifest/content after verified stop,
with staging, fenced idempotency, revision CAS, cancellation and reconciliation.
Do not use browser-side stdout decoding as an authority or silently merge
concurrent edits. FE21 must bind an explicit portable working directory to
the immutable execution specification and gate; FE24 may then remove the
legacy Run outputs workflow for new runs. Keep the historical reader.


**Follow-up:** FE19/FE20/FE21/FE24 implementation and pilot acceptance are now described in [the native live publication checkpoint](FE19-FE24-native-live-publication.md). The phase status table above records the FE18 baseline, not the newer checkpoint.
