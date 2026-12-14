# QuantDesk M05 — Phase D implementation candidate

Baseline: the supplied `src.zip`, E6 remaining patch, E65A OOM patch and E7 patch, applied in that order. Extract the changed-files ZIP into `services/strategy-runner`. No Cargo dependency or runtime-image change is required by this candidate. It assumes the existing pinned Python 3.12 core image includes pip and that the Docker engine supports the already validated local execution policy.

## Scope and design

- D1: strict canonical resolved locks and trusted host receipts; the Python administrator parses request requirements using pip's packaged PEP 508/440 parser. The Rust layer accepts only trusted resolved data, not raw package requests. Environment identity is SHA-256 of the canonical lock bytes; the separately verified tree manifest has its own digest.
- D2: an externally reviewed, hash-pinned wheel catalog, offline resolution from compatible approved wheels, closure validation, revocation checks on preparation/reuse. No URLs, VCS, local arbitrary paths, sdists, build scripts, request extras/markers or arbitrary equality. Active transitive URL/extra requirements are rejected. Package catalog status is administrator authority, not user input.
- D3: bounded offline helper using the exact core image, staging tmpfs, hash-only install, independent read-only metadata/tree verification and optional administrator-selected smoke imports in a separate nonroot container. Publication follows verification. Failed/uncertain preparation retains resources. Maximum 64 resolved distributions, 512 MiB logical installed files, 24,000 entries, 8 MiB manifest. No package is installed during Run.
- D4: content-addressed Docker local volumes, explicit trusted host receipts, global bounded local administrator lock, atomic receipt publication, verified reuse, conservative slot budget, preparation-failure retention and explicit inactive eviction/reconstruction. The wheelhouse itself is the administrator-controlled artifact cache. No automatic LRU, exact physical filesystem quota, remote wheel downloader, or durable multi-worker lock is implemented. Cache directories/receipts are reconstructible local state, not PostgreSQL's authoritative project state.
- D5: optional exact read-only `/environment` mount, dependency ownership labels, matching runtime/engine/architecture, independent volume and container inspection, and stdlib-only tree verification before the startup gate installs its release handler. The original core-only gate and filesystem plan are unchanged. Native package code loads only after the verified release; the released interpreter receives a fixed PYTHONPATH and conservative native-thread defaults. Startup hooks, bytecode, links and special files are prohibited by the initial wheel policy.
- D6: the trusted `DependencyBinding` is attached to `ApprovedEnvironment` and participates in exact immutable specification comparisons. Existing E6/E7 termination, quiescence, output and source disposal are reused. Local results now retain environment digest and runtime image ID. A Docker container (created, running or stopped) pins the shared volume until verified removal. Admin eviction must be performed with admissions suspended; durable pre-allocation reservations, revocation fencing, job scheduling, and distributed ownership belong to Phase 8. Never consider Docker reference checks alone a substitute for an admission/lease authority.
- D7: synthetic-wheel resolver/cache/eviction tests, native shared environment and mismatched-manifest tests, optional real NumPy/Pandas/SciPy portfolio test, and E6/E7 consolidated regression. This is a candidate implementation, not a claim that the 25 proposed tasks have all passed native validation. A real production catalog and a separate security review are required.

## Trusted administration

Run from the repository root, in a trusted local administrator environment with Python 3.10+ and the Docker CLI. The Docker socket and administration tools must never be exposed to researcher code. Use a single canonical state directory per engine, restricted to the trusted administrator, and a read-only reviewed wheelhouse. On Windows, the wheelhouse and cache state paths must be accessible to Docker Desktop. Do not put credentials or private project data in either mount.

Example request `request.json` (versions are examples, not approvals):

```json
{"requirements":["numpy>=2,<3","pandas>=2,<3","scipy>=1,<2"],"smokeImports":["numpy","pandas","scipy"]}
```

Catalog shape:

```json
{"schema":1,"wheels":[{"filename":"example-1.0-py3-none-any.whl","sha256":"sha256:<64 lowercase hex characters>","status":"approved"}]}
```

Acquire prebuilt wheels for the exact target Python/ABI/architecture separately. `catalog_candidates.py` inventories local wheel hashes and marks every candidate **revoked** until a trusted reviewer approves the exact upstream artifact, version, hash, license, compatibility and security status. The tool does not independently verify upstream provenance. Do not automatically approve downloaded bytes. Populate the complete direct/transitive wheel closure. No real third-party wheels or approved production catalog are bundled.

