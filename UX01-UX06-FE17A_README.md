# QuantDesk M05 — UX01–UX06, server autosave, FE17A

## Scope

Repository-relative overlay of complete replacement files, based on the latest
available FE10C workbench source plus the delivered FE12–FE14 files.
It assumes FE11R5 worker stability, FE15A environment expansion, and the
existing FE13 library catalog route are installed. No API, Rust, Docker,
QEC schema, Vite configuration, package.json, or package-lock change is included.

| Phase | Implementation |
| --- | --- |
| UX01 | QuantDesk Nocturne identity from existing global app variables; shared Monaco palette for editor, history, comparison and reconciliation; alternate themes retained. |
| UX02 | Research / Analysis view switch; full-height results workspace; preserved editor state; compact toolbar; frame-coalesced pointer resizing. |
| UX03 | Readable console, semantic state, result shortcut, paged evidence, search/wrap/copy/export, bounded long-block rendering with explicit expansion. |
| UX04 | Results overview with actual timing/output/resource data, collapsible technical evidence, automatic preview loading when Results is visible, selectable interactive line charts, paginated data, PNG fit/original size and downloads. |
| UX05 | Library Manager improvements: approved profile/version/lock, declared-only filtering, package declaration markers, create/open requirements.txt, existing copy pin/download lock. Inspection is not package installation. |
| UX06 | Responsive toolbar, narrow layout accommodations, semantic color tokens, native keyboard controls, reduced-motion CSS. |
| Server autosave | Existing preference and delay schedule revision-aware server saves. Dirty edits restart the timer; edits during writes remain dirty and are saved after success. No automatic writes on conflict or unresolved error. Waits when offline or a dialog/restore is open. Existing leave guards and recovery backup remain unchanged. |
| FE17A | Bounded explicit CSV stdout previews with validated UTF-8/base64 and CSV shape, paginated table, spreadsheet-safe CSV and original bytes as text. Not native filesystem artifact collection. |

## Apply on Windows

1. Extract the ZIP outside the Git repository, preserving directories.
2. From the repository root, review git status --short. Do not discard existing uncommitted changes.
3. The JSON manifest identifies all 27 full source files, new files, SHA-256
   hashes, and preimage hashes normalized for line endings. Compare independently
   edited files before overwriting them.
4. Copy the extracted apps/web/src tree into the repository's apps/web/src.
   Adjust the extraction path to your actual path.

    cd C:\QuantDesk-Trading-Simulation
    $Extract = "C:\Users\YOUR_NAME\Downloads\QuantDesk_M05_UX01-UX06_FE17A_full_replacements"
    Copy-Item -Path "$Extract\apps\web\src\*" -Destination ".\apps\web\src" -Recurse -Force
    git diff --check
    cd apps/web
    npm test
    npm run build

Restart the Vite development server if needed. No worker/API rebuild is required
for these source changes. Keep your existing Vite QEC schema generation and
package configuration. The default Graphite preference ID now renders as
QuantDesk Nocturne. If you previously selected High Contrast, Light or Dark,
select QuantDesk Nocturne in Studio settings. Other themes are not silently overwritten.

## Live verification on your local Windows pilot

Start the API and worker using your established FE11R5 AllProjects procedure.
Use a server-backed Research project while authenticated.

1. Identity/layout: choose QuantDesk Nocturne; open a Python file, toggle
   Research/Analysis, drag the sidebar and output divider, switch back. Ensure
   editor tabs and edits survive, and no content is clipped.
2. Autosave: settings → Files & Autosave → enable, set 700 ms. Change a
   Python file without Ctrl+S. Wait for Saved to server · Revision #...
   Reopen the project and verify the source. Create a folder and a file;
   check both persist. Type during an in-flight save and verify final contents.
   Disable autosave and ensure edits remain dirty until manual save. Resolve
   conflicts through the existing reconciliation workflow. Run still requires
   a verified committed revision; wait until saving is complete.
3. Output: run print statements with newlines and stderr. Test Console, stdout,
   stderr, Lifecycle, Raw events, search, wrap, Copy, Download. Test failures
   and cancellation without changing server-authoritative lifecycle.
4. Plots and CSV: create the following files in a new project, preserving the
   included example's hierarchy:

       pipeline.py
       models/
           __init__.py
           portfolio.py
       reporting/
           __init__.py
           previews.py
       requirements.txt

   The requirements file lists reported FE15A-approved NumPy, Pandas and
   Matplotlib versions. Do not install packages from the execution sandbox.
   Save and run pipeline.py. Verify UX06_FE17A_MODULAR_PREVIEWS_OK. Open Results
   and Analysis: three selectable previews should appear automatically:
   Equity comparison, Daily portfolio values (101 data rows), and Matplotlib
   research report. Test point inspection, legend switching, table paging,
   PNG original size, and downloads. Data is synthetic and directory-based
   imports are explicit; no market data or financial recommendation.
5. Library Manager: inspect approved environment, search matplotlib, filter
   declared packages, copy a pin, open requirements.txt.
6. Evidence: inspect an historical run, expand Execution evidence &
   reproducibility, confirm state/result IDs, policy/environment and output
   counters are preserved. Test an empty preview result and invalid frame.

## FE17A contract

Use the existing @@QUANTDESK_PLOT_V1@@ prefix at the start of a stdout line
(with trailing space). Emit JSON with kind "csv", title (up to 100 characters),
and base64 (base64 representation of UTF-8 CSV). CSV must have a nonempty
header, at most 2,000 data rows, at most 32 columns, at most 4,096 characters
per cell and at most 128 KiB decoded. Quoted commas, quotes and multiline cells
are supported. Existing overall plot count, event and stdout bounds apply.
The frontend requires complete ordered stdout and matching terminal identity.
No HTML is interpreted. Spreadsheet-safe export neutralizes formula-like
text; raw original CSV bytes are available separately as a .txt download.

Native filesystem artifacts remain disabled in QEC evidence. Full FE17
(collect files in a dedicated output directory, persist immutable descriptors
and bytes, authorized downloads, retention and quotas) requires a separate
backend/worker contract implementation. This package does not claim that
feature or change sandbox security.

## Verification performed

- Installed baseline project's actual package lock in an isolated copy.
- Reconstructed the test Vite QEC virtual module from repository schemas with
  AJV; the user's existing Vite config is not replaced or included.
- TypeScript compiler and production Vite build succeeded. Vite reports large
  Monaco/workbench chunks, a nonfatal bundle-size warning.
- All 59 Vitest files / 1,933 tests passed on the assembled source.
- Ran the modular Python demo locally and decoded all three previews using the
  frontend parser. This was not a live sandbox run.
- The isolated Chromium visual check could not run because the local Chromium
  executable was missing. Visual interaction and live API/sandbox smoke checks
  remain to be done on your running project.

## Commit after live verification

Stage only intended UX source files (use the manifest to avoid including
unrelated changes).

    git diff --cached --check
    git commit -m "feat(m05-fe): unify research studio identity and improve execution UX"
