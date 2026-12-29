using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Domain.Entities;
using QuantDesk.Modules.MarketData.Infrastructure.Adapters;
using QuantDesk.Modules.MarketData.Infrastructure.Persistence;

namespace QuantDesk.UnitTests.MarketData;

public sealed class MarketDataPhase1Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "quantdesk-m01-" + Guid.NewGuid().ToString("N"));
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 28, 13, 0, 0, TimeSpan.Zero));
    private readonly MemoryIndex _index = new();
    private MarketDataSettings Settings => new() { ArchiveRoot = _root, SparceroApiKey = "fixture", DeutscheBoerseTermsAccepted = true };
    private TradeDay Day => TradeDay.Create("XETR", "DE0007164600", new(2026, 12, 15));
    private ZipTradeArchiveStore Store => new(Settings, _index);
    private ProviderDay Data(TradeDay day, string provider = "sparcero", DayCoverage coverage = DayCoverage.Snapshot)
        => new(provider, day, coverage, _clock.GetUtcNow(), new[]
        {
            new MarketTrade(provider, "trade-1", day.Venue, "XETA", day.Isin, "EUR", 183.48m, 205m,
                new DateTimeOffset(day.Date.ToDateTime(new TimeOnly(9, 30)), TimeSpan.Zero), _clock.GetUtcNow(), null, null)
        }, provider == "sparcero" ? "Market data by Sparcero" : "Deutsche Börse delayed market data");

    [Fact]
    public void IdentityRejectsInvalidIsinAndTraversal()
    {
        Assert.Equal("XETR:DE0007164600:2026-12-15", Day.Key);
        Assert.Throws<ArgumentException>(() => TradeDay.Create("XETR", "DE0007164601", Day.Date));
        Assert.Throws<ArgumentException>(() => TradeDay.Create("../X", Day.Isin, Day.Date));
    }

    [Fact]
    public void SparceroParserSortsAndDeduplicatesNumericStrings()
    {
        const string l1 = """{"tradeId":"b","venue":"XETA","operatingVenue":"XETR","volume":"2","price":"183.48","currency":"EUR","isin":"DE0007164600","tradingDateTime":1797318001.539374}""";
        const string l2 = """{"tradeId":"a","venue":"XETA","operatingVenue":"XETR","volume":1,"price":184,"currency":"EUR","isin":"DE0007164600","tradingDateTime":1797318000.01}""";
        var rows = SparceroTradeProvider.Parse(Encoding.UTF8.GetBytes(l1 + "\n" + l2 + "\n" + l1), Day, _clock.GetUtcNow(), 10);
        Assert.Equal(new[] { "a", "b" }, rows.Select(r => r.TradeId));
        Assert.Equal(183.48m, rows[1].Price);
        Assert.Equal(5393740L, rows[1].EventTimeUtc.Ticks % TimeSpan.TicksPerSecond);
    }

    [Fact]
    public void SparceroRejectsNoDataAndWrongInstrument()
    {
        Assert.Throws<ProviderFailure>(() => SparceroTradeProvider.Parse([], Day, _clock.GetUtcNow(), 10));
        var wrong = """{"tradeId":"b","venue":"XETA","operatingVenue":"XETR","volume":2,"price":183.48,"currency":"EUR","isin":"WRONG","tradingDateTime":1797318001}""";
        Assert.Throws<ProviderFailure>(() => SparceroTradeProvider.Parse(Encoding.UTF8.GetBytes(wrong), Day, _clock.GetUtcNow(), 10));
    }

    [Fact]
    public async Task SparceroClientUsesBearerAndAcknowledgesIncompleteHeader()
    {
        var handler = new StubHandler(request =>
        {
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("fixture", request.Headers.Authorization.Parameter);
            Assert.Contains("date=2026-12-15", request.RequestUri!.Query);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                """{"tradeId":"b","venue":"XETA","operatingVenue":"XETR","volume":2,"price":183.48,"currency":"EUR","isin":"DE0007164600","tradingDateTime":1797318001}""") };
            response.Headers.Add("X-Incomplete", "true");
            return response;
        });
        using var client = new HttpClient(handler);
        var provider = new SparceroTradeProvider(client, Settings, _clock);
        var result = await provider.FetchAsync(Day, default);
        Assert.Equal(DayCoverage.Partial, result.Coverage);
        Assert.Single(result.Trades);
    }

    [Fact]
    public void DirectListingFiltersDateAndRejectsPathTraversal()
    {
        var raw = """{"CurrentFiles":["DETR-posttrade-2026-12-15T12_00.json.gz","DETR-posttrade-2026-12-15T12_01.json.gz","DETR-posttrade-2026-12-14T12_00.json.gz","DETR-posttrade-2026-12-15-../bad.json.gz"]}""";
        var (files, daily) = DeutscheBoerseTradeProvider.SelectFiles(Encoding.UTF8.GetBytes(raw), "DETR-posttrade", Day.Date, 1);
        Assert.False(daily);
        Assert.Equal("DETR-posttrade-2026-12-15T12_01.json.gz", Assert.Single(files));
    }

    [Fact]
    public void DirectParserUsesSourceIdAndFiltersOtherInstruments()
    {
        var raw = """
        {"instrumentIdentificationCode":"DE0007164600","price":"183.5","quantity":2,"priceCurrency":"EUR","tradingDateAndTime":"2026-12-15T10:00:00.001Z","venueOfExecution":"XETR","transactionIdentificationCode":"source-1","flags":"TEST"}
        {"instrumentIdentificationCode":"OTHER"}
        """;
        var r = Assert.Single(DeutscheBoerseTradeProvider.Parse(Encoding.UTF8.GetBytes(raw), Day, _clock.GetUtcNow(), 10));
        Assert.Equal("source-1", r.TradeId);
        Assert.Equal("deutsche-boerse", r.Provider);
        Assert.Equal(183.5m, r.Price);
    }

    [Fact]
    public void DirectListingSamplesAcrossDayAndRetainsNewestFile()
    {
        var names = Enumerable.Range(0, 24)
            .Select(hour => $"DETR-posttrade-2026-12-15T{hour:D2}_00.json.gz").ToArray();
        var raw = System.Text.Json.JsonSerializer.Serialize(new { CurrentFiles = names.Reverse() });
        var (files, daily) = DeutscheBoerseTradeProvider.SelectFiles(Encoding.UTF8.GetBytes(raw),
            "DETR-posttrade", Day.Date, 5);

        Assert.False(daily);
        Assert.Equal(new[] { names[4], names[9], names[14], names[19], names[23] }, files);
    }

    [Fact]
    public void DirectParserTruncatesNanosecondsToCanonicalTicks()
    {
        // Synthetic trade, matching the live wire timestamp precision.
        const string raw = """
        {"instrumentIdentificationCode":"DE0007164600","price":"183.5","quantity":2,"priceCurrency":"EUR","tradingDateAndTime":"2026-12-15T09:59:00.078594392Z","venueOfExecution":"XETA","transactionIdentificationCode":"nanoseconds-fixture"}
        """;
        var r = Assert.Single(DeutscheBoerseTradeProvider.Parse(Encoding.UTF8.GetBytes(raw), Day,
            _clock.GetUtcNow(), 10));
        Assert.Equal(785943L, r.EventTimeUtc.Ticks % TimeSpan.TicksPerSecond);
        Assert.Equal(TimeSpan.Zero, r.EventTimeUtc.Offset);
    }

    [Fact]
    public async Task DirectClientFindsIntradaySampleEvenWhenLatestFilesAreEmpty()
    {
        var day = TradeDay.Create("XETR", Day.Isin, new(2026, 12, 23));
        var names = Enumerable.Range(0, 24)
            .Select(hour => $"DETR-posttrade-2026-12-23T{hour:D2}_00.json.gz").ToArray();
        var downloads = new List<string>();
        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/DETR-posttrade")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { CurrentFiles = names.Reverse() }))
                };
            var name = path.Split('/').Last();
            downloads.Add(name);
            const string trade = """
            {"instrumentIdentificationCode":"DE0007164600","price":183.5,"quantity":2,"priceCurrency":"EUR","tradingDateAndTime":"2026-12-23T09:00:00.078594392Z","venueOfExecution":"XETA","transactionIdentificationCode":"intraday-fixture"}
            """;
            using var compressed = new MemoryStream();
            using (var gzip = new GZipStream(compressed, CompressionMode.Compress, leaveOpen: true))
            {
                gzip.Write(Encoding.UTF8.GetBytes(name == names[9] ? trade : "\n"));
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(compressed.ToArray())
            };
        });
        using var client = new HttpClient(handler);
        var provider = new DeutscheBoerseTradeProvider(client, Settings, _clock);

        var result = await provider.FetchAsync(day, default);

        Assert.Equal(DayCoverage.Partial, result.Coverage);
        Assert.Equal("intraday-fixture", Assert.Single(result.Trades).TradeId);
        Assert.Equal(5, downloads.Count);
        Assert.Contains(names[23], downloads);
        Assert.Contains(names[9], downloads);
    }

    [Fact]
    public async Task DirectDailyStreamsPastMinuteBudgetAndKeepsOnlyTargetInstrument()
    {
        var day = TradeDay.Create("XETR", Day.Isin, new(2026, 12, 23));
        const string daily = "DETR-posttrade-daily-2026-12-23.json.gz";
        const string other = """{"instrumentIdentificationCode":"OTHER"}""";
        const string target = """
        {"instrumentIdentificationCode":"DE0007164600","price":183.5,"quantity":2,"priceCurrency":"EUR","tradingDateAndTime":"2026-12-23T09:00:00.078594392Z","venueOfExecution":"XETA","transactionIdentificationCode":"daily-stream-fixture"}
        """;
        // Include lines spanning the streaming-buffer boundary, CRLF,
        // and a last record without trailing newline.
        var raw = string.Join("\r\n", Enumerable.Repeat(other, 4000).Append(target));
        // Compression ratios vary by runtime and encoder. Measure the exact
        // fixture bytes instead of assuming the GZIP fits a fixed 1 KiB limit.
        using var compressedFixture = Gzip(raw);
        var compressedBytes = await compressedFixture.ReadAsByteArrayAsync();
        var settings = Settings;
        settings.MaxResponseBytes = Math.Max(1024, compressedBytes.Length + 1024);
        Assert.True(compressedBytes.Length < settings.MaxResponseBytes);
        Assert.True(Encoding.UTF8.GetByteCount(raw) > settings.MaxResponseBytes);
        var downloads = new List<string>();
        var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/DETR-posttrade")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { CurrentFiles = new[] { daily } }))
                };
            var name = request.RequestUri.AbsolutePath.Split('/').Last();
            downloads.Add(name);
            Assert.Equal(daily, name);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(compressedBytes) };
        });
        using var client = new HttpClient(handler);
        var provider = new DeutscheBoerseTradeProvider(client, settings, _clock);

        // No minute fallback here: this test isolates the successful daily
        // streaming path. Report the provider rejection code if it fails.
        ProviderDay? result = null;
        var exception = await Record.ExceptionAsync(async () => { result = await provider.FetchAsync(day, default); });
        Assert.True(exception is null, exception is ProviderFailure failure
            ? $"Daily streaming rejected: {failure.Code}" : exception?.ToString());
        Assert.NotNull(result);

        Assert.Equal(DayCoverage.Snapshot, result.Coverage);
        Assert.Equal("daily-stream-fixture", Assert.Single(result.Trades).TradeId);
        Assert.Equal(daily, Assert.Single(downloads));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectRejectedDailyFallsBackWithoutMixingDailyAndMinuteRows(bool malformedDaily)
    {
        var day = TradeDay.Create("XETR", Day.Isin, new(2026, 12, 23));
        const string daily = "DETR-posttrade-daily-2026-12-23.json.gz";
        const string minute = "DETR-posttrade-2026-12-23T09_00.json.gz";
        const string target = """
        {"instrumentIdentificationCode":"DE0007164600","price":183.5,"quantity":2,"priceCurrency":"EUR","tradingDateAndTime":"2026-12-23T09:00:00.078594392Z","venueOfExecution":"XETA","transactionIdentificationCode":"minute-fixture"}
        """;
        // Put a target record at the beginning, then exceed the work budget
        // in a subsequent chunk. That daily attempt may not publish any rows.
        var raw = target.Replace("minute-fixture", "discarded-daily-fixture") + "\n" +
            (malformedDaily ? "{" :
                string.Join("\n", Enumerable.Repeat("""{"instrumentIdentificationCode":"OTHER"}""", 4000)));
        var settings = Settings;
        settings.DirectMaxDailyDecompressedBytes = 65536;
        var downloads = new List<string>();
        var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/DETR-posttrade")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { CurrentFiles = new[] { daily, minute } }))
                };
            var name = request.RequestUri.AbsolutePath.Split('/').Last();
            downloads.Add(name);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = Gzip(name == daily ? raw : target) };
        });
        using var client = new HttpClient(handler);
        var provider = new DeutscheBoerseTradeProvider(client, settings, _clock);

        var result = await provider.FetchAsync(day, default);

        Assert.Equal(DayCoverage.Partial, result.Coverage);
        Assert.Equal("minute-fixture", Assert.Single(result.Trades).TradeId);
        Assert.Equal(new[] { daily, minute }, downloads);
    }

    [Fact]
    public async Task DirectDailyRejectsAnOversizedLineWhenNoMinuteFallbackExists()
    {
        var day = TradeDay.Create("XETR", Day.Isin, new(2026, 12, 23));
        const string daily = "DETR-posttrade-daily-2026-12-23.json.gz";
        var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/DETR-posttrade")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { CurrentFiles = new[] { daily } }))
                };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = Gzip(new string(' ', 65 * 1024)) };
        });
        using var client = new HttpClient(handler);
        var provider = new DeutscheBoerseTradeProvider(client, Settings, _clock);
        var error = await Assert.ThrowsAsync<ProviderFailure>(() => provider.FetchAsync(day, default));
        Assert.Equal("LINE_LIMIT", error.Code);
    }

    [Fact]
    public async Task DirectDailyZeroQuantityIsCountedAndExcludedAcrossGzipMembers()
    {
        var day = TradeDay.Create("XETR", Day.Isin, new(2026, 12, 23));
        const string daily = "DETR-posttrade-daily-2026-12-23.json.gz";
        using var first = Gzip(DirectRecord(day, "positive-1", 2) + "\n");
        using var second = Gzip(DirectRecord(day, "zero", 0) + "\n" + DirectRecord(day, "positive-2", 3));
        var compressed = (await first.ReadAsByteArrayAsync())
            .Concat(await second.ReadAsByteArrayAsync()).ToArray();
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/api/DETR-posttrade"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { CurrentFiles = new[] { daily } }))
            }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(compressed) });
        using var client = new HttpClient(handler);
        var provider = new DeutscheBoerseTradeProvider(client, Settings, _clock);

        var result = await provider.FetchAsync(day, default);

        Assert.Equal(DayCoverage.Snapshot, result.Coverage);
        Assert.Equal(new[] { "positive-1", "positive-2" }, result.Trades.Select(t => t.TradeId));
        Assert.Equal<int?>(1, result.ExcludedZeroQuantityRecordCount);
        Assert.All(result.Trades, t => Assert.True(t.Quantity > 0));
        var archive = await Store.PublishAsync(result, default);
        Assert.Equal(2, archive.Index.Manifest.TradeCount);
        Assert.Equal<int?>(1, archive.Index.Manifest.ExcludedZeroQuantityRecordCount);
        var persistedIndex = System.Text.Json.JsonSerializer.Deserialize<ArchiveIndex>(
            System.Text.Json.JsonSerializer.Serialize(archive.Index));
        Assert.Equal(archive.Index, persistedIndex);
        var reread = await Store.ReadAsync(day, default);
        Assert.NotNull(reread);
        Assert.Equal(archive.Index, reread.Index);
        using var zip = new ZipArchive(new MemoryStream(reread.Bytes), ZipArchiveMode.Read);
        using var manifestStream = zip.GetEntry("manifest.json")!.Open();
        using var manifest = System.Text.Json.JsonDocument.Parse(manifestStream);
        Assert.Equal(1, manifest.RootElement.GetProperty("excludedZeroQuantityRecordCount").GetInt32());
    }

    [Fact]
    public async Task DirectEurexDailyExcludesExplicitPretradeMessagesAndArchivesPosttrades()
    {
        var day = TradeDay.Create("XEUR", "DE000F4EV1X9", new(2026, 12, 23));
        const string daily = "DEUR-posttrade-daily-2026-12-23.json.gz";
        const string minute = "DEUR-posttrade-2026-12-23T09_00.json.gz";
        var posttrades = Enumerable.Range(1, 5).Select(i =>
            DirectRecord(day, $"trade-{i}", 1).Replace("XETA", "XEUR")
                .Insert(1, "\"messageId\":\"posttrade\",")).ToArray();
        var raw = string.Join("\n", new[]
        {
            """{"messageId":"pretrade","sourceName":"EUR"}""",
            posttrades[0],
            """{"messageId":"pretrade","quantity":1,"transactionIdentificationCode":"unrelated"}""",
            posttrades[1], posttrades[2], posttrades[3], posttrades[4],
            // Even a pretrade carrying the requested ISIN is not an executed trade.
            posttrades[0].Replace("posttrade", "pretrade")
        });
        var downloads = new List<string>();
        var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/DEUR-posttrade")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { CurrentFiles = new[] { daily, minute } }))
                };
            var name = request.RequestUri.AbsolutePath.Split('/').Last();
            downloads.Add(name);
            Assert.Equal(daily, name);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = Gzip(raw) };
        });
        using var client = new HttpClient(handler);
        var provider = new DeutscheBoerseTradeProvider(client, Settings, _clock);
        var result = await provider.FetchAsync(day, default);

        Assert.Equal(daily, Assert.Single(downloads));
        Assert.Equal(DayCoverage.Snapshot, result.Coverage);
        Assert.Equal(5, result.Trades.Count);
        Assert.Equal<int?>(0, result.ExcludedZeroQuantityRecordCount);
        Assert.Equal<int?>(3, result.ExcludedSourcePretradeRecordCount);
        var archive = await Store.PublishAsync(result, default);
        Assert.Equal<int?>(3, archive.Index.Manifest.ExcludedSourcePretradeRecordCount);
        var persisted = System.Text.Json.JsonSerializer.Deserialize<ArchiveIndex>(
            System.Text.Json.JsonSerializer.Serialize(archive.Index));
        Assert.Equal(archive.Index, persisted);
        var reread = await Store.ReadAsync(day, default);
        Assert.NotNull(reread);
        Assert.Equal(archive.Index, reread.Index);
        using var zip = new ZipArchive(new MemoryStream(reread.Bytes), ZipArchiveMode.Read);
        using var stream = zip.GetEntry("manifest.json")!.Open();
        using var manifest = System.Text.Json.JsonDocument.Parse(stream);
        Assert.Equal(3, manifest.RootElement.GetProperty("excludedSourcePretradeRecordCount").GetInt32());
    }

    [Theory]
    [InlineData("""{"messageId":"posttrade","sourceName":"EUR"}""")]
    [InlineData("""{"messageId":"unknown","sourceName":"EUR"}""")]
    [InlineData("""{"sourceName":"EUR"}""")]
    [InlineData("""{"messageId":"PRETRADE","sourceName":"EUR"}""")]
    public void DirectParserStillRejectsUnidentifiedNonPretradeRecords(string raw)
    {
        var failure = Assert.Throws<ProviderFailure>(() => DeutscheBoerseTradeProvider.Parse(
            Encoding.UTF8.GetBytes(raw), Day, _clock.GetUtcNow(), 10));
        Assert.Equal("SCHEMA", failure.Code);
    }

    [Fact]
    public async Task ZeroOnlyDailyFallsBackAndDoesNotCarryDiscardedCounters()
    {
        var day = TradeDay.Create("XETR", Day.Isin, new(2026, 12, 23));
        const string daily = "DETR-posttrade-daily-2026-12-23.json.gz";
        const string minute = "DETR-posttrade-2026-12-23T09_00.json.gz";
        var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/api/DETR-posttrade"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { CurrentFiles = new[] { daily, minute } }))
            }
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = Gzip(request.RequestUri!.AbsolutePath.EndsWith(daily, StringComparison.Ordinal)
                    ? """{"messageId":"pretrade","sourceName":"EUR"}""" + "\n" + DirectRecord(day, "zero", 0)
                    : """{"messageId":"pretrade","sourceName":"EUR"}""" + "\n" +
                      """{"messageId":"pretrade","sourceName":"EUR"}""" + "\n" + DirectRecord(day, "positive-minute", 1))
            });
        using var client = new HttpClient(handler);
        var provider = new DeutscheBoerseTradeProvider(client, Settings, _clock);

        var result = await provider.FetchAsync(day, default);

        Assert.Equal(DayCoverage.Partial, result.Coverage);
        Assert.Equal("positive-minute", Assert.Single(result.Trades).TradeId);
        Assert.Equal<int?>(0, result.ExcludedZeroQuantityRecordCount);
        Assert.Equal<int?>(2, result.ExcludedSourcePretradeRecordCount);
    }

    [Theory]
    [InlineData(-1, "EUR")]
    [InlineData(0, "bad")]
    public void DirectParserStillRejectsNegativeQuantityAndInvalidZeroRecord(int quantity, string currency)
    {
        var raw = DirectRecord(Day, "invalid", quantity, currency);
        var failure = Assert.Throws<ProviderFailure>(() => DeutscheBoerseTradeProvider.Parse(
            Encoding.UTF8.GetBytes(raw), Day, _clock.GetUtcNow(), 10));
        Assert.Equal("INVALID_TRADE", failure.Code);
    }

    [Fact]
    public void DirectParserRejectsPositiveAndZeroQuantityWithSameId()
    {
        var raw = DirectRecord(Day, "same-id", 1) + "\n" + DirectRecord(Day, "same-id", 0);
        var failure = Assert.Throws<ProviderFailure>(() => DeutscheBoerseTradeProvider.Parse(
            Encoding.UTF8.GetBytes(raw), Day, _clock.GetUtcNow(), 10));
        Assert.Equal("CONFLICTING_TRADE_ID", failure.Code);
    }

    [Fact]
    public void SparceroStillRejectsZeroQuantity()
    {
        const string raw = """{"tradeId":"zero","venue":"XETA","operatingVenue":"XETR","volume":0,"price":184,"currency":"EUR","isin":"DE0007164600","tradingDateTime":1797318000.01}""";
        var failure = Assert.Throws<ProviderFailure>(() => SparceroTradeProvider.Parse(
            Encoding.UTF8.GetBytes(raw), Day, _clock.GetUtcNow(), 10));
        Assert.Equal("INVALID_TRADE", failure.Code);
    }

    [Theory]
    [InlineData("sparcero", 1)]
    [InlineData("deutsche-boerse", -1)]
    public async Task ArchiveRejectsInvalidExclusionMetadata(string provider, int count)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.PublishAsync(
            Data(Day, provider) with { ExcludedZeroQuantityRecordCount = count }, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => Store.PublishAsync(
            Data(Day, provider) with { ExcludedSourcePretradeRecordCount = count }, default));
    }

    private static string DirectRecord(TradeDay day, string id, int quantity, string currency = "EUR")
        => System.Text.Json.JsonSerializer.Serialize(new
        {
            instrumentIdentificationCode = day.Isin, price = 40.5m, quantity,
            priceCurrency = currency, tradingDateAndTime = $"{day.Date:yyyy-MM-dd}T09:00:00.078594392Z",
            venueOfExecution = "XETA", transactionIdentificationCode = id
        });

    private static ByteArrayContent Gzip(string text)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionMode.Compress, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes(text));
        return new ByteArrayContent(compressed.ToArray());
    }

    [Fact]
    public async Task ArchiveRoundTripsAndCorruptionIsNotServed()
    {
        var archive = await Store.PublishAsync(Data(Day), default);
        Assert.Null(archive.Index.Manifest.ExcludedZeroQuantityRecordCount);
        Assert.Null(archive.Index.Manifest.ExcludedSourcePretradeRecordCount);
        using (var zip = new ZipArchive(new MemoryStream(archive.Bytes), ZipArchiveMode.Read))
        using (var stream = zip.GetEntry("manifest.json")!.Open())
        using (var manifest = System.Text.Json.JsonDocument.Parse(stream))
        {
            Assert.False(manifest.RootElement.TryGetProperty("excludedZeroQuantityRecordCount", out _));
            Assert.False(manifest.RootElement.TryGetProperty("excludedSourcePretradeRecordCount", out _));
        }
        var reread = await Store.ReadAsync(Day, default);
        Assert.NotNull(reread);
        Assert.Equal(archive.Index, reread.Index);
        Assert.Equal(archive.Bytes, reread.Bytes);
        await File.WriteAllBytesAsync(Path.Combine(_root, archive.Index.RelativePath), [1, 2, 3]);
        Assert.Null(await Store.ReadAsync(Day, default));
    }

    [Fact]
    public async Task ConcurrentMissesAcquireOnce()
    {
        var primary = new StubProvider("sparcero", async d => { await Task.Delay(30); return Data(d); });
        var reader = new MarketTradeReader(Store, [primary], Settings, _clock);
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => reader.GetOrAcquireAsync(Day, default)));
        Assert.Equal(1, primary.Calls);
        Assert.Single(results, r => r.Status == "acquired");
        Assert.All(results, r => Assert.NotNull(r.Archive));
    }

    [Fact]
    public async Task ClassifiedFailureFallsBackWithoutMergingSources()
    {
        var primary = new StubProvider("sparcero", _ => Task.FromException<ProviderDay>(new ProviderFailure("AUTH")));
        var secondary = new StubProvider("deutsche-boerse", d => Task.FromResult(Data(d, "deutsche-boerse")));
        var reader = new MarketTradeReader(Store, [primary, secondary], Settings, _clock);
        var r = await reader.GetOrAcquireAsync(Day, default);
        Assert.Equal("acquired", r.Status);
        Assert.Equal("deutsche-boerse", r.Archive!.Index.Manifest.Provider);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(1, secondary.Calls);
    }

    [Fact]
    public async Task PartialPrimaryUsesCompleteSecondary()
    {
        var primary = new StubProvider("sparcero", d => Task.FromResult(Data(d, coverage: DayCoverage.Partial)));
        var secondary = new StubProvider("deutsche-boerse", d => Task.FromResult(Data(d, "deutsche-boerse")));
        var reader = new MarketTradeReader(Store, [primary, secondary], Settings, _clock);
        var r = await reader.GetOrAcquireAsync(Day, default);
        Assert.Equal("deutsche-boerse", r.Archive!.Index.Manifest.Provider);
        Assert.Equal(DayCoverage.Snapshot, r.Archive.Index.Manifest.Coverage);
    }

    [Fact]
    public async Task CurrentDaySnapshotAvoidsSecondaryWhenStillInProgress()
    {
        var today = TradeDay.Create(Day.Venue, Day.Isin, new(2026, 12, 28));
        var primary = new StubProvider("sparcero", d => Task.FromResult(Data(d, coverage: DayCoverage.InProgress)));
        var secondary = new StubProvider("deutsche-boerse", d => Task.FromResult(Data(d, "deutsche-boerse")));
        var reader = new MarketTradeReader(Store, [primary, secondary], Settings, _clock);
        var r = await reader.GetOrAcquireAsync(today, default);
        Assert.Equal(DayCoverage.InProgress, r.Archive!.Index.Manifest.Coverage);
        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public async Task OutsideOneMonthDoesNotCallProvider()
    {
        var old = TradeDay.Create(Day.Venue, Day.Isin, new(2026, 10, 1));
        var provider = new StubProvider("sparcero", d => Task.FromResult(Data(d)));
        var reader = new MarketTradeReader(Store, [provider], Settings, _clock);
        var r = await reader.GetOrAcquireAsync(old, default);
        Assert.Equal("OUTSIDE_BACKFILL_WINDOW", r.Reason);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task BothProvidersUnavailableDoesNotPublishEmptyArchive()
    {
        var primary = new StubProvider("sparcero", _ => Task.FromException<ProviderDay>(new ProviderFailure("NO_DATA")));
        var secondary = new StubProvider("deutsche-boerse", _ => Task.FromException<ProviderDay>(new ProviderFailure("NO_FILE")));
        var reader = new MarketTradeReader(Store, [primary, secondary], Settings, _clock);
        var result = await reader.GetOrAcquireAsync(Day, default);
        Assert.Equal("unavailable", result.Status);
        Assert.Null(result.Archive);
        Assert.Null(await Store.ReadAsync(Day, default));
    }

    [Fact]
    public async Task BackfillPreservesOrderedPerDayOutcomes()
    {
        var primary = new StubProvider("sparcero", d => Task.FromResult(Data(d)));
        var reader = new MarketTradeReader(Store, [primary], Settings, _clock);
        var results = await reader.BackfillAsync(Day.Venue, Day.Isin, Day.Date, Day.Date.AddDays(2), default);
        Assert.Equal(new[] { Day.Date, Day.Date.AddDays(1), Day.Date.AddDays(2) }, results.Select(d => d.Date));
        Assert.All(results, d => Assert.Equal("acquired", d.Status));
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private sealed class FixedClock(DateTimeOffset time) : TimeProvider { public override DateTimeOffset GetUtcNow() => time; }
    private sealed class MemoryIndex : IArchiveIndex
    {
        private readonly ConcurrentDictionary<TradeDay, ArchiveIndex> _values = new();
        public Task<ArchiveIndex?> ReadAsync(TradeDay day, CancellationToken ct) => Task.FromResult(_values.TryGetValue(day, out var value) ? value : null);
        public Task WriteAsync(TradeDay day, ArchiveIndex index, CancellationToken ct) { _values[day] = index; return Task.CompletedTask; }
    }
    private sealed class StubProvider(string name, Func<TradeDay, Task<ProviderDay>> run) : ITradeDayProvider
    {
        private int _calls;
        public int Calls => _calls;
        public string Name => name;
        public bool Supports(TradeDay day, DateTimeOffset now) => true;
        public Task<ProviderDay> FetchAsync(TradeDay day, CancellationToken ct) { Interlocked.Increment(ref _calls); return run(day); }
    }
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> run) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(run(request));
    }
}
