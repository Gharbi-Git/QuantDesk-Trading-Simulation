# M01 P10 — Instrument Explorer and market reference synchronization

P10A–H is one additive integration on the M01 P4–P9/P6A–F baseline. It does not change the existing archive, dataset, execution, sandbox or attachment contracts. No new database migration is required; the existing 001–003 migrations must already be installed. Existing catalog imports, GraphQL SDK and Market Data workflows remain available.

## Phases and behavior

| Phase | Implementation |
| --- | --- |
| P10A | Optional bounded Xetra reference CSV pull and Eurex T7 GraphQL stock-option product/contract synchronization, reusing transactional catalog imports. |
| P10B | Optional Sparcero name/ticker/ISIN search, exact ISIN mapping, venue discovery and bounded metadata cache. |
| P10C | Official listing identity remains (venue, ISIN, listing ID); candidate rows have no official ID. Canonical operating venue is separate from the raw trade execution venue. Official names are preserved, with optional display-name enrichment. |
| P10D | Paginated Explorer with company/instrument name, ticker, ISIN, asset type, exchange, currency, details, and option-chain drill-down. |
| P10E | Optional real issuer logos, via backend-proxied PNG, ISIN resolution, explicitly curated issuer overrides, initials fallback, restricted payload and cache. |
| P10F | Exact venue/ISIN date-coverage and immutable dataset preparation through the existing tabs. Search never acquires trades. |
| P10G | Contract expiry/strike/right/multiplier, option-chain drill-down, verified closing-price chart grouped by currency, existing OHLCV/replay and Research Studio attachment. |
| P10H | Feature/rights validation, API authorization, parser/identity tests, frontend contract tests, browser acceptance script, operator documentation. |

**Coverage is not an entitlement guarantee.** XETR and XEUR are the existing acquisition routes; an instrument on either venue is eligible for a coverage check, not automatically downloadable. Other MICs returned by Sparcero are discovery-only. A missing file, unsupported product, provider retention window, calendar, partial or in-progress archive can still block preparation. This is not an exhaustive list of all globally listed securities, or a broker/exchange live quote feed. The option sync targets single-stock options; existing imported futures and other asset classes remain searchable. Provider licenses and actual subscriptions determine the permissible universe and retention/redistribution.

## Sources and configuration

Review current access and redistribution rights before enabling each capability. Official references:
- Xetra T7 all tradable instruments: https://www.cashmarket.deutsche-boerse.com/cash-en/trading/Tradable-Instruments-Xetra/xetra
- Eurex reference data: https://www.eurex.com/ex-en/data/free-reference-data-api
- Sparcero mapping API: https://mapper.sparcero.com/llm.txt
- Sparcero logos: https://sparcero.com/documentation/stock-logos/

Start with the **local-only Explorer** using the existing authorized M01 API environment, in the same PowerShell process where the API starts:

```powershell
$env:MarketExplorer__Enabled = "true"
dotnet run --project apps/api/src/QuantDesk.Api
```

Requires already enabled MarketData, confirmed usage rights, authorized owner IDs, enabled MarketCatalog and confirmed reference rights. Keep the other existing M01 flags, DB connections and SDK settings unchanged. P10 all flags are false by default; legacy Discover UI remains when P10 is disabled. The browser must be logged in with an authorized PLAYER role.

Optional Sparcero resolver: enable only if your API key/subscription covers mapping and you have confirmed applicable rights. Use the *existing server-side* MarketData__SparceroApiKey configuration, or set it via Read-Host -AsSecureString; don't print it.

```powershell
$env:MarketExplorer__ResolverRightsConfirmed = "true"
$env:MarketExplorer__ResolverEnabled = "true"
```

Optional logo API (separate entitlement may be needed). The image API is not an exhaustive issuer database. Missing logos display initials; options use their underlying's logo, and some ETFs may require a verified issuer ticker override. No client key or third-party image URL is sent to browsers.

```powershell
$secret = Read-Host "Sparcero logo API key" -AsSecureString
$env:MarketExplorer__LogoApiKey = [System.Net.NetworkCredential]::new("",$secret).Password
Remove-Variable secret
$env:MarketExplorer__LogoRightsConfirmed = "true"
$env:MarketExplorer__LogosEnabled = "true"
```

Optional scheduled reference sync: nominate the same authorized owner as an existing market catalog import operator. For Xetra, open the official page above and copy the current direct HTTPS CSV URL, not the page URL. The server rejects non-allowlisted hosts, credentials, ports, query strings, fragments and redirects. If the official download is not a direct CSV on an allowed host, leave this setting blank and retain the existing manual CSV upload workflow. Do not disable validation.

