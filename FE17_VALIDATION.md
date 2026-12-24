# Validation record — FE15B and bounded FE17

## Passed in the assembled local source/test workspace

- Frontend regression: **60 files, 1,953 tests passed** (Vitest 5.1.1).
- TypeScript check and Vite production build passed. Vite emitted its bundle
  size advisory for large chunks, including the Monaco editor bundle.
- Python generated-file collector: 6 tests passed (exact bytes, nested paths,
  symlinks/hardlinks/special files, size/count ceilings, absent directory and
  existing embedded command-size ceiling).
- FE15B environment-tool unit tests: 4 passed.
- Existing two-stage script bootstrap acceptance: 8 passed on Linux using a
  temporary test copy adjusted to the local Python executable; this was not
  a container acceptance test.
- Synthetic project generation/reuse: CSV, Parquet and actual Matplotlib PNG
  generated; CSV and Parquet round trip passed, including the project-relative
  CSV and Python module imports, and the explicit Parquet sidecar helper.
  Reuse read 10 rows and 6 columns.

## Verification still required on your machine

The repository snapshot and earlier overlays are not a live copy of your
Windows branch. The local frontend test harness includes a QEC schema build
adapter; it is not a replacement Vite configuration and is not in this
package. Cargo, .NET and Docker pilot integration were not run here.
The new PyArrow wheel has not been acquired, reviewed, prepared or activated
against your actual dependency catalog. Version/size compatibility must pass
the existing gates before activation. Test authenticated history, imports,
downloads, saved revisions, observation, cancellation and recovery in your
running pilot. Do not treat the bounded stdout export as trusted artifact
evidence or full native artifact storage.

No live branch, database, worker, or approved package catalog was modified.
