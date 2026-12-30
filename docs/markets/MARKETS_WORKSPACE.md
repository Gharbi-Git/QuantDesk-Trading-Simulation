# Markets Workspace — flat terminal, BVMT and news

## Installation and scope
This is a source overlay against the supplied QuantDesk_Full_Project_Audit.zip. Back up or commit local changes before installation; installer checks normalized source hashes and refuses divergent files. No database migration, no reset, no market/trading/accounting/Arena engine changes. Existing Alpha/Coinbase flags, keys, cache, quotas, provider URLs and refresh schedule remain unchanged. News is explicitly opt-in and is read from separate existing cache rows; no news request is initiated by a browser. Restart the old backend (Start-QuantDeskDev may reuse it). Run full existing regression suite before merging.

## BVMT: connect actual data, not USD/TND
The existing Market:BvmtImportPath setting accepts a MarketSnapshot JSON (see MarketResearchData.ValidateBvmt). Obtain files from the official [historical archive](https://bvmt.com.tn/fr/content/historique-des-donn%C3%A9es), [quotation history](https://bvmt.com.tn/fr/historique-cotations) and [index history](https://bvmt.com.tn/fr/historique-indices). Confirm rights for storage/display. The public pages do not imply unrestricted reuse. Do not scrape or substitute an FX price for an index. The supplied snapshot has no authorized BVMT observations and no raw exchange export was supplied for format verification.

1. Copy scripts/markets/bvmt-normalized-template.csv to a working file outside the repository, e.g. $HOME\Documents\bvmt-normalized.csv.
2. Normalize the permitted official data to exact semicolon-delimited headers `date;symbol;name;kind;sector;open;high;low;close;volume`. Dates YYYY-MM-DD, numbers with comma OR dot decimal, no thousands separators. Kinds Equity, Index, Bond. One row per symbol/kind/date. Keep actual official symbols and issuer names; use TUNINDEX and TUNINDEX20 for those indices. Use real OHLC for equities/bonds (missing values are rejected, not imputed); indices may leave open/high/low empty. Volume/sector optional. Prices remain in native TND, index levels in points. Source/price basis are provider-reported. This is a normalized format converter, not an automatic parser for arbitrary original XLS/XLSX/PDF/CSV layouts.
3. From repo root, convert with Python 3 (standard library only):

```powershell
$csv = "$HOME\Documents\bvmt-normalized.csv"
$bvmt = "$HOME\Documents\quantdesk-bvmt.json"
py -3.13 .\scripts\markets\convert_bvmt.py $csv $bvmt --confirm-authorized
$api = '.\apps\api\src\QuantDesk.Api\QuantDesk.Api.csproj'
dotnet user-secrets set 'Market:BvmtImportPath' $bvmt --project $api
```

The importer preserves actual dates, rejects duplicates and future observations, and retains the most recent 500 observations per instrument to match the existing server contract. Limit 500 instruments and 8 MB. Keep original files for eventual multi-year research. Restart the backend; file ingestion is scheduled, normally rechecked every two minutes plus time spent on other jobs. Check Data sources & coverage for `bvmt-import`. No fake data are included. A missing/invalid file retains previous cache if one exists (status Unavailable). To disable, `dotnet user-secrets remove 'Market:BvmtImportPath' --project $api` and restart.

## News (optional)
Verify Marketaux plan/caching/display rights before enabling. The new key names are `Market:MarketauxToken` and `Market:EnableMarketauxNews`. The patch does not read or expose existing secret values, and will not enable news automatically. To recover your token: https://www.marketaux.com/login. Docs: https://www.marketaux.com/documentation. Set a token using a masked prompt and JSON via stdin, not as a literal command argument:

```powershell
$api = '.\apps\api\src\QuantDesk.Api\QuantDesk.Api.csproj'
$secret = Read-Host 'Marketaux token' -AsSecureString
$ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secret)
try {
  $token = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
  @{ 'Market:MarketauxToken' = $token } | ConvertTo-Json -Compress | dotnet user-secrets set --project $api
  if ($LASTEXITCODE -ne 0) { throw 'Failed to save Marketaux token' }
} finally {
  [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
  Remove-Variable token,secret,ptr -ErrorAction SilentlyContinue
}
dotnet user-secrets set 'Market:EnableMarketauxNews' 'true' --project $api
```

Restart API. Existing background cache uses two independent jobs (`news-marketaux-global`, `news-marketaux-tn`), each eligible at most once every 6 hours per persisted key (up to 8 attempts per rolling 24 hours under stable cache/configuration); 3 headlines requested per fetch. The regional query uses `countries=tn` (exchange-country filter, not a general Tunisia-news search). Actual coverage, subscription and results remain unverified, and global feed may include Tunisia-related news too. Headlines are links, publisher, publication timestamp and language only. No images, article body, sentiment claims or trade signals. News cache is separated from Alpha quota. Failed requests keep last valid cache, as in existing design. Disable with `dotnet user-secrets set 'Market:EnableMarketauxNews' 'false' --project $api` and restart.

For local institutional headlines without relying on Marketaux coverage, use the optional `Market:TunisiaNewsImportPath` setting with an authorized UTF-8 JSON array of MarketArticle objects, e.g. `title`, `url`, `publisher`, `region` (exactly `Tunisia`), `language` (optional/null), `timestamp` (real ISO 8601 UTC publication or indexing time), `timeKind` (`Published` or `Indexed`), `source`. No fabricated articles. Only HTTP(S) links without embedded credentials; server validation applies. Maximum 500 headlines after deduplication, 2 MB. Set with `dotnet user-secrets set 'Market:TunisiaNewsImportPath' 'C:\path\to\authorized-news.json' --project $api`; restart. The UI always exposes official exchange news/disclosure links even if no local feed is available.

## Validation
- From root: `py -3.13 -m unittest discover -s scripts/markets -p 'test_*.py'` (7 cases).
- `dotnet test .\apps\api\tests\QuantDesk.UnitTests\QuantDesk.UnitTests.csproj`; integration tests using the project's usual isolated database.
- `Push-Location .\apps\web; npm run build; npm test; Pop-Location` (3 added Vitest cases, existing baseline 202 tests; verify all).
- Run existing project validation scripts and launch with normal dev command, after stopping old API and Vite.
- All markets: original 17 price series should remain visible with original dates and provider labels; no change to simulated trades. Price source count excludes news. Search AAPL, Apple, technology, or a local symbol; Enter selects the first match and Escape closes results. Search crosses regions; choosing a local instrument changes region as needed. Search an unknown symbol to see honest empty state. Watchlist toggles All saved/This region without removing saved instruments.
- Tunisia: USD/TND is separately selectable; no BVMT data shows official links and unavailable indices, not fictional quotes. After authorized import, TUNINDEX/TUNINDEX20 show actual point levels/date, local equities display TND and breadth reflects only comparable latest local session. Click an index to open the existing chart. Test a missing index and invalid CSV. Browse local equities and issuer disclosures.
- News: disabled -> links and setup empty state. Enabled -> actual headline links when supplied, filters and search. No matches -> empty state. Bad token or failure -> unavailable/stale message; existing price feeds still readable. No provider token in browser requests or API output. Switch regions; Tunisia query coverage is not guaranteed. Imported news must be Tunisia-only and timestamped. Refresh data view still only reads the cache.
- Responsive: test at 1440px, 1024px and 390px. Flat near-black sections with subtle separators, horizontal ticker, global search, responsive index board, retained options/crypto/bonds tools.

## Validation performed in patch environment
7 Python tests passed. TypeScript strict compile for workspaceModel/marketData and 7 Node assertions passed. Modified TSX and test syntax transpiled, CSS parsed with PostCSS. Full Vitest, React/Vite build, .NET compile, PostgreSQL, PowerShell and browser visual verification not run here (dependencies/runtime unavailable). Live provider coverage and authorized exchange data not tested. Coordinate M01 ownership with D1.
