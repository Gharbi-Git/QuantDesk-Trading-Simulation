# M01-P2 + M01-P3 — reference data and coverage catalog

**Status:** implementation checkpoint on the known P1 source snapshot (including its provider, streaming, HTTP attribution and zero-quantity followups). P1 live acceptance and the preceding full backend regression were reported green by the user. P2/P3 are NEW and are not yet .NET compiled, PostgreSQL-tested or live-provider verified in this authoring environment. The included Python converter tests were executed successfully. Use the integration patch against your verified branch, not a wholesale replacement of newer user work.

## Scope

- Independent reference listing master in PostgreSQL, searchable by name, ISIN, ticker/mnemonic, product, venue, class, last observed listing status, underlying and expiry. Page size 1–100; stable ordering with exact matches first. No assumption of unique ticker or unique listing per ISIN.
- XETR import of official semicolon-delimited T7 **All tradable instruments** CSV as uploaded bytes. Header-driven mapping; exact source observation date, listing ID, original ISIN, currency, security type and statuses. Multiple listings of the same venue/ISIN can coexist. Unrecognized classifications/statuses are Unknown, not fabricated.
- XEUR exact options/futures contract ingestion from authorized, explicitly mapped operator exports. Product ISIN is not interchangeable with a contract ISIN. Option listing must supply product, exact contract identifier, expiry, strike, and Call/Put. Underlying ISIN and multiplier are stored if known. Product-only metadata cannot create an option contract. Contract selection/chain query, no live option pricing or Greeks yet.
- Explicit venue/day calendar evidence import with source observation date and source reference. No invented exchange holidays or presumed weekends. Venue-wide calendar is advisory, not a product-level calendar or intraday session schedule. Eurex product-specific trading hours/holiday differences are future work.
- Coverage per date, archive inventory summaries, acquisition/refresh recommendations, last recorded P1 acquisition outcome. Existing P1 ZIP indexes remain visible even if the instrument was never imported. Only the P1 archive pointer is catalogued; historical physical versions are not enumerated.
- P1 remains the trade acquisition API. P2/P3 provide discovery and planning, no duplicate acquisition implementation, no unattended automatic downloads, no browser persistence.
- No frontend or Research Studio change, no EF model change, no Rust change. P1's normalized ZIP contract, key (venue, ISIN, UTC day), verified retrieval and provider fallback remain intact. Multiple reference listings may map to the same P1 instrument-day tape, which can contain different execution venues/currencies; this is NOT a listing-specific or currency-specific dataset.
- Not production approved. Different data entitlements, operator audit identities, full vendor event/correction tapes, automated synchronization, licensing enforcement beyond pilot flags, and distributed acquisition leases are future work.

## Sources (reviewed Dec 29, 2026; official documentation)

- Xetra instrument file landing page: https://www.cashmarket.deutsche-boerse.com/cash-en/trading/Tradable-Instruments-Xetra/xetra
- Version 14.0 Cash Markets Instrument Reference Data Guide, section 5.2 (CSV layout): https://www.cashmarket.deutsche-boerse.com/resource/blob/4591780/4a5a7f89c8d8b15538a6dc83e3e7c0c5/data/T7_R.14.0_Cash_Markets_Instrument_Reference_Data_Guide_Version_1.pdf
- Eurex reference API (GraphQL Products/Contracts and published access instructions): https://www.eurex.com/ex-en/data/free-reference-data-api
- Eurex free static files: https://www.eurex.com/ex-en/data/trading-files
- Xetra exchange calendar: https://www.cashmarket.deutsche-boerse.com/cash-en/Trading-calendar-and-trading-hours-22048
- Eurex indicative calendars: https://www.eurex.com/ex-en/trade/trading-calendar/indicative-trading-calendars

Public download/API access does NOT establish storage, redistribution or commercial usage rights for QuantDesk. Confirm your actual reference-data and post-trade entitlements independently. No provider files, credentials, live market datasets, or assumed licenses are included. Xetra file layout is based on documentation; validate actual current file before relying on it. The Eurex GraphQL schema was not introspected live; no invented query fields, shared key or automated unverified contract fetcher are included.

