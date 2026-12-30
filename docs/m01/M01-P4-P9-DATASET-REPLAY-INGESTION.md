# M01 P4–P9 — combined pilot implementation

> Historical P4–P9 checkpoint. The later P6A–P6F overlay adds an opt-in native implementation; see M01-P6A-F-SDK-GRAPHQL-NATIVE.md. Native acceptance remains pending.
**Baseline:** the validated P2/P3 reference catalog source ZIP plus the Xetra preamble and Eurex pretrade correction patches. Apply only the new integration patch to that baseline. Do not overwrite newer local work with the full source snapshot. No PR/merge required.

## Scope and acceptance status

| Phase | Included in this checkpoint | Boundary |
| --- | --- | --- |
| P4 | Owner-scoped immutable market datasets, reproducible manifests, CSV, JSONL, SHA-256, PostgreSQL persistence, verified archive-only inputs, quotas | One instrument and a bounded range of completed UTC days per dataset; split a range when byte/row limits are exceeded. |
| P5 | Deterministic paged trade replay, timestamps, zero-based sequence, elapsed 100-ns ticks; UTC trade-only OHLCV; visual page playback | No order book, quotes, fill simulation, synthetic trades or synchronized multi-asset exchange matching. |
| P6 | Real M03 attachment authorization resolver, exact CSV version attachment, owner/project/attachment guarded download, offline Python bundle verification consumer | **Native M05 dataset execution binding remains deliberately disabled.** Not a completed native data mount implementation. |
| P7 | Opt-in persistent scheduled acquisition, operator allowlist, DB claim lease/fence, bounded worker polling, previous day and optional current UTC day, outcome tracking | No tick-stream subscription; no assumption free providers are realtime; no server-side historical catch-up beyond yesterday. Manual backfill remains P1. |
| P8 | Market Data navigation and dedicated React page: instrument/option discovery, inventory, coverage, acquire SHA verification, backfill, datasets, replay, OHLCV, project attachments, schedule controls and diagnostics | Authenticated internal pilot only, no frontend token storage. |
| P9 | Limits, process diagnostics/metric, PostgreSQL tests, unit tests, frontend transport tests, Python verification tests and pilot acceptance procedure | Not a load-tested, multi-replica-production or licensing-certified release. |

### P6 boundary: why native M05 mounting is NOT silently enabled
M05 coordinator rejects non-empty `datasets`; `ResearchExecutionService` persists zero datasets/capabilities; worker assignment constructs a sandbox with zero dataset limits; the Rust sandbox and mount inspector reject unknown mounts. An attachment is a reference, not authority to mount bytes. Preserve all these checks in this patch.

A safe native dataset mount requires a new worker capability/policy version (not changing the meaning of mvp-002/mvp-003), an immutable per-execution authorization and byte-hash manifest resolved at admission, worker-only authenticated retrieval scoped to the claimed attempt/fence/lease, bounded trusted preparation and a confined read-only mount with exact Docker inspect evidence, teardown/recovery on cancellation and crash, result provenance, and native host fault tests. Do not change the worker to accept arbitrary URLs, absolute paths, player tokens, or dataset fields supplied directly by a script. This is remaining P6B work; do not mark P6 native execution acceptance green just because attachment or offline verification passes. The separate CSV/ZIP download plus offline command below is functional, not an automatic Rust worker mount.

## Architecture and contracts

P1 acquisition (provider fallback) -> verified per-day ZIP/index -> P4 builder (cache-only) -> immutable PostgreSQL `market_data.dataset_version` -> P5 replay or P6 authorized attachment/read -> P8 UI. P7 schedules are separate; a PostgreSQL lease claims one watch per poll and delegates acquisition to the existing reader with its quotas and fallback. P9 bounded operation slots and counters expose process-local diagnostics.

Dataset id: `md-{lowercase venue}-{lowercase ISIN}`. Version: SHA-256 of deterministic, version-1 manifest (typed canonical serialization by .NET). The owner is always resolved from authenticated claims; not a user-controlled body field. Version incorporates date scope, completeness policy, exact per-day ZIP/trade SHA, provider and attribution, calendar evidence, acquired timestamp, exclusion counts, both representation SHA/lengths, and trade count. The creation time is metadata outside the version digest. No latest-version substitution, no automatic provider request during dataset construction. Persist exact bytes; old versions remain readable after archive pointer changes. PostgreSQL is the durable dataset authority, not local browser cache. Owner quota and advisory lock serialize insertion; repeat same version returns its existing descriptor. The current pilot deliberately has no dataset deletion or garbage collection UI; reaching quota needs an explicit retention plan, not destructive SQL.

P4 rejects future/current UTC day, partial or missing open/unknown days by default. Explicit opt-ins produce `GapsOrPartial` provenance. Known closed days lacking archives are recorded as `CalendarClosedNoArchive` (calendar advisory, not proof of zero trades). Indexed archives with unreadable bytes or a changed observed hash fail closed. An all-empty dataset is rejected. A Snapshot is provider data, not independently verified complete exchange history. No split/dividend adjustment; current catalog metadata is not treated as point-in-time historical fundamentals. Currency is preserved; no FX conversion. UTC dates, prices and quantities use .NET decimals. Source event time and observed time are retained separately. Original canonical 100-ns timestamp resolution is preserved; never fabricate ticks. CSV contains literal identifiers/strings from providers; treat it as data, not as formulas in a spreadsheet. Use the offline verifier/Python CSV reader rather than executing imported cell formulas.

