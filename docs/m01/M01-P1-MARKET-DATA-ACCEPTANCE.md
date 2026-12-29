# QuantDesk M01-P1 — on-demand delayed trade acquisition

**Development checkpoint, not production-approved or live-verified.** This is a full copy of the user-supplied December 24 source snapshot with additive M01 implementation, tests and small API registration/config changes. Do not overwrite a newer checkout wholesale. Review `M01-P1-CHANGE-MANIFEST.json` and import only listed added/changed files if your checkout has advanced. No dependency or EF migrations were changed, and M03/M05 remain unchanged.

## Scope and deliberate limitations

- XETR (equities) and XEUR (derivatives, requested as an exact contract ISIN). The caller must select a real listing/contract ISIN; the phase does not yet resolve tickers or classify Eurex futures versus options via reference data. Additional EU venues, option-chain discovery, bid/ask, corporate actions, datasets and strategy execution are later checkpoints.
- Sparcero REST JSONL, one request per instrument/UTC day, bearer API key, bounded decode, source ID, decimal price/quantity, fractional UTC timestamps, deterministic ordering and duplicate handling. No adjusted prices or true real-time data. Sparcero documents approximately 15-minute delay and 50,000 requests/2 GB per day. Provider completeness is not guaranteed. Empty responses are unavailable, not proof of a holiday; no artificial ticks are generated.
- Deutsche Börse official delayed file-service adapter, restricted to Xetra/Eurex and verified date in listing. Prefer a listed daily file; otherwise fetch at most the configured number of recent minute files for that UTC day and explicitly mark Partial. Never request arbitrary external URLs or silently fill a month from an exchange whose public retention is short. The actual file listing is authoritative. Client accepts the source post-trade fields described in the public service and rejects missing trade IDs/unknown target venue schema. **Actual direct feed field names/filename shape and redirect behavior must be verified in an authorized live test before enabling it.** No live feed requests or terms acceptance were performed by the author.
- Direct-provider quantity policy: validate all target records (including zero-quantity publications) for scope, time, ID, price and currency, then reject conflicting source IDs before excluding exactly zero quantities from the positive-quantity trade archive. Negative quantities and other malformed records still fail the attempt; a zero-only result is unavailable and cannot publish an empty archive. The optional manifest field `excludedZeroQuantityRecordCount` counts matching source records excluded from the successful daily/minute input before deduplication. It is absent for older archives and Sparcero (not measured), not a fabricated zero. The same count is persisted in the JSONB index; the ZIP/index retain their existing schema version and entry layout. A direct daily Snapshot covers accepted positive-quantity records from the daily file, not a complete regulatory event/correction ledger. The meaning of excluded zero-quantity records is not inferred; retaining the full source event stream and handling amendments/cancellations is a separate checkpoint.
- Continuous rolling one-calendar-month **miss acquisition** window. Default backfill covers today and today's date minus one month; at most 32 calendar dates per range. Cached older days remain retrievable. Current UTC day and the first 15 minutes after day end are in progress. A provider-declared incomplete day or direct minute subset is Partial. A Snapshot means the provider returned a daily observation snapshot without its incomplete marker, not an independently authenticated full exchange tape. Corrections/late publications may occur. We preserve all original ZIP versions physically; the index points to the latest committed one.
- Application selects primary first. A known failed/partial source can fall back to the secondary only if configured and supported. No cross-source merge or substitution of venues. Retry transient failures once with short jitter/Retry-After, otherwise use fallback; cooldown for rate limits/auth/transient failures. Long Retry-After is honored via cooldown. Date ranges and independent downloads run with bounded concurrency; same-day acquisition is single-flight within one process. A fresh cached valid archive avoids all external requests. A stale verified cached ZIP may be returned with a stale status if acquisition fails. A normal in-progress primary does not trigger fallback.
- PostgreSQL central index and private content-addressed daily ZIP archives (manifest + canonical JSONL). Check ZIP SHA-256 and manifest content hash on read before returning. Write a staged ZIP in the same directory, flush, atomic rename, then update the parameterized Postgres pointer; only then return the verified archive. Failed index transaction can leave an unreferenced valid blob, never a pointer to a half-written file. Orphan cleanup, retention and backup coordination are explicit later operations, not automated deletion. File storage must be private, durable and writable only by trusted API process. Old immutable blobs are retained but phase 1 download is the current pointer with an optional expected digest guard, not a full historical version catalog.
- Provider availability is observed at ingestion (`observedAtUtc`); event time is preserved. The exact event publication timestamp is not supplied by the adapter and is not invented. Do not use event time alone for live simulation.
- One API replica only in this pilot. In-process keyed stripes prevent duplicate acquisition within one replica, not across replicas. Distributed leases, background schedules, quotas and lifecycle compaction are later work. All caller replies occur after atomic archive publication; no optimistic streaming of unverified upstream bytes. Date backfill is parallel, while downloads are explicitly per day.
- Local limits: up to 4 acquisition tasks, 64 pending acquisitions, 32 MiB compressed upstream bytes per direct download attempt and a separate 32 MiB combined compressed/expanded minute-sampling budget, 200k retained rows, 5 direct minute files, 45-second timeout per provider attempt. The consolidated daily file is filtered incrementally by instrument with a 64 KiB source-line bound and a configurable expanded-work limit (256 MiB default, 512 MiB maximum, `MarketData:DirectMaxDailyDecompressedBytes`); it is not expanded into an exchange-wide in-memory buffer. A rejected daily attempt discards all daily rows before trying bounded minute samples, and those samples always remain Partial. Provider can enforce lower quotas. These defaults are parameters—not measured performance targets.