```powershell
$owner = Read-Host "Existing authorized catalog import operator UUID"
$env:MarketCatalog__ImportsEnabled = "true"
$env:MarketCatalog__ImportOperatorIds__0 = $owner
$env:MarketExplorer__SyncOperatorIds__0 = $owner
$env:MarketExplorer__XetraCsvUrl = Read-Host "Official direct Xetra .csv URL (blank if Eurex only)"
# Optional Eurex: begin with SAP and SAPE; enable broader scope only after validation.
$secret = Read-Host "Eurex reference API key" -AsSecureString
$env:MarketExplorer__EurexApiKey = [System.Net.NetworkCredential]::new("",$secret).Password
Remove-Variable secret
$env:MarketExplorer__EurexSyncEnabled = "true"
$env:MarketExplorer__EurexProductCodes__0 = "SAP"
$env:MarketExplorer__EurexProductCodes__1 = "SAPE"
$env:MarketExplorer__ReferenceSyncEnabled = "true"
$env:MarketExplorer__SyncIntervalMinutes = "60"
dotnet run --project apps/api/src/QuantDesk.Api --no-build
```

If enabling Xetra alone, skip the Eurex settings and credentials. To expand to all discovered single-stock option products, remove the explicit product entries and configure MarketExplorer__AllEquityOptionProducts=true; allow time for paginated imports. A successful cycle indicates its configured batch succeeded, not completion of all products. Default batch size 8 products; first run after ~10 seconds then 60 minutes, or manually queue one cycle. The rotation pointer and status are process-local: restart begins from the first product, so this is designed for the existing single API pilot, not clustered scheduling. Keep a stable process for full traversal. Each completed product is imported atomically; a failed product is retried next cycle, and previous successfully imported batches remain intact. Sources with mismatched/future/stale dates, duplicates, inconsistent pagination, exceeding row/byte/page limits, or malformed records fail closed. Old catalog listings are never silently deleted or marked inactive. The database's existing source codes xetra-csv-upload and eurex-contract-upload are retained for schema compatibility; newly imported batches carry source-reference text identifying the scheduled source (identical prior bytes may replay a previous batch).

Transport limits: max 4 simultaneous provider requests, 90/min process-wide by default, 35s request deadline, 20min cycle deadline, 32MiB memory cache, 4MiB default JSON response limit, bounded Xetra CSV and 128KiB small square PNG checks. Provider 429 enforces cooldown. This is separate from trade acquisition quotas. Cache is ephemeral and no full PNG decode is performed server-side.

## API

All below are session-authenticated, authorized market-owner-only; POST requires CSRF and explicit import/sync operator. Paths relative to /api/market/explorer.
- GET /capabilities
- GET /catalog?q=SAP&venue=XETR&kind=Equity&offset=0&limit=20&enrich=true
- GET /catalog?venue=XEUR&underlyingIsin=DE0007164600&kind=Option&offset=0&limit=20
- GET /resolve?mode=name&q=SAP or mode=ticker or mode=isin (optional venue)
- GET /logos/DE0007164600
- GET /sync (process-local status)
- POST /sync (queue, 202; busy 409)

Sparcero resolver returns bounded candidates, never imports inferred identities, and does not promise an exhaustive universe. Catalog pagination allows at most 100 results per page and offset <= 100000; filter further for very large universes. Provider credentials are server-side only. For uncovered history, use established Coverage / Acquire / Dataset workflow. Explorer does not fetch historical prices in a sandbox or on discovery.

## Acceptance checklist

1. Run git apply --check and git diff --check. Build .NET and web; run unit, integration, Vitest and prior regression gates against the isolated regression database (not the regular pilot database). Use actual verified test connection strings with port 55433, no secrets in logs. Apply previous migrations 001–003 to isolated DB if necessary.
2. Start the already-approved local pilot with only the Explorer flag. Open Market Data, Discover. Search SAP, check symbol SAP, official ISIN DE0007164600 with XETR; browse Eurex option chain, see known imported contracts and exact identity. Open coverage and select 2026-12-15 (SAP equity pilot). Prepare a verified exact version and calculate bars; confirm no changes to previous dataset and execution results.
3. In the logged-in browser console run tools/market-data/p10-explorer-acceptance.js. It performs bounded, nonmutating checks using existing imported catalog; opt-in logo/resolver availability is validated when enabled. The acceptance script is not an automated proof of upstream licensing.
4. Enable the optional resolver, try an equity ISIN and ticker which may have multiple venues. Only XETR/XEUR can enter coverage/dataset workflow. Name search requires >=3 characters for external discovery. Logo failure must show initials.
5. Enable only a small approved reference sync scope. Wait for completion; inspect catalog import batches and returned coverage. Use Sync status to diagnose failures. Do not approve all-market runs until pilot is verified. Confirm no unexpected changes to dataset IDs or native execution evidence. Stop reference sync if not required.
6. Re-run prior .NET/Rust/web/Python acceptance after the integration, including native execution and host cleanup on the established pilot. No Rust or SDK runtime code is changed.

## Package validation
The patch was checked against the P6A–P6F source snapshot. TypeScript no-emit typecheck passed with available installed dependencies; the 7 focused Explorer/market API tests passed using an isolated minimal Vitest config (the available dependency installation has no esbuild for the repository's original Vite config). JSON and the browser acceptance script were syntax-checked. .NET build/tests, full Vite build/regression and live provider/DB acceptance require the user's environment; they were not executed in the packaging environment.