## Apply safely

Use the P2/P3 integration patch supplied alongside this full source snapshot. Start from the locally validated M01-P1 revision, stop the API and check existing changes first.

```powershell
git status --short
git switch feature/m01-market-data  # or the branch containing all accepted P1 followups
git switch -c feature/m01-reference-catalog
$patch = "C:\path\to\QuantDesk-M01-P2-P3-Integration.patch"
git apply --check $patch
if ($LASTEXITCODE -ne 0) { throw "Patch does not match your checkout. Do not overwrite newer work." }
git apply $patch
git diff --check
```

The full source snapshot contains the original Dec 24 uploaded tree, P1 known implementation/followup patches and known M03 test-only concurrency fixes. It cannot include user changes made after the uploaded tree that were not shared; the patch changes only P2/P3 paths and minimal API registration/configuration. The P1 change manifest is historical import provenance, not a current checksum manifest. The outer P2/P3 manifest describes this new patch.

### Migration / isolated acceptance

Reuse the disposable regression PostgreSQL instance established for P1 (if stopped, recreate it with the P1 procedure; keep port 55433 separate from your actual port 5433). The test database names must be `quantdesk_test` and `quantdesk_m03_test`. Apply the existing EF migrations and independent 001 before 002, then verify both. Never run destructive integration tests against the pilot database containing actual projects.

```powershell
$container = "quantdesk-m01-regression"  # the isolated instance ONLY
docker port $container
foreach ($db in @("quantdesk_test", "quantdesk_m03_test")) {
    Get-Content -Raw infra/postgres/market-data/001_trade_day_cache.sql |
        docker exec -i $container psql -X -v ON_ERROR_STOP=1 -U qd_app -d $db
    if ($LASTEXITCODE -ne 0) { throw "P1 schema migration failed" }
    Get-Content -Raw infra/postgres/market-data/002_reference_catalog.sql |
        docker exec -i $container psql -X -v ON_ERROR_STOP=1 -U qd_app -d $db
    if ($LASTEXITCODE -ne 0) { throw "P2/P3 schema migration failed" }
    docker exec $container psql -U qd_app -d $db -c "SELECT to_regclass('market_data.reference_listing'),to_regclass('market_data.venue_calendar'),to_regclass('market_data.trade_day_observation');"
}
# Use the isolated test connection strings from P1 setup; do not print passwords.
$env:MarketData__Enabled="false"
$env:MarketCatalog__Enabled="false"
$env:MarketCatalog__ImportsEnabled="false"
$env:ResearchExecution__EnableAdmissionAcceptance="false"
$env:ResearchExecution__AssignmentAcceptance__Enabled="false"
dotnet build apps/api/QuantDesk.sln
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
dotnet test apps/api/tests/QuantDesk.UnitTests --no-build --filter "FullyQualifiedName~MarketCatalogPhase23|FullyQualifiedName~MarketDataPhase1"
dotnet test apps/api/tests/QuantDesk.IntegrationTests --no-build --filter "FullyQualifiedName~MarketCatalogPhase23|FullyQualifiedName~MarketDataArchiveResponseHttpTests"
# Then, when targeted tests pass:
dotnet test apps/api/QuantDesk.sln --no-build
python -m unittest discover -s tools/market-data/tests -v
```

Both integration classes require the existing guarded local M03 test connection. The real SQL integration test creates random synthetic identities only, publishes a synthetic ZIP into a temporary directory and cleans up scoped synthetic rows. The HTTP gate test uses fake authentication/provider-independent catalog storage, not real Keycloak or a reference provider. Calendar fixture dates in its SQL test are synthetic, not exchange data.

For live acceptance, stop regression tests and use your original pilot API terminal. Independently verify its database name/user/host. If the pilot remains `quantdesk_m03_test` in `quantdesk-postgres-1`, run the following additive migration against that actual database only after confirming/backup:

```powershell
docker exec quantdesk-postgres-1 psql -U qd_app -d quantdesk_m03_test -c "SELECT current_database(),current_user,to_regclass('market_data.trade_day_cache');"
Get-Content -Raw infra/postgres/market-data/002_reference_catalog.sql |
    docker exec -i quantdesk-postgres-1 psql -X -v ON_ERROR_STOP=1 -U qd_app -d quantdesk_m03_test
```