## Provider sources reviewed 2026-12-28

- Sparcero documentation: https://sparcero.com/documentation/mifid-ii-api/
- Xetra coverage: https://sparcero.com/exchanges/xetra/
- Eurex coverage: https://sparcero.com/exchanges/eurex/
- Deutsche Börse delayed publication: https://mds.deutsche-boerse.com/mds-en/real-time-data/Delayed-data
- Direct official listing pages: https://mfs.deutsche-boerse.com/DETR-posttrade and https://mfs.deutsche-boerse.com/DEUR-posttrade
- File-service JSONL/listing examples (third-party technical reference; live contract not verified): https://signal-lab.qdt.ai/datasets/deutsche-boerse-mifid-delayed
- Eurex reference data (future contract catalog): https://www.eurex.com/ex-en/data/free-reference-data-api

Free access does not confer an unrestricted redistribution or permanent retention entitlement. Check provider-specific terms for QuantDesk's actual internal use, storage and delivery to pilot users, attribution, and commercial restrictions. The exact provider attribution is in the UTF-8 archive manifest and the response header carries an ASCII-safe display equivalent (for example, "Deutsche Boerse delayed market data"); render the canonical manifest attribution whenever displaying data. Direct exchange rights must be confirmed separately. We ship neither provider data, an API key, nor purported authorization. Pilot user allowlist and feature/rights flags default fail closed. Disabling direct-terms flag also denies cached direct-provider ZIPs. Confirm rights before setting flags; signing up and accepting terms are the user's decisions.

## Apply on Windows (from clean feature branch)

```powershell
cd C:\QuantDesk-Trading-Simulation
git status --short
git switch -c feature/m01-p1-market-acquisition
# Review and copy only the added/changed paths listed in M01-P1-CHANGE-MANIFEST.json from the extracted source ZIP.
git diff --check
cd apps/api
dotnet --version
dotnet restore QuantDesk.sln
dotnet build QuantDesk.sln
dotnet test tests/QuantDesk.UnitTests --filter FullyQualifiedName~MarketDataPhase1Tests
dotnet test QuantDesk.sln
cd ../..
```

The base ZIP uses .NET 10 SDK 10.0.301. Do not replace original missing source files or local secrets. The uploaded snapshot may omit files from your actual repository (e.g. original worker binary sources); preserve them in your checkout. The runtime here does not contain .NET, PostgreSQL or Docker; no C# build/unit/DB/HTTP/live provider tests have been executed. Run the gates above before using this checkpoint.

## Create the independent M01 index

Apply ONLY against the intended disposable development/test database first. The user should confirm the target database, not production, and have a backup before applying to a persistent environment. Use the existing QuantDesk app database role/credentials. The script is idempotent and separate from existing EF migrations; run on every newly provisioned pilot DB.

```powershell
# Example only: verify the container and database first.
docker ps --filter name=quantdesk-postgres
docker exec quantdesk-postgres-1 psql -U qd_app -d quantdesk -c "SELECT current_database(), current_user"
Get-Content -Raw infra/postgres/market-data/001_trade_day_cache.sql | docker exec -i quantdesk-postgres-1 psql -X -v ON_ERROR_STOP=1 -U qd_app -d quantdesk
docker exec quantdesk-postgres-1 psql -U qd_app -d quantdesk -c "SELECT count(*) FROM market_data.trade_day_cache"
```

Use the actual test DB name if your connection targets quantdesk_m03_test or another approved pilot DB. If role requires a password, use your established local secret mechanism; do not embed secrets in code, shell history, ZIP or logs.

## Enable a private pilot

Acquire a Sparcero account/API key yourself, verify license terms, and identify your internal QuantDesk user GUID from the authenticated account session (`GET /api/me`, field `quantDeskUserId`; use the internal GUID, not Keycloak subject). The API allows only eligible PLAYER users and the configured GUIDs. Test settings in the same PowerShell process as the API.

