# M01 P6A–P6F: SDK, registered GraphQL gateway and native research data
Checkpoint: December 29, 2026. Development pilot. Native acceptance pending.

## Scope and dependency on the previous checkpoint

Apply this overlay **after** the M01 P1–P3 corrections and the P4–P9 combined package.
P6A was already implemented as part of P4–P9 and is included in the full source
snapshot; the integration patch adds the remaining changes without reapplying P6A.
The SQL migrations 001/002/003 and existing Research Studio migrations are still
required. No new table or destructive migration is introduced here.

| Step | Included implementation |
|---|---|
| P6A | Existing exact version catalog, owner authorization, immutable PostgreSQL CSV/JSONL and project attachments |
| P6B | Installable Python SDK for verified downloads, offline records/DataFrame, OHLCV and connected option discovery |
| P6C | Authenticated registered-operation GraphQL endpoint over existing services |
| P6D | Exact instrument resolution, calendar-aware missing-data acquisition and verified dataset preparation |
| P6E | Opt-in QEC native dataset selection, worker preparation and read-only /datasets mount |
| P6F | Research Studio per-run selection, automatic pre-run preparation, immutable provenance and failure handling |

Preserve original daily ZIP cache and Sparcero/Deutsche Börse provider fallback.
Only existing P1 reader invokes providers. Current-day/in-progress data is not a
strict completed-day dataset. Unknown closed sessions and provider gaps must
not be fabricated as empty successful days. `allowPartial` and `allowMissing`
are explicit connected-mode opt-ins; the automatic Research Studio plan requires
neither. Snapshot means provider snapshot, not independently proven complete tape.

## Applying the patch

From the Windows repository root, after extracting this ZIP:

```powershell
$patch = "$HOME\Downloads\QuantDesk-M01-P6A-P6F-Combined\QuantDesk-M01-P6A-P6F\QuantDesk-M01-P6A-P6F-Integration.patch"
git apply --check $patch
if ($LASTEXITCODE -eq 0) { git apply $patch }
git diff --check
git status --short
```

Check the path matches your extraction directory. Do not apply the patch twice.
No PR or merge is required. Full source in the archive is a review snapshot,
not a replacement for your local repository. Preserve existing unrelated work.

## Architecture

Trusted caller / React preflight -> registered GraphQL operations -> existing
market catalog and acquisition -> original ZIP + index -> verified builder ->
immutable dataset version and authorized project attachment -> QEC submission
with exact version -> PostgreSQL coordinator -> private worker assignment ->
bounded QDSRC002 trusted provisioning -> same attempt-owned volume:
`attempt-<id>/workspace` and `attempt-<id>/datasets` separately mounted.
The dataset subpath is read-only at /datasets; workspace policy remains native.
The worker verifies hashes and exact volume observation before launch. The
recovery path rebuilds the immutable identity from metadata without dataset
bytes; cleanup uses the existing attempt volume lifecycle. No direct provider
access, arbitrary host paths, player cookies, or secrets reach user Python.
MVP-002/003 and QDSRC001 retain their old behavior.

Policy mvp-004 uses a max of four CSVs and **2 MiB total CSV bytes**. This is a
deliberately bounded pilot respecting the existing private 24 MiB wire budget,
which also contains hex source archives. Large datasets remain downloadable for
trusted external analytics; for native runs split by date and choose smaller
ranges. More efficient artifact transfer/large datasets are future work.
Parquet, live streaming, bulk automatic all-market subscription, arbitrary
GraphQL selection sets/introspection and dynamic in-sandbox acquisition are
not included. All SDK data preparation happens before the untrusted process.
The per-run plan is transient UI state; exact versions are persisted in the
execution specification, while existing persistent attachment references remain
in the project. An alias conflict requires choosing another alias, rather than
silently rebinding a saved version.

## Feature gates

Keep existing QuantDesk database connection and P1/P3/P4–P9 settings, actual
operator identity, approved source rights and secrets. Enable only if rights
cover storage/use of the relevant derived data. The new settings default off:

```powershell
$env:MarketSdk__Enabled = "true"
$env:MarketSdk__AutomaticAcquisitionEnabled = "true"
```

Requires MarketDatasets Enabled/DatasetRightsConfirmed and existing P1/P3
rights and owner allowlist. Automatic acquisition is separate opt-in. Leave
false for cache-only environments. Neither command enables isolated execution.
In a trusted Development runtime with an already working M05 native pilot,
after rebuilding and approving its actual updated worker and source-provisioner
image and SDK-containing immutable Python environment, set:

```powershell
$env:ResearchExecution__AssignmentAcceptance__EnableMarketDatasets = "true"
```

Existing native workspace, observed-run, environment-coordination, recovery and
project dispatch gates remain mandatory. Use the actual M05 configured image IDs,
environment digest, worker token and project scope from your acceptance setup;
do not invent them or reuse a stale approval for a changed image.
Never put tokens into the command history, project source, archive or frontend.
The existing Dockerfile has `source-provisioner` and trusted runner stages;
rebuild them with the M05 procedure, reapprove actual image digests and update
the matching trusted worker configuration. Keep the dataset flag disabled until
those steps have been completed. To turn off new admissions, clear the flag and
restart backend; settle existing executions using established recovery protocol,
not by deleting volumes, changing DB records, or killing the coordinator.