Scope/limits: default 31 calendar dates, 250,000 trades, 32 MiB **per representation**, 50 versions and 256 MiB stored per owner; a 260,439-trade SAP month may need multiple dataset versions covering adjacent intervals. The P1 month archives are unchanged. Each payload is loaded into bounded process memory; increasing limits needs concurrent load tests and capacity review. JSONL carries all canonical trade fields; stable CSV columns are listed in the builder. CSV only is attachable through existing M03 formats (Parquet remains unavailable). Bundle has exactly descriptor.json, trades.csv and events.jsonl; ZIP SHA header covers exact bundle bytes; manifest hashes cover exact representations.

Replay cursor is numeric offset on an immutable version; no current-pointer reads and no deduplication across different trading dates. Tie-break on execution venue and source trade ID. Bars are based on actual trades, group by UTC interval/currency, preserve exact OHLC order and raw quantity (volume), reject >1000 populated bars rather than silently truncating. Visual playback compresses idle gaps and plays 100 records per page; simulation clock/strategy/order execution is not provided.

### API (all under /api/market/datasets)
- GET / — owner list, offset/limit
- POST / — CSRF + strict JSON `{venue,isin,from,to,allowPartial,allowMissing}`
- GET /{id}/{version} — immutable manifest descriptor
- GET /{id}/{version}/csv — CSV bytes + X-QD-Dataset-Sha256
- GET /{id}/{version}/bundle — ZIP + X-QD-Dataset-Sha256
- GET /{id}/{version}/replay?offset=0&limit=100
- GET /{id}/{version}/bars?seconds=300&limit=1000
- GET /projects/{projectId}/attachments/{attachmentId}/csv — checks M03 owner/project plus dataset owner/current rights
- GET /schedules — own watches / operator status
- POST /schedules — CSRF + authorized ingestion operator, strict JSON `{venue,isin,includeToday}`
- DELETE /schedules/{id} — CSRF, owned schedule only; stops future claims (already claimed work may finish)
- GET /diagnostics — process-local counters/limits, no credentials or storage paths

Project attachment uses existing POST /api/research/projects/{projectId}/dataset-attachments with datasetId, datasetVersion, alias, format=csv. There is no new execution capability. No provider token is exposed to web, Python or worker. Rights gates: original MarketData and MarketCatalog flags/allowlist plus MarketDatasets Enabled/DatasetRightsConfirmed; current Deutsche Börse rights are checked for datasets with direct source. Separate IngestionOwnerIds + IngestionEnabled for automatic calls. Global feature flags default false. No background tasks when disabled.

## Install (Windows native project, no PR)

Stop the API. Unzip downloaded package; use Git patch against the existing feature/m01-reference-catalog (or your actual branch containing P1-P3):
```powershell
$zip = "$HOME\Downloads\QuantDesk-M01-P4-P9-Combined.zip"
$dest = "$HOME\Downloads\QuantDesk-M01-P4-P9-Combined"
Expand-Archive $zip -DestinationPath $dest -Force
$patch = "$dest\QuantDesk-M01-P4-P9\QuantDesk-M01-P4-P9-Integration.patch"
git status --short
git apply --check $patch
if ($LASTEXITCODE -eq 0) { git apply $patch; git diff --check }
```
If check fails, stop and inspect conflicts; don't use reset --hard, wholesale ZIP copy, or whitespace forcing. This patch does not include P1-P3 changes again. It expects the two latest followups as already validated.

## Integrated acceptance — perform when ready (not now)
No migrations, tests or live requests were run against your Windows machine by this authoring process. The full .NET and Node dependency toolchains are absent in the authoring environment. Python offline verifier tests were run. All tests below are pending locally.