```powershell
$env:MarketData__Enabled = "true"
# Set only after confirming your actual storage/redistribution rights:
$env:MarketData__UsageRightsConfirmed = "true"
$env:MarketData__AllowedOwnerIds__0 = "<internal PLAYER GUID>"
$env:MarketData__ArchiveRoot = "C:\QuantDesk-MarketData-Pilot"
# Store key in .NET user secrets, not in tracked config:
dotnet user-secrets set "MarketData:SparceroApiKey" "<YOUR KEY>" --project apps/api/src/QuantDesk.Api
# Keep direct provider OFF until you separately review and accept official terms and validate live file format:
$env:MarketData__DeutscheBoerseTermsAccepted = "false"
# Start API using your established development/pilot launch settings:
dotnet run --project apps/api/src/QuantDesk.Api
```

Never put the key in a URL exposed to browser clients. If running in Docker, explicitly bind a private durable volume to the configured archive root and supply secrets via your secure runtime configuration. The original compose setup is intentionally unchanged.

## API contract and browser acceptance

All routes require eligible PLAYER authentication and explicit owner allowlist. POST additionally requires the existing session CSRF token. Query parameters are typed; no arbitrary paths or URL parameters are accepted. Responses specify no-store.

| Method | Path and query | Result |
| --- | --- | --- |
| POST | /api/market/trades/acquire?venue=XETR&isin=DE0007164600&date=YYYY-MM-DD | Verified ZIP, or explicit error |
| POST | /api/market/trades/backfill?venue=XETR&isin=DE0007164600&from=YYYY-MM-DD&to=YYYY-MM-DD | Ordered per-day outcomes; dates optional, default one month through today |
| GET | /api/market/trades/archive?venue=XETR&isin=DE0007164600&date=YYYY-MM-DD&sha256=... | Verified current ZIP, 409 if provided digest changed, 404 missing |

For example, open the existing logged-in QuantDesk app on the local development origin (relative URLs assume the existing Vite API proxy or API origin). Run this in your browser DevTools console; use a recent completed trading date within one month. Do not run this against production.

```javascript
const csrf = (await (await fetch('/api/auth/csrf', {credentials:'include'})).json()).csrfToken;
const params = new URLSearchParams({venue:'XETR', isin:'DE0007164600', date:'2026-12-15'});
const response = await fetch('/api/market/trades/acquire?' + params, {
  method:'POST', credentials:'include', headers:{'X-CSRF-TOKEN':csrf}
});
console.log(response.status, response.headers.get('X-QD-Market-Status'), response.headers.get('X-QD-Market-Coverage'), response.headers.get('X-QD-Market-Sha256'));
if (response.ok && response.headers.get('Content-Type')?.includes('application/zip')) {
  const blob = await response.blob();
  const href = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = href; a.download = 'XETR-DE0007164600.zip'; a.click();
  setTimeout(() => URL.revokeObjectURL(href), 1000);
} else console.log(await response.text());
```

Inspect ZIP: exactly manifest.json and trades.jsonl. SHA-256 in header covers ZIP bytes. Manifest hash covers JSONL bytes. Repeat acquisition; cached ZIP digest should match and status should be cached. Request a bounded range, review statuses rather than assuming HTTP 200 means complete coverage. Try an exact Eurex option contract ISIN from the official reference API; no fictional ISINs. Direct provider acceptance (only after confirmed terms): inspect official actual listing and post-trade samples; exercise cache-miss fallback for a recent trading day while disabling the Sparcero key in a disposable local configuration. Re-enable primary after validation.

## Acceptance gate

1. Existing regression suite green. M01 xUnit suite green.
2. DB table exists in intended isolated database; no EF pending model changes caused by M01.
3. Disabled / not allowlisted requests do not read or acquire data. Non-PLAYER denied. Missing CSRF rejects POST.
4. Authenticated Sparcero live request against real equity and listed option contract; parse and inspect raw source under provider rights. Actual attribution rendered on any consumer display.
5. Repeat identical request returns same verified ZIP without external traffic during freshness window; concurrent duplicates result in one fetch.
6. Missing/corrupt ZIP is never served; reacquires where permissible; interrupted publication does not expose partial data.
7. Primary outage handled with bounded retry, compatible recent fallback or explicit failure/stale result. Direct fallback's live schema and rights verified before enablement. Old day cannot be falsely satisfied by recent minute data.
8. Backfill dates don't exceed bound; states Partial/InProgress are clearly reported; rate-limit behavior tested.
9. Verify durable disk volume and DB backup/restore together. Confirm disk-space monitoring and orphan/version lifecycle plan before public deployment.

This checkpoint does not enable M03 dataset resolver or M05 dataset execution. Those are separate downstream integration gates.