No EF migration/history changes; 002 is idempotent, additive, and does not scan/rewrite existing archives.

## Configuration and rights gates

P2/P3 reads require the P1 feature, rights flag, authenticated PLAYER, and internal P1 owner allowlist, PLUS catalog Enabled/ReferenceRightsConfirmed. Imports require a separate, explicit operator allowlist, ImportsEnabled and existing CSRF protection. The allowlist identifies trusted internal operators, not arbitrary public users. Global reference/calendar mutations are deliberately not a general player feature. Enable import temporarily only in the authorized pilot process, then turn it off.

```powershell
# In the already configured, correct pilot terminal. Only set rights flag after actual confirmation!
$env:MarketCatalog__Enabled="true"
$env:MarketCatalog__ReferenceRightsConfirmed="true"
$env:MarketCatalog__ImportsEnabled="true"
# Set this to your own internal quantDeskUserId, NOT Keycloak subject, if authorized:
$env:MarketCatalog__ImportOperatorIds__0=$env:MarketData__AllowedOwnerIds__0
dotnet run --project apps/api/src/QuantDesk.Api -- --MarketData:DeutscheBoerseTermsAccepted=true
```

Preserve your valid Sparcero key. Do not set any rights flag simply because downloads are publicly accessible. If direct trade terms are not confirmed, remove that CLI flag; the catalog will not return direct-provider archive metadata. No live credentials belong in git. Defaults for P2/P3 are disabled. Max import 32 MiB, 100,000 unique/validated source rows per batch, one concurrent local operator import. DB mutations serialized by a transaction-level lock across API replicas. Check any reverse proxy size restrictions before uploading.

## Reference import acceptance

### Xetra

Download **T7 (XETR) All tradable instruments** from the official landing page above. A historical, documented fixed CSV download URL (not live tested here, use the landing page if it has changed):
https://www.cashmarket.deutsche-boerse.com/resource/blob/1528/b52ea43a2edac92e8283d40645d1c076/data/t7-xetr-allTradableInstruments.csv

Save approved data outside the repository. Do not send the exchange file to chat. Use UTF-8 (optional BOM); if a provider distributes a different encoding, convert explicitly to UTF-8 before upload, preserving source text. The SHA-256 records the actual uploaded bytes. Preamble must identify Market XETR and source date. The observed live file uses two semicolon-separated fields: `Market:;XETR` and `Date Last Update:;29.12.2026`. The parser also accepts the earlier inline layout, but rejects ambiguous or conflicting values. Header names must match the documented required names; see parser. Empty or corrupted files, wrong market, missing mandatory fields, invalid ISINs, conflicting same-listing duplicates, oversized files, and ambiguous required columns are rejected before DB mutation. Exact duplicate listing rows are deduplicated. Multiple distinct listings sharing ISIN are retained.

Use the browser console in the authenticated QuantDesk app. Pick a live file only after confirming usage rights. This helper does NOT download/upload to any external destination; it calls the same-origin private API.

```javascript
async function qdImport(kind, contentType) {
    const file = await new Promise((resolve, reject) => {
        const input = document.createElement('input');
        input.type = 'file';
        input.onchange = () => input.files?.[0] ? resolve(input.files[0]) : reject(new Error('No file'));
        input.click();
    });
    const csrfResponse = await fetch('/api/auth/csrf', {credentials:'include'});
    if (!csrfResponse.ok) throw new Error('Authentication required');
    const { csrfToken } = await csrfResponse.json();
    const response = await fetch('/api/market/catalog/imports/' + kind, {
        method: 'POST', credentials:'include',
        headers: {'Content-Type':contentType,'X-CSRF-TOKEN':csrfToken}, body:file
    });
    console.log(response.status, await response.json());
}
await qdImport('xetra','text/csv');
```

Expect HTTP 200 with importId, source, sourceAsOf, SHA-256, inputRows, appliedRows and replayed. Re-upload the identical file: replayed true; no writes to listing table. If Xetra live format differs, keep file locally and share **only headers and a synthetic/redacted structural example**, not licensed rows or token. We can then adjust the adapter based on evidence.