```powershell
py -3 services/strategy-runner/tools/dependencies/catalog_candidates.py C:\QuantDesk\wheelhouse C:\QuantDesk\catalog.json
```

After approval:

```powershell
py -3 services/strategy-runner/tools/dependencies/cache_admin.py --docker-host npipe:////./pipe/dockerDesktopLinuxEngine --state-dir "$env:LOCALAPPDATA\QuantDesk\dependency-cache" prepare --wheelhouse C:\QuantDesk\wheelhouse --catalog C:\QuantDesk\catalog.json --request C:\QuantDesk\request.json
```

The JSON response contains `lockPath`, `receiptPath`, `volume`, `digest`, and `PREPARED` or `HIT`. To reuse the exact resolved lock without re-resolving, pass `--lock <lockPath>`. The local worker must get the current authorization for that lock/receipt from trusted infrastructure; an old receipt alone does not establish current entitlement or revocation status. Construct `DependencyBinding::from_trusted_receipt(lock_bytes, receipt_bytes)`, set the approved logical environment digest to its `digest()`, and use `ApprovedEnvironment::with_dependencies(binding)`. Pass the resulting approved environment through the existing source and execution handoff. No frontend/public QEC schema changes are included.

Explicit eviction is available only after suspending admissions and verifying owner absence:

```powershell
py -3 services/strategy-runner/tools/dependencies/cache_admin.py --docker-host npipe:////./pipe/dockerDesktopLinuxEngine --state-dir "$env:LOCALAPPDATA\QuantDesk\dependency-cache" evict --digest sha256:<exact-lock-digest> --admissions-suspended
```

This verifies lock identity, volume labels/driver and consumer absence, uses ordinary exact `docker volume rm`, independently checks absence and retains the lock. A failed preparation may be cleaned through the same explicitly authorized path after all helper consumers have stopped. If the administrator dies, `.admin-lock` is intentionally retained; inspect its owner and relevant Docker helpers, and only remove the exact stale lock after independent proof of absence. Never prune or force-remove resources. External host mutation or eviction while admissions are enabled is outside the approved operating model.

## Validation

First run the established `cargo fmt`, Windows tests and Clippy, Linux test image build, and administrative acceptance image build. Then:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\services\strategy-runner\tests\d_native_acceptance.ps1" -Checkpoint D7D
```

This uses synthetic wheel fixtures generated locally, tests cache reuse, version identities, consumer protection, reconstruction, denied artifacts, dependency-aware execution, mismatched manifest recovery and the previous E6/E7 regression. It intentionally emits `M05_D7D_REAL_NUMERICAL_PENDING` without approved real wheels. The final fixture marker is `M05_D7D_FIXTURE_AND_REGRESSION_OK`.

For the full numerical path, add approved wheelhouse arguments:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\services\strategy-runner\tests\d_native_acceptance.ps1" -Checkpoint D7D -Wheelhouse C:\QuantDesk\wheelhouse -Catalog C:\QuantDesk\catalog.json -Request C:\QuantDesk\request.json
```

The additional marker is `M05_D7D_NUMERICAL_ACCEPTANCE_OK`. D7A/B/C select smaller groups. The administrative acceptance harness deliberately retains the main fixture cache and real environment cache for subsequent reuse, and evicts only the verified alternate fixture or explicitly selected test volume. The random fixture directory is retained for diagnostic reproducibility. Run only on the trusted development host, with no production admissions.

## Validation performed before packaging

Python syntax and embedded gate byte size checked. A local pure-Python synthetic fixture successfully resolved a transitive dependency using real pip, installed it offline, generated the sealed manifest and verified its exact contents. Local Python was 3.13, with the test-only runtime metadata adapted to simulate the pinned 3.12 identity; that is not validation of the target Python 3.12 image. Rust compiler, Clippy, PowerShell and native Docker acceptance were unavailable in the authoring environment and must be run on the development machine. Full-tree hashing at every gate release is deliberate fail-closed behavior; verify startup cost with real wheels within the existing gate/deadline budgets. The use of pip's bundled packaging parser must be validated against the pinned runtime. No claim of production security certification is made.