## SDK and gateway

POST /api/market/graphql is authenticated PlayerOnly, requires JSON, CSRF, exact
registered GraphQL query document and operationName, bounded variables and
owner authorization. The four operations use an opaque JSON scalar, with exact
strings in SDK and server. This is a closed operation gateway, **not** a general
GraphQL engine. Schema file: sdk/python/market.graphql.

- MarketSearch: search listings and option contracts.
- MarketCoverage: catalog coverage, calendar and last acquisition.
- MarketDataset: exact owned version descriptor.
- PrepareMarketDataset: validate scope, optional resolve symbol to one ISIN,
  optionally acquire missing/partial eligible days, verify indexed archives,
  store an immutable dataset and return the descriptor.
- GET /api/market/sdk/capabilities?projectId=...: UI feature discovery.
- Existing /api/market/datasets/{id}/{version}/csv: actual CSV transfer with hash.

The SDK package is called quantdesk-strategy-sdk; import quantdesk as qd.
Install packaged wheel outside sandbox or into an offline approved environment
using the existing immutable environment process (do not install at Run time).
Optional pandas for DataFrame; records work with standard library alone.
Connected-client usage, for an external trusted process with an already
authenticated session CookieJar supplied by the operator:

```python
import quantdesk as qd
# cookie_jar must already contain a valid securely obtained QuantDesk session.
client = qd.Client("https://quantdesk.example", cookie_jar)
trades = client.market.trades(
    venue="XETR", symbol="SAP", start="2026-12-15", end="2026-12-15",
    acquire_missing=True, as_records=True)
chain = client.market.options.chain(underlying_isin="DE0007164600")
```

Use loopback HTTP only with allow_loopback_http=True during development.
The connected client has no implicit login, provider key handling or redirect
following. Dates represent completed UTC days; connected range max 31 dates.
Connected `ohlcv` uses existing server bars response; offline `ohlcv` groups
bound records into UTC intervals with Decimal values and currency separated.

In Research Studio select an attached immutable version or declare one exact
ISIN/date range and alias. Press Run; frontend prepares the declared range,
attaches and submits exact dataset versions once preflight succeeds.
An isolated script uses:

```python
import quantdesk as qd
trades = qd.market.trades(alias="sap", as_records=True)
print("records:", len(trades))
print(qd.market.ohlcv(alias="sap", interval="1min"))
```

No networking occurs on import or in OfflineMarket. An absent manifest, unknown
alias or scope, size mismatch or digest mismatch fails rather than acquiring
inside the sandbox. In the approved pandas environment use qd.market.trades
without as_records=True. Metadata-only lookups and option discovery are
connected operations; the offline SDK reads previously declared datasets.

## Acceptance checklist (deferred full campaign)

The package was authored and checked against the extracted P4–P9 snapshot.
The patch is round-trip verified. Python tests run locally; actual .NET/Rust,
React, Postgres and Docker execution acceptance is **not** represented as green.
Before enabling mvp-004, execute the following on your development environment:

```powershell
dotnet build apps/api/QuantDesk.sln
dotnet test apps/api/QuantDesk.sln
Push-Location services/strategy-runner
cargo test --locked
cargo clippy --all-targets --locked -- -D warnings
Pop-Location
Push-Location apps/web
npm ci
npm run build
npm test -- --run
Pop-Location
$env:PYTHONPATH = "$PWD\sdk\python\src"
python -m unittest discover -s sdk/python/tests -v
Remove-Item Env:PYTHONPATH
```

Use the repository's established isolated Postgres test setup (not the live
quantdesk_m03_test pilot) and Linux M05 acceptance environment for mount tests.
If the project script names differ, inspect package.json and run the established
test/build commands. Do not overwrite or drop your existing live DB.

1. Gate tests: anonymous, wrong player, CSRF, disabled flags, unknown operation,
   excessive range, ambiguous symbol, denied provider rights, rate/size bounds.
2. Verify cached SAP day and traded Eurex option: prepare, verify CSV SHA, repeat
   returns exact version, incomplete/unknown coverage does not fabricate data.
3. Verify project owner + exact attachment version, invalid alias, unauthorized
   dataset, duplicate aliases, wrong format, changed source and size limit.
4. Actual native run with the approved SDK: select small dataset version, confirm
   successful load, exact row count, hash and version in result reproducibility.
   Check /datasets contains only declared CSV and manifest, no credentials,
   network disabled. Verify writes, renames and creation at /datasets fail.
5. Inspect Docker expected mount subpath + readonly + nocopy, source identity,
   strict mount count and labels. Negative tests: tampered digest, file, volume,
   runtime image, arbitrary mount, malformed frame and unauthorized claim.
6. Cancel during preparation, during Run, deadline expiry and worker restart.
   Confirm existing M05 fenced recovery, no false success, all attempt resources
   cleaned or explicitly quarantined. Verify old mvp-002/003 runs unchanged.
7. UI: close/reopen selection dialog, cancel preflight, attachment collision,
   no submission on preparation failure, no silent alteration of an immutable
   dataset and no provider credentials in browser storage.
8. Full regression P1–P9 including P7 scheduling, P8 interface, P9 bounds,
   repeat concurrent acquisition, database rows and archive hash verification.
9. Only after passing the isolated acceptance and checking licensing may the
   project consider expansion beyond the pilot. No PR is created here.