### Eurex

The official API offers public GraphQL reference data under its access instructions. Obtain your permitted key separately; do not hardcode the shared key. Explore **Contracts** through live introspection, not Products alone. Exact GraphQL field names/data shape must be checked on the current schema. For example retrieve only the schema (not market records):
```powershell
# Set QD_EUREX_REFERENCE_API_KEY locally from your approved credentials.
$headers = @{ "X-DBP-APIKEY" = $env:QD_EUREX_REFERENCE_API_KEY }
if ([string]::IsNullOrWhiteSpace($headers["X-DBP-APIKEY"])) { throw "Missing reference API key" }
$query = '{ __schema { queryType { fields { name args { name type { kind name ofType { kind name } } } type { kind name ofType { kind name } } } } } }'
$result = Invoke-RestMethod -Method Post -Uri "https://api.developer.deutsche-boerse.com/eurex-prod-graphql" -Headers $headers -ContentType "application/json" -Body (@{query=$query} | ConvertTo-Json -Compress)
$result.data.__schema.queryType.fields | Select-Object name
```

After verifying the actual contract query and pagination, export each authorized contract batch as JSON. Convert with the included **offline** converter using an explicit mapping of the real exported fields:

```powershell
python tools/market-data/normalize_eurex_contracts.py C:\QuantDesk-MarketData-Imports\contracts.json C:\QuantDesk-MarketData-Imports\mapping.json C:\QuantDesk-MarketData-Imports\normalized.json --as-of YYYY-MM-DD --source-reference "Official Eurex contract export, verified date/revision"
```

The example mapping and export under `tools/market-data/examples/` are SYNTHETIC documentation fixtures, NOT actual Eurex GraphQL field names or actual contracts. Map your actual schema paths, explicit status and option-right value translations, and verify that the ISIN identifies the individual contract. Do not use example fixtures as real reference data. The API can also accept an operator-prepared canonical JSON with that same shape, without the Python converter. Then use `await qdImport('eurex','application/json')`. Full live Eurex ingestion and option trade acquisition are separate acceptance gates. The converter doesn't automatically paginate or certify completeness.

### Calendar

Prepare JSON with `sourceAsOf`, `sourceReference`, and `days` records containing venue, ISO UTC day, status (Open/Closed/Unknown), optional reason. Use official venue schedules. Never convert a provider NO_DATA response into a Closed day. For Eurex, only import venue-wide evidence; product-specific schedule differences require more detail later. See synthetic example. Import via `await qdImport('calendar','application/json')`. Advisory calendar entries never prevent P1 acquisition or remove archives.

## Query API

All paths relative to existing app origin, existing authenticated PLAYER cookies. Only POST import routes mutate catalog. Reads make no upstream provider requests.

| Method | Path | Parameters |
|---|---|---|
| GET | /api/market/catalog/instruments | q?, venue?, kind?, status?, underlyingIsin?, productCode?, expiry?, offset?, limit? |
| GET | /api/market/catalog/instruments/{venue}/{isin} | exact tape identity; lists every catalogued listing (bounded to 1000, use search if larger) |
| GET | /api/market/catalog/options | underlyingIsin or productCode required; expiry?, status?, offset?, limit? |
| GET | /api/market/catalog/imports/{id} | import provenance |
| GET | /api/market/catalog/coverage | venue, isin, from?, to? (max 366 calendar dates) |
| GET | /api/market/catalog/inventory | venue?, from?, to?, offset?, limit? (max 366 calendar dates) |
| POST | /api/market/catalog/imports/xetra | raw UTF-8 CSV; text/csv |
| POST | /api/market/catalog/imports/eurex | normalized contract JSON; application/json |
| POST | /api/market/catalog/imports/calendar | explicit calendar JSON; application/json |