1. Build: `dotnet build apps/api/QuantDesk.sln`.
2. Local focused tests: `dotnet test apps/api/tests/QuantDesk.UnitTests --no-build --filter "FullyQualifiedName~MarketDatasetPhase49|FullyQualifiedName~MarketCatalogPhase23|FullyQualifiedName~MarketDataPhase1"`.
3. SQL **isolated integration DB**: identify the disposable container mapped to 55433 via `docker ps` and `docker port <name> 5432/tcp`. It must NOT be quantdesk-postgres-1 (pilot port 5433) even though both database names are quantdesk_m03_test. Ensure P1/P3 SQL migrations present in the disposable database. Then pipe 003 to that container, with ON_ERROR_STOP:
```powershell
$testContainer = Read-Host "Disposable integration-test PostgreSQL container name (55433)"
if ($testContainer -eq "quantdesk-postgres-1" -or (docker port $testContainer 5432/tcp) -notmatch ":55433") { throw "Not isolated test PostgreSQL" }
Get-Content infra/postgres/market-data/003_datasets_replay_ingestion.sql -Raw |
    docker exec -i $testContainer psql -U qd_app -d quantdesk_m03_test -v ON_ERROR_STOP=1
if ($LASTEXITCODE -ne 0) { throw "Dataset migration failed" }
```
Keep QD_M03_TEST_CONNECTION_STRING pointing to 55433; verify its host/port/database without printing password. Test factory uses DB name guard but name alone is insufficient: your pilot has same name. Other module integration DB settings also need to be isolated. Disable ingestion and dataset flags for full regression; tests configure explicit local overrides.
4. Run focused integration: `dotnet test apps/api/tests/QuantDesk.IntegrationTests --no-build --filter "FullyQualifiedName~MarketDatasetPhase49|FullyQualifiedName~MarketCatalogPhase23|FullyQualifiedName~MarketDataArchiveResponseHttpTests"`. Then complete unit, architecture and integration suites on isolated test DB.
5. Frontend: `Push-Location apps/web; npm ci; npm run build; npm test; Pop-Location`. No new dependencies. Python: `Push-Location tools/market-data; python -m unittest test_verified_dataset.py; Pop-Location`.
6. After green tests: back up the pilot DB. Apply the same new additive SQL to the correct pilot database only (previously quantdesk_m03_test on quantdesk-postgres-1:5433).
```powershell
Get-Content infra/postgres/market-data/003_datasets_replay_ingestion.sql -Raw |
    docker exec -i quantdesk-postgres-1 psql -U qd_app -d quantdesk_m03_test -v ON_ERROR_STOP=1
```
Do not rename or restore databases. No schema change to EF; no deletion or rewrite of old P1 ZIPs. Backups need include both existing disk archive root and PostgreSQL.
7. Restart API in same configured PowerShell session using existing P1/P2 rights + connection settings. Only after confirming your market data terms permit persisted derived datasets and authorized downloads:
```powershell
$env:MarketCatalog__Enabled = "true"
$env:MarketCatalog__ReferenceRightsConfirmed = "true"
$env:MarketCatalog__ImportsEnabled = "false"
$env:MarketDatasets__Enabled = "true"
$env:MarketDatasets__DatasetRightsConfirmed = "true"
$env:MarketDatasets__IngestionEnabled = "false"
dotnet run --project apps/api/src/QuantDesk.Api --no-build
```
Normal provider order restored: do not pass the P1 direct-only blank Sparcero CLI override. Preserve secrets outside Git. The API refuses to start if dataset prerequisites not satisfied.
8. Browser: open Market Data. Select XETR SAP and inspect the previous P1 months. Select XEUR DE000F4EV1X9 2026-12-28; create dataset, verify 5 trades and 7 pretrade exclusions. Paste `tools/market-data/p49-pilot-acceptance.js` into authenticated console to test repeat version, ZIP/CSV SHA, replay page ordering and bar counts; downloads bundle after verification. If provider archive changed since pilot, investigate instead of silently changing expected count. Test XETR one-day and closed-range, missing/partial policy, owner isolation and unauthorized requests. Do not send live data to external services.
9. Offline verify using exact output hashes:
```powershell
python tools/market-data/verified_dataset.py "$HOME\Downloads\QuantDesk-P49-Eurex-Pilot.zip" --version <version> --csv-sha256 <csv-sha> --bundle-sha256 <zip-sha>
```
10. P6 attachment: select supplied dataset and own Research Studio project, attach with alias, verify M03 list and guarded CSV endpoint; test another owner and format/version mismatch. Native execution submission with datasets must still be rejected. Do NOT claim native Rust dataset mount acceptance.
11. P7 after rights/quotas approval, opt in one operator:
```powershell
$env:MarketDatasets__IngestionEnabled = "true"
$env:MarketDatasets__IngestionOwnerIds__0 = $env:MarketData__AllowedOwnerIds__0
```
Restart. Schedule a single instrument while API is idle. Observe one claim per poll, acquisition outcome and effective interval (900s). Existing P1 quota/cooldown applies. Previous UTC date is targeted; optional current UTC day remains partial/in-progress until provider reports a snapshot. Closed calendar causes skip; unknown calendar attempts provider. Remove schedule then disable ingestion and restart. Test claim exclusivity, restart after lease (ten minutes; job timeout four minutes), provider outage, disabled rights and user suspension, no secret logging. Already running claims can complete after removal; the DELETE prevents future claims. Do not enable multiple API replicas for P1 acquisitions without replacing existing in-process single-flight with distributed coordination.
12. P9 performance acceptance: measure peak API+PostgreSQL RAM/disk for max permitted payload at four concurrent operations, cancellation, timeout, throttled provider and repeated create/read/replay, slow downloads/proxy limits, UTF-8/malformed source rejection, process restart, DB recovery, payload hash corruption. Confirm no growth on idempotent repeat and no overwrite of historical versions. Document environment and actual numbers before increasing limits. Native worker acceptance (P6B), production retention/backups, license confirmation, throughput and multi-replica coordination remain release blockers.

Report regression totals and pilot outputs together. No PR until the user decides after the complete implementation and all acceptance gates.
