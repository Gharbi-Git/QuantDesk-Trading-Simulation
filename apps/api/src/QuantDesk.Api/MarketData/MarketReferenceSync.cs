using System.Globalization;
using System.Text.Json;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Explorer;
using QuantDesk.Modules.MarketData.Domain.Entities;
using QuantDesk.Modules.MarketData.Infrastructure.Persistence;

namespace QuantDesk.Api.MarketData;

internal sealed record ReferenceSyncState(bool Enabled, bool Running, DateTimeOffset? LastStartedUtc,
    DateTimeOffset? LastFinishedUtc, string? LastStatus, string? LastReason, int ProductsImported,
    int ProductsDiscovered, string? LastProduct, int Rows, DateTimeOffset? NextDueUtc, int NextProductIndex,
    DateOnly? EurexSourceDate = null, int ProductsEverImported = 0, int ProductsCurrent = 0,
    int ProductsNeverImported = 0, int ProductsPending = 0, int ProductsRetrying = 0,
    int ProductsEligible = 0, DateOnly? XetraSourceDate = null, string? XetraStatus = null,
    string? XetraReason = null);

internal sealed class MarketReferenceSync(MarketExplorerSettings settings, MarketCatalogSettings catalogSettings,
    IMarketCatalogStore store, CatalogImportGate importGate, MarketExplorerProvider provider,
    PostgresReferenceSyncStore progressStore, TimeProvider clock, ILogger<MarketReferenceSync> log) : BackgroundService
{
    private readonly object stateLock = new();
    private readonly SemaphoreSlim trigger = new(0, 1);
    private bool queued;
    private ReferenceSyncState state = new(settings.ReferenceSyncEnabled, false, null, null, null, null, 0, 0, null, 0, null, 0);
    public ReferenceSyncState Snapshot() { lock (stateLock) return state; }
    private void Change(Func<ReferenceSyncState, ReferenceSyncState> update)
    { lock (stateLock) state = update(state); }
    public bool Queue()
    {
        lock (stateLock)
        {
            if (!settings.ReferenceSyncEnabled || queued || state.Running) return false;
            queued = true;
            trigger.Release();
            return true;
        }
    }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string ProductsQuery = """
        query ExplorerProducts($cursor: String) {
          ProductInfos(page: {first: 100, after: $cursor}) {
            date data { ProductID Product Name ProductType Currency UnderlyingISIN }
            pageInfo { hasNextPage endCursor }
          }
        }
        """;
    private const string ContractsQuery = """
        query ExplorerContracts($product: String!, $cursor: String) {
          Contracts(filter: {Product: {eq: $product}}, page: {first: 100, after: $cursor}) {
            date data { ProductID Product ContractID ISIN Contract CallPut Strike ContractSize ExpirationDate }
            pageInfo { hasNextPage endCursor }
          }
        }
        """;
    private static DateOnly Date(JsonElement value, string field) => DateOnly.ParseExact(
        ExplorerRules.Text(value, field, 10) ?? throw new ArgumentException("Missing source date."),
        "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Required(JsonElement value, string field, int max) =>
        ExplorerRules.Text(value, field, max) ?? throw new ArgumentException("Missing reference field.");
    private static JsonElement Page(JsonDocument doc, string name)
    {
        var root = doc.RootElement;
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind != JsonValueKind.Null &&
            (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() != 0))
            throw new ExplorerProviderFailure("EXPLORER_EUREX_GRAPHQL_ERROR");
        var page = root.GetProperty("data").GetProperty(name);
        if (page.GetProperty("data").GetArrayLength() > 100) throw new ArgumentException("Unexpected page size.");
        return page;
    }
    private static string? Next(JsonElement page, HashSet<string> cursors)
    {
        var info = page.GetProperty("pageInfo");
        if (!info.GetProperty("hasNextPage").GetBoolean()) return null;
        var cursor = Required(info, "endCursor", 1024);
        if (page.GetProperty("data").GetArrayLength() == 0 || !cursors.Add(cursor))
            throw new ArgumentException("Invalid pagination cursor.");
        return cursor;
    }
    private static void CheckDate(DateOnly date, DateOnly today, ref DateOnly? snapshot)
    {
        if (date < today.AddDays(-14) || date > today || (snapshot is { } old && old != date))
            throw new ArgumentException("Stale or changed reference source date.");
        snapshot = date;
    }
    private async Task<(DateOnly Date, ExplorerProduct[] Products)> Products(DateOnly today, CancellationToken ct)
    {
        var products = new Dictionary<string, ExplorerProduct>(StringComparer.Ordinal);
        var ids = new HashSet<long>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        DateOnly? date = null;
        string? after = null;
        for (var p = 0; p < settings.MaxProductPages; p++)
        {
            if (p > 0) await Task.Delay(TimeSpan.FromMilliseconds(850), ct);
            using var doc = await provider.EurexAsync(ProductsQuery, new { cursor = after }, ct);
            var page = Page(doc, "ProductInfos");
            CheckDate(Date(page, "date"), today, ref date);
            foreach (var item in page.GetProperty("data").EnumerateArray())
            {
                // All stock-option exercise variants, but not index options/futures.
                if (ExplorerRules.Text(item, "ProductType", 128) != "SINGLE STOCK OPTIONS") continue;
                var code = Required(item, "Product", 20);
                if (!settings.AllEquityOptionProducts && !settings.EurexProductCodes.Contains(code, StringComparer.Ordinal)) continue;
                var underlying = ExplorerRules.Text(item, "UnderlyingISIN", 12);
                var product = new ExplorerProduct(item.GetProperty("ProductID").GetInt64(), code,
                    Required(item, "Name", 256), Required(item, "Currency", 3),
                    underlying is null ? null : CatalogRules.Isin(underlying));
                if (!ExplorerRules.IsProductCode(code) || product.ProductId <= 0 || ExplorerRules.Currency(product.Currency) is null ||
                    !ids.Add(product.ProductId) || !products.TryAdd(code, product))
                    throw new ArgumentException("Conflicting Eurex product identity.");
            }
            after = Next(page, seen);
            if (after is null)
            {
                if (products.Count == 0 || (!settings.AllEquityOptionProducts &&
                    settings.EurexProductCodes.Distinct().Count() != products.Count))
                    throw new ArgumentException("Requested equity option products not found.");
                return (date!.Value, products.Values.OrderBy(x => x.Code, StringComparer.Ordinal).ToArray());
            }
        }
        throw new ExplorerProviderFailure("EXPLORER_PRODUCT_PAGE_LIMIT");
    }

    private async Task<CatalogImportBatch> Contracts(ExplorerProduct product, DateOnly sourceDate, DateOnly today, CancellationToken ct)
    {
        var records = new Dictionary<string, ReferenceInput>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        DateOnly? snapshot = sourceDate;
        string? after = null;
        for (var p = 0; p < settings.MaxPagesPerProduct; p++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(850), ct);
            using var doc = await provider.EurexAsync(ContractsQuery, new { product = product.Code, cursor = after }, ct);
            var page = Page(doc, "Contracts");
            var contractDate = Date(page, "date");
            if (contractDate != sourceDate)
                throw new ExplorerProviderFailure("EXPLORER_EUREX_SOURCE_CHANGED");
            CheckDate(contractDate, today, ref snapshot);
            foreach (var item in page.GetProperty("data").EnumerateArray())
            {
                if (item.GetProperty("ProductID").GetInt64() != product.ProductId || Required(item,"Product",20) != product.Code ||
                    records.Count >= catalogSettings.MaxImportRows) throw new ArgumentException("Invalid contract scope or row limit.");
                var contractId = item.GetProperty("ContractID").GetInt64();
                if (contractId <= 0) throw new ArgumentException("Invalid contract ID.");
                var row = CatalogRules.Normalize(new("XEUR", Required(item, "ISIN", 12),
                    contractId.ToString(CultureInfo.InvariantCulture), Required(item, "Contract", 256), product.Code,
                    "Option", product.Currency, "Unknown", product.Code, product.UnderlyingIsin,
                    Date(item,"ExpirationDate"), item.GetProperty("Strike").GetDecimal(),
                    Required(item,"CallPut",1) switch { "C" => "Call", "P" => "Put", _ => throw new ArgumentException("Unknown option right.") },
                    item.GetProperty("ContractSize").GetDecimal()));
                if (!records.TryAdd(row.ListingId, row)) throw new ArgumentException("Repeated Eurex contract ID.");
            }
            after = Next(page, seen);
            if (after is null)
            {
                if (records.Count == 0) throw new ArgumentException("Empty Eurex contract snapshot.");
                var ordered = records.Values.OrderBy(x => x.Isin, StringComparer.Ordinal).ThenBy(x => x.ListingId, StringComparer.Ordinal).ToArray();
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new ReferenceImportInput(sourceDate,
                    "Eurex T7 GraphQL ProductInfos and Contracts: " + product.Code, ordered), Json);
                // Same normalized parser and transactional import as operator uploads.
                var parsed = CatalogImportParser.Eurex(bytes, today, catalogSettings);
                return parsed;
            }
        }
        throw new ExplorerProviderFailure("EXPLORER_CONTRACT_PAGE_LIMIT");
    }
    private static string FailureCode(Exception ex) => ex switch
    {
        ExplorerProviderFailure failure => failure.Code,
        ArgumentException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException
            => "EXPLORER_REFERENCE_SCHEMA",
        _ => "EXPLORER_REFERENCE_STORAGE"
    };

    private async Task UpdateProgress(ReferenceSyncSession session, string scope, DateOnly date, CancellationToken ct)
    {
        var p = await session.ProgressAsync(scope, date, clock.GetUtcNow(), ct);
        Change(s => s with {
            EurexSourceDate = date, ProductsDiscovered = p.Total, ProductsEverImported = p.Imported,
            ProductsCurrent = p.Current, ProductsNeverImported = p.NeverImported,
            ProductsPending = p.Pending, ProductsRetrying = p.Retrying, ProductsEligible = p.Eligible,
            NextProductIndex = p.Current // compatibility: completed count, no rotating offset
        });
    }

    private async Task<string?> RunCycle(CancellationToken ct)
    {
        await using var session = await progressStore.TryOpenAsync(ct);
        if (session is null) return "EXPLORER_SYNC_BUSY";
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var refreshInterval = TimeSpan.FromMinutes(settings.DiscoveryRefreshMinutes);
        string? issue = null;
        if (settings.XetraAutoDiscover || !string.IsNullOrWhiteSpace(settings.XetraCsvUrl))
        {
            var checkpoint = await session.XetraAsync(ct);
            Change(s => s with { XetraSourceDate = checkpoint?.SourceDate,
                XetraStatus = checkpoint is null ? "Pending" : "Cached", XetraReason = null });
            if (checkpoint is null || clock.GetUtcNow() - checkpoint.CheckedAtUtc >= refreshInterval)
            {
                try
                {
                    var bytes = await provider.XetraAsync(catalogSettings.MaxImportBytes, ct);
                    var parsed = CatalogImportParser.Xetra(bytes, today, catalogSettings);
                    if (parsed.SourceAsOf < today.AddDays(-14) ||
                        (checkpoint is not null && parsed.SourceAsOf < checkpoint.SourceDate))
                        throw new ArgumentException("Stale or regressed Xetra reference file.");
                    var result = await store.ImportAsync(parsed with {
                        SourceReference = "Official Xetra T7 all tradable instruments (scheduled download)" }, ct);
                    await session.MarkXetraAsync(parsed.SourceAsOf, clock.GetUtcNow(), result.ImportId, ct);
                    Change(s => s with { Rows = s.Rows + (result.Replayed ? 0 : result.AppliedRows),
                        XetraSourceDate = parsed.SourceAsOf, XetraStatus = "Succeeded" });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    issue = FailureCode(ex);
                    Change(s => s with { XetraStatus = "Failed", XetraReason = issue });
                }
            }
        }
        if (!settings.EurexSyncEnabled) return issue;
        var scope = ReferenceSyncRules.Scope(settings);
        var discovery = await session.DiscoveryAsync(scope, ct);
        if (discovery is not null) await UpdateProgress(session, scope, discovery.SourceDate, ct);
        if (discovery is null || discovery.CheckedAtUtc is not { } checkedAt ||
            clock.GetUtcNow() - checkedAt >= refreshInterval || discovery.SourceDate < today.AddDays(-14))
        {
            try
            {
                var universe = await Products(today, ct);
                await session.ReplaceDiscoveryAsync(scope, universe.Date, clock.GetUtcNow(), universe.Products, ct);
                discovery = new(universe.Date, clock.GetUtcNow());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return FailureCode(ex); // preserve last successful universe; retry discovery before importing
            }
        }
        var date = discovery!.SourceDate;
        await UpdateProgress(session, scope, date, ct);
        var due = await session.DueAsync(scope, date, clock.GetUtcNow(), settings.ProductsPerCycle, ct);
        foreach (var work in due)
        {
            Change(s => s with { LastProduct = work.Product.Code });
            using var productDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            productDeadline.CancelAfter(TimeSpan.FromMinutes(15));
            try
            {
                var batch = await Contracts(work.Product, date, today, productDeadline.Token);
                var result = await store.ImportAsync(batch, ct);
                // Import is idempotent; if the process dies between these two commits it safely replays.
                await session.MarkSuccessAsync(scope, work, date, clock.GetUtcNow(), result.ImportId, ct);
                Change(s => s with { Rows = s.Rows + (result.Replayed ? 0 : result.AppliedRows),
                    ProductsImported = s.ProductsImported + 1 });
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && productDeadline.IsCancellationRequested)
            {
                issue = "EXPLORER_PRODUCT_DEADLINE";
                await session.MarkFailureAsync(scope, work, issue, clock.GetUtcNow(), ct);
            }
            catch (ExplorerProviderFailure ex) when (ex.Code == "EXPLORER_EUREX_SOURCE_CHANGED")
            {
                await session.InvalidateDiscoveryAsync(scope, ct);
                issue = ex.Code;
                break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var code = FailureCode(ex);
                await session.MarkFailureAsync(scope, work, code, clock.GetUtcNow(), ct);
                issue = code;
                // A shared quota/cooldown is not a product problem: stop issuing requests for this cycle.
                if (ex is ExplorerProviderFailure failure && failure.Status == 429)
                {
                    await UpdateProgress(session, scope, date, ct);
                    break;
                }
            }
            await UpdateProgress(session, scope, date, ct);
        }
        return issue ?? (Snapshot().ProductsRetrying > 0 ? "EXPLORER_RETRY_PENDING" : null);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.ReferenceSyncEnabled) return;
        var delay = TimeSpan.FromSeconds(10);
        while (!stoppingToken.IsCancellationRequested)
        {
            Change(s => s with { NextDueUtc = clock.GetUtcNow() + delay });
            await trigger.WaitAsync(delay, stoppingToken);
            lock (stateLock)
            {
                queued = false;
                state = state with { Running = true, LastStartedUtc = clock.GetUtcNow(),
                    ProductsImported = 0, Rows = 0, LastProduct = null, NextDueUtc = null };
            }
            if (!await importGate.Slot.WaitAsync(0, stoppingToken))
            {
                Change(s => s with { Running = false, LastStatus = "Busy", LastReason = "CATALOG_IMPORT_BUSY", LastFinishedUtc = clock.GetUtcNow() });
                delay = TimeSpan.FromMinutes(1);
                continue;
            }
            string status = "Succeeded";
            string? reason = null;
            using var cycle = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            cycle.CancelAfter(TimeSpan.FromMinutes(20));
            try
            {
                reason = await RunCycle(cycle.Token);
                if (reason == "EXPLORER_SYNC_BUSY") status = "Busy";
                else if (reason is not null) status = Snapshot().ProductsImported > 0 || reason == "EXPLORER_RETRY_PENDING" ? "Partial" : "Failed";
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { status = "Stopped"; }
            catch (OperationCanceledException) { status = "Failed"; reason = "EXPLORER_SYNC_DEADLINE"; }
            catch (ExplorerProviderFailure ex) { status = "Failed"; reason = ex.Code; }
            catch (Exception ex) when (ex is ArgumentException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
            { status = "Failed"; reason = "EXPLORER_REFERENCE_SCHEMA"; }
            catch (Exception) { status = "Failed"; reason = "EXPLORER_REFERENCE_STORAGE"; }
            finally
            {
                importGate.Slot.Release();
                Change(s => s with { Running = false, LastFinishedUtc = clock.GetUtcNow(), LastStatus = status, LastReason = reason });
                if (reason is not null) log.LogWarning("Reference synchronization finished with {Status}: {Code}", status, reason);
            }
            // Short cycles drain the persistent backlog; normal discovery polling when caught up.
            // Retrying-only sets use the bounded interval too, so due retries are not stranded for hours.
            delay = Snapshot().ProductsPending > 0 || reason is not null
                ? TimeSpan.FromSeconds(settings.BacklogIntervalSeconds)
                : TimeSpan.FromMinutes(settings.SyncIntervalMinutes);
        }
    }
    public override void Dispose() { base.Dispose(); trigger.Dispose(); }
}