```javascript
const qdGet = async p => {
    const r = await fetch('/api/market/catalog/' + p,{credentials:'include'});
    console.log(r.status,await r.json());
};
await qdGet('instruments?q=SAP&venue=XETR&limit=20');
await qdGet('instruments/XETR/DE0007164600');
await qdGet('coverage?venue=XETR&isin=DE0007164600&from=2026-11-29&to=2026-12-28');
await qdGet('inventory?venue=XETR&from=2026-11-29&to=2026-12-28');
```

The previous P1 SAP archives should already appear in coverage/inventory **without any re-download or re-indexing**. The coverage response is `IndexOnly`: archive hash, trade count and coverage describe what is indexed, not currently reverified physical file content. P1 GET /api/market/trades/archive?venue=...&isin=...&date=...&sha256=... is the verified physical download. An indexed Snapshot is provider snapshot of accepted positive-quantity records, not independent proof of complete event coverage.

Direct archives acquired with the pretrade-message correction expose optional `excludedSourcePretradeRecordCount` in the manifest and catalog coverage response. It counts explicitly labelled pretrade messages in the accepted source file(s) across the venue, not missing trades of the requested instrument. Discarded daily attempts contribute no count to minute fallback results. Older archives and Sparcero archives have no measured count (null/absent). Unidentified posttrade messages still cause schema rejection.

States: IndexedSnapshot, IndexedPartial, IndexedInProgress, IndexInvalid, Missing, Unavailable. Missing means no visible index/last unavailable evidence, including historical P1 attempts not recorded before P3 activation. Unavailable is evidence of last completed acquisition failure, not a market closure. Calendar is separately Open/Closed/Unknown; missing calendar is Unknown. RecommendedAction mirrors P1 freshness/window, distinguishes read/refresh/retry/acquire, reviews closed sessions, invalid index and future/outside-window dates. It is an advisory plan, not a guarantee a provider supports that day. To acquire, call existing POST P1 endpoints with CSRF. Catalog never sends provider requests itself.

### Persistence semantics

- `catalog_import_batch` records source, actual uploaded bytes SHA-256, source-as-of date, source reference, import date, distinct input rows/applied rows. Same source/date/digest replay is idempotent; newer observation dates cannot be overwritten by older files. Same observation date different content can update explicit rows in import order. No implicit deactivate/delete when a row disappears from an upload (a batch can be partial); Active is last observed status, not a live guarantee. Original source files are not stored here; keep authorized originals separately when permitted. No fake raw source hashes.
- `reference_listing` key is (venue, ISIN, listing_id). `venue_calendar` key is (venue, UTC day); provenance FK to batch. `trade_day_observation` tracks last completed P1 acquire/backfill result only while catalog enabled; GET cache reads are not observations. If observation recording fails or times out, the valid P1 archive result is preserved and warning emitted. This is not an immutable attempt history or negative cache. Last outcome cannot override archive metadata (e.g. stale valid archive).
- Inventory groups existing P1 JSONB index records by tape identity and range; counts are index-level. No private filesystem paths, market credentials or source data are returned by catalog.
- Turning off direct trade provider terms hides direct-provider archive/observation metadata as well as P1 archive download. Reference data rights are separately confirmed. Hidden data is not reported as available.
- Set `MarketCatalog__ImportsEnabled=false` and restart after permitted imports. Run final Git diff review/test green before merging. If a new field schema error occurs, stop; never loosen instrument/contract validation simply to accept all rows.

## Acceptance checklist

1. Patch check clean; original user sources preserved.
2. Migration 002 succeeds on both isolated test databases; 001 existing archives untouched.
3. Targeted P1/P2/P3 tests and full regression green (provide exact counts from your machine).
4. Catalog disabled returns 404; disallowed reader/operator and missing CSRF rejected.
5. Authorized live Xetra import succeeds; repeat identical import is replayed; exact SAP/ticker search usable.
6. Coverage returns existing SAP historical archives and visible direct daily snapshot; no provider requests on catalog reads.
7. P3 gap observation: try an authorized missing day through P1, inspect catalog last acquisition outcome; no guessing of closure.
8. Verified official Eurex contract export with exact contract mapping and distinct IDs; import/query an option contract and separately validate P1 XEUR acquisition before claiming live Eurex coverage.
9. Disable imports after successful acceptance; keep P1 rights and provider key settings.
