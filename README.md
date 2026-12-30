# QuantDesk M05 FE18–FE24 native workspace foundation

**Development/reference checkpoint — not a full live deployment.**

The user-facing target is ordinary project-directory file generation: create
CSV, Parquet and PNG in a specified working directory, automatically preserve
that tree after verified success, reuse in the next run, and include exact bytes
in the project ZIP. Remove the FE17 manual Copy to project workflow only when
the production contract is complete.

This ZIP includes:
- Additive C# native snapshot model with existing path validation, raw byte
  immutability and server-side identity planning, plus eight xUnit tests.
- Python native ZIP v2 reference, bounded descriptor scanner, immutable
  snapshot and compare-and-swap publication model, and 22 runnable tests.
- The exact repository Unicode case-folding table and full per-phase
  integration contract in `docs/m05/FE18-FE24-native-workspace-integration.md`.

**Verified here:** all 22 Python tests passed, including real pandas CSV,
PyArrow Parquet and Matplotlib PNG generated in a nested working directory,
archived as raw bytes, and reread in another materialized workspace. Tested
case collisions, invalid paths, links/FIFOs, quotas, stale revisions,
idempotency and concurrent publication.

**Not verified/implemented here:** live .NET/Rust/Docker/PostgreSQL/frontend
integration, C# compilation, database v2 migration, trusted worker transfer,
production settlement and publication, normal Explorer refresh/download and
project ZIP endpoints. Do not deploy this ZIP as if those were implemented.
It contains no replacement of the currently working FE17 deployment.

The production integration instructions give the exact existing boundary
files and acceptance gates. The reference test can be run without installing
anything in the deployed worker. Reviewed libraries are required in the test
environment. See the integration document for commands and limitations.
