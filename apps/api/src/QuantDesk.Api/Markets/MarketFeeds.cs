using System.Text.Json;
using Npgsql;
using QuantDesk.Modules.MarketIntelligence;

namespace QuantDesk.Api.Markets;

public sealed record FeedState(string Key, string Status, DateTimeOffset? LastAttemptUtc, DateTimeOffset? LastSuccessUtc, MarketSnapshot? Data);

// One persisted claim per feed and interval, including failed attempts. No HTTP request can initiate provider calls.
public sealed class MarketFeedCache(string connectionString)
{
    public async Task<bool> Claim(string key, Guid attempt, TimeSpan interval, CancellationToken ct, DateTimeOffset? slot = null)
    {
        await using var c = new NpgsqlConnection(connectionString);
        await c.OpenAsync(ct);
        // Persist every Alpha attempt (including failures) for the rolling quota. Old cache rows
        // also count during the transition from earlier versions. All claims share the same lock.
        await using var transaction = await c.BeginTransactionAsync(ct);
        if(key.StartsWith("alpha-",StringComparison.Ordinal)) {
            await using var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(6130599)",c,transaction);
            await gate.ExecuteNonQueryAsync(ct);
            await using var cleanup = new NpgsqlCommand("DELETE FROM qd_market.feed_cache WHERE feed_key LIKE 'quota-alpha-%' AND last_attempt_utc <= now()-interval '48 hours'",c,transaction);
            await cleanup.ExecuteNonQueryAsync(ct);
            await using var budget = new NpgsqlCommand("SELECT count(DISTINCT attempt_id) FROM qd_market.feed_cache WHERE (feed_key LIKE 'alpha-%' OR feed_key LIKE 'quota-alpha-%') AND last_attempt_utc > now()-interval '24 hours'",c,transaction);
            if(Convert.ToInt64(await budget.ExecuteScalarAsync(ct)) >= 23) { await transaction.CommitAsync(ct); return false; }
        }
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO qd_market.feed_cache(feed_key,attempt_id,last_attempt_utc,status)
            VALUES (@key,@attempt,now(),'Refreshing')
            ON CONFLICT(feed_key) DO UPDATE SET attempt_id=excluded.attempt_id,last_attempt_utc=now(),status='Refreshing'
            WHERE qd_market.feed_cache.last_attempt_utc <= now()-@interval
              AND (@slot IS NULL OR qd_market.feed_cache.last_attempt_utc < @slot)
            RETURNING 1
            """, c, transaction);
        cmd.Parameters.AddWithValue("key",key); cmd.Parameters.AddWithValue("attempt",attempt); cmd.Parameters.AddWithValue("interval",interval);
        cmd.Parameters.Add("slot",NpgsqlTypes.NpgsqlDbType.TimestampTz).Value = slot is null ? DBNull.Value : slot.Value.ToUniversalTime();
        var claimed = await cmd.ExecuteScalarAsync(ct) is not null;
        if(claimed && key.StartsWith("alpha-",StringComparison.Ordinal)) {
            await using var receipt = new NpgsqlCommand("INSERT INTO qd_market.feed_cache(feed_key,attempt_id,last_attempt_utc,status) VALUES (@key,@attempt,now(),'Refreshing')",c,transaction);
            receipt.Parameters.AddWithValue("key","quota-alpha-"+attempt.ToString("N")); receipt.Parameters.AddWithValue("attempt",attempt);
            await receipt.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return claimed;
    }
    public async Task Complete(string key, Guid attempt, MarketSnapshot? data, CancellationToken ct)
    {
        await using var c = new NpgsqlConnection(connectionString); await c.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE qd_market.feed_cache SET status=CASE WHEN @data IS NULL THEN 'Unavailable' ELSE 'Ready' END,
                payload=COALESCE(CAST(@data AS jsonb),payload),
                last_success_utc=CASE WHEN @data IS NULL THEN last_success_utc ELSE now() END
            WHERE feed_key=@key AND attempt_id=@attempt
            """,c);
        cmd.Parameters.AddWithValue("key",key); cmd.Parameters.AddWithValue("attempt",attempt);
        cmd.Parameters.Add("data",NpgsqlTypes.NpgsqlDbType.Text).Value = data is null ? DBNull.Value : JsonSerializer.Serialize(data,global::QuantDesk.Modules.MarketIntelligence.MarketData.Json);
        await cmd.ExecuteNonQueryAsync(ct);
    }
    public async Task<FeedState[]> Read(CancellationToken ct)
    {
        await using var c = new NpgsqlConnection(connectionString); await c.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT feed_key,status,last_attempt_utc,last_success_utc,(CASE WHEN (feed_key LIKE 'news-marketaux-%' OR feed_key='news-tunisia-import') THEN payload ELSE ((payload - 'news') || jsonb_build_object('news', '[]'::jsonb)) END)::text FROM qd_market.feed_cache WHERE feed_key LIKE 'alpha-%' OR feed_key LIKE 'coinbase-%' OR feed_key LIKE 'news-marketaux-%' OR feed_key='news-tunisia-import' OR feed_key IN ('authorized-import','bvmt-import') ORDER BY feed_key",c);
        await using var r = await cmd.ExecuteReaderAsync(ct); var result = new List<FeedState>();
        while(await r.ReadAsync(ct)) result.Add(new(r.GetString(0),r.GetString(1),new DateTimeOffset(r.GetDateTime(2)),
            r.IsDBNull(3)?null:new DateTimeOffset(r.GetDateTime(3)),r.IsDBNull(4)?null:JsonSerializer.Deserialize<MarketSnapshot>(r.GetString(4),global::QuantDesk.Modules.MarketIntelligence.MarketData.Json)));
        return result.ToArray();
    }
}

public sealed class MarketFeeds(IConfiguration config, MarketFeedCache cache, IHttpClientFactory clients, ILogger<MarketFeeds> log) : BackgroundService
{
    public sealed record Job(string Key, TimeSpan Interval, Func<CancellationToken,Task<MarketSnapshot>> Fetch, DateTimeOffset? Slot = null);
    static string Encode(string s) => Uri.EscapeDataString(s);
    static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    async Task<JsonDocument> Fetch(string url, CancellationToken ct)
    {
        using var client=clients.CreateClient("QuantDeskMarket");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("QuantDesk-MarketResearch/1.0");
        using var response=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        await using var source=await response.Content.ReadAsStreamAsync(ct); using var stream=new MemoryStream();
        var buffer=new byte[16384]; int n;
        while((n=await source.ReadAsync(buffer.AsMemory(),ct))!=0) { if(stream.Length+n>8_000_000) throw new FormatException("Provider response too large."); stream.Write(buffer,0,n); }
        stream.Position=0; return await JsonDocument.ParseAsync(stream,cancellationToken:ct);
    }
    IEnumerable<Job> Jobs()
    {
        // Explicit operator opt-in, only after verifying caching and display rights.
        var alpha=config["Market:AlphaVantageKey"];
        var now=DateTimeOffset.UtcNow;
        // Hourly completed candles; separate venue identity and no Alpha quota consumption.
        if(config.GetValue<bool>("Market:EnableCoinbaseCrypto"))
            foreach(var (symbol,name) in new[]{("BTC","Bitcoin"),("ETH","Ethereum"),("SOL","Solana")})
                yield return new("coinbase-"+symbol+"-1h",TimeSpan.FromHours(1),async ct=>{
                    var end=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-2).ToUnixTimeSeconds()/3600*3600);
                    using var doc=await Fetch("https://api.exchange.coinbase.com/products/"+symbol+"-USD/candles?granularity=3600&start="+Encode(end.AddHours(-240).ToString("O"))+"&end="+Encode(end.ToString("O")),ct);
                    return MarketRefresh.ParseCoinbase(doc.RootElement,symbol,name,end);
                });
        if(config.GetValue<bool>("Market:EnableAlphaVantage") && !string.IsNullOrWhiteSpace(alpha))
        {
            // 14 daily series + 3 crypto + 1 optional chain; weekly fundamental jobs use remaining shared rolling budget (23 attempts).
            foreach(var (symbol,name,kind,exchange,currency,sector) in new[]{
                ("AAPL","Apple","Equity","NASDAQ","USD","Technology"),("MSFT","Microsoft","Equity","NASDAQ","USD","Technology"),
                ("NVDA","NVIDIA","Equity","NASDAQ","USD","Technology"),("JPM","JPMorgan Chase","Equity","NYSE","USD","Financials"),
                ("SPY","SPDR S&P 500 ETF","ETF","NYSE ARCA","USD",""),("QQQ","Invesco QQQ ETF","ETF","NASDAQ","USD",""),
                ("EWJ","iShares MSCI Japan ETF","ETF","NYSE ARCA","USD",""),("GLD","SPDR Gold Shares ETF","ETF","NYSE ARCA","USD",""),
                ("SHOP.TRT","Shopify","Equity","TSX","CAD","Technology"),("MBG.DEX","Mercedes-Benz Group","Equity","XETRA","EUR","Consumer discretionary"),
                ("RELIANCE.BSE","Reliance Industries","Equity","BSE","INR","Diversified"),("600104.SHH","SAIC Motor","Equity","SSE","CNY","Consumer discretionary")})
                {
                var slot=MarketRefresh.LatestSlot(exchange,now);
                yield return new("alpha-"+symbol,TimeSpan.FromHours(1),async ct=>{
                    using var doc=await Fetch("https://www.alphavantage.co/query?function=TIME_SERIES_DAILY&symbol="+symbol+"&outputsize=compact&apikey="+Encode(alpha),ct);
                    var snapshot=global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseDaily(doc.RootElement,exchange,symbol,name,currency,kind,"Time Series (Daily)");
                    return snapshot with {Series=snapshot.Series.Select(s=>s with {Sector=sector.Length==0?null:sector,Bars=s.Bars.Where(b=>b.Date<=MarketRefresh.SessionDate(exchange,slot)).ToArray()}).ToArray()};
                },slot);
                }
            foreach(var pair in new[]{("EUR","USD"),("USD","TND")})
                {
                var slot=MarketRefresh.LatestSlot("FX",now);
                yield return new("alpha-fx-"+pair.Item1+pair.Item2,TimeSpan.FromHours(1),async ct=>{
                    using var doc=await Fetch("https://www.alphavantage.co/query?function=FX_DAILY&from_symbol="+pair.Item1+"&to_symbol="+pair.Item2+"&outputsize=compact&apikey="+Encode(alpha),ct);
                    var data=global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseDaily(doc.RootElement,"FX",pair.Item1+"/"+pair.Item2,pair.Item1+" / "+pair.Item2,pair.Item2,"FX","Time Series FX (Daily)");
                    return data with {Series=data.Series.Select(s=>s with {Region=pair.Item2=="TND"?"Tunisia":s.Region,Bars=s.Bars.Where(b=>b.Date<=MarketRefresh.SessionDate("FX",slot)).ToArray()}).ToArray()};
                },slot);
                }
            if(config.GetValue<bool>("Market:EnableCrypto") && !config.GetValue<bool>("Market:EnableCoinbaseCrypto"))
                foreach(var (symbol,name) in new[]{("BTC","Bitcoin"),("ETH","Ethereum"),("SOL","Solana")})
                    yield return new("alpha-crypto-"+symbol,TimeSpan.FromHours(26),async ct=>{
                        using var doc=await Fetch("https://www.alphavantage.co/query?function=DIGITAL_CURRENCY_DAILY&symbol="+symbol+"&market=USD&apikey="+Encode(alpha),ct);
                        return MarketResearchData.ParseCrypto(doc.RootElement,symbol,name,Today);
                    });
            if(config.GetValue<bool>("Market:EnablePremiumOptions"))
                yield return new("alpha-options-AAPL",TimeSpan.FromHours(26),async ct=>{
                    using var doc=await Fetch("https://www.alphavantage.co/query?function=HISTORICAL_OPTIONS&symbol=AAPL&apikey="+Encode(alpha),ct);
                    return global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseOptions(doc.RootElement,"AAPL");
                });
            if(config.GetValue<bool>("Market:EnableFundamentals"))
                foreach(var (symbol,exchange) in new[]{("AAPL","NASDAQ"),("MSFT","NASDAQ"),("NVDA","NASDAQ"),("JPM","NYSE")})
                    foreach(var function in new[]{"OVERVIEW","INCOME_STATEMENT","BALANCE_SHEET","CASH_FLOW"})
                        yield return new("alpha-fund-"+symbol+"-"+function,TimeSpan.FromDays(7),async ct=>{
                            using var doc=await Fetch("https://www.alphavantage.co/query?function="+function+"&symbol="+symbol+"&apikey="+Encode(alpha),ct);
                            return MarketResearchData.ParseFundamentals(doc.RootElement,symbol,exchange,function,Today);
                        });
        }
        var bvmt=config["Market:BvmtImportPath"];
        if(!string.IsNullOrWhiteSpace(bvmt)) yield return new("bvmt-import",TimeSpan.FromMinutes(2),async ct=>{
            var file=new FileInfo(bvmt); if(!file.Exists || file.Length>8_000_000) throw new FormatException("BVMT import missing or too large.");
            await using var stream=file.OpenRead();
            var imported=await JsonSerializer.DeserializeAsync<MarketSnapshot>(stream,global::QuantDesk.Modules.MarketIntelligence.MarketData.Json,ct) ?? throw new FormatException("Empty import.");
            return MarketResearchData.ValidateBvmt(imported,Today);
        });
        var path=config["Market:AuthorizedImportPath"];
        if(!string.IsNullOrWhiteSpace(path)) yield return new("authorized-import",TimeSpan.FromMinutes(2),async ct=>{
            var file=new FileInfo(path); if(!file.Exists || file.Length>8_000_000) throw new FormatException("Import missing or too large.");
            await using var stream=file.OpenRead();
            var imported=await JsonSerializer.DeserializeAsync<MarketSnapshot>(stream,global::QuantDesk.Modules.MarketIntelligence.MarketData.Json,ct) ?? throw new FormatException("Empty import.");
            return imported with { News = [] };
        });
        // News is separately opt-in; no Alpha quota consumption and no client-triggered requests.
        var newsToken=config["Market:MarketauxToken"];
        if(config.GetValue<bool>("Market:EnableMarketauxNews") && !string.IsNullOrWhiteSpace(newsToken))
            foreach(var (suffix,region,filter) in new[]{("global","Worldwide",""),("tn","Tunisia","&countries=tn")})
                yield return new("news-marketaux-"+suffix,TimeSpan.FromHours(6),async ct=>{
                    using var doc=await Fetch("https://api.marketaux.com/v1/news/all?limit=3"+filter+"&api_token="+Encode(newsToken),ct);
                    var news=global::QuantDesk.Modules.MarketIntelligence.MarketData.ParseMarketaux(doc.RootElement,region);
                    return news with {News=news.News.Where(n=>n.Timestamp<=DateTimeOffset.UtcNow).ToArray()};
                });
        var newsPath=config["Market:TunisiaNewsImportPath"];
        if(!string.IsNullOrWhiteSpace(newsPath)) yield return new("news-tunisia-import",TimeSpan.FromMinutes(2),async ct=>{
            var file=new FileInfo(newsPath); if(!file.Exists || file.Length>2_000_000) throw new FormatException("News import missing or too large.");
            await using var stream=file.OpenRead();
            var items=await JsonSerializer.DeserializeAsync<MarketArticle[]>(stream,global::QuantDesk.Modules.MarketIntelligence.MarketData.Json,ct) ?? throw new FormatException("Empty news import.");
            if(items.Any(n=>n is null || n.Region!="Tunisia" || n.Timestamp>DateTimeOffset.UtcNow)) throw new FormatException("Invalid Tunisia news import.");
            return MarketSnapshot.Empty with {News=items.DistinctBy(n=>n.Url).ToArray()};
        });
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Disabled by default, including all test hosts. No migration or provider dependency during startup.
        while(!stoppingToken.IsCancellationRequested)
        {
            foreach(var job in Jobs())
            {
                if(stoppingToken.IsCancellationRequested) break;
                var attempt=Guid.NewGuid();
                try
                {
                    if(!await cache.Claim(job.Key,attempt,job.Interval,stoppingToken,job.Slot)) continue;
                    MarketSnapshot? data=null;
                    try { using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken); timeout.CancelAfter(TimeSpan.FromSeconds(30)); data=global::QuantDesk.Modules.MarketIntelligence.MarketData.Validate(await job.Fetch(timeout.Token),Today); }
                    catch(Exception ex) when(!stoppingToken.IsCancellationRequested) { log.LogWarning("Market feed {Feed} failed ({Type}); keeping prior permitted cache.",job.Key,ex.GetType().Name); }
                    await cache.Complete(job.Key,attempt,data,stoppingToken);
                    // Pace external calls; no automatic retries that exhaust quotas.
                    await Task.Delay(TimeSpan.FromSeconds(15),stoppingToken);
                }
                catch(Exception ex) when(!stoppingToken.IsCancellationRequested) { log.LogWarning("Market feed cache {Feed} unavailable ({Type}).",job.Key,ex.GetType().Name); }
            }
            await Task.Delay(TimeSpan.FromMinutes(1),stoppingToken);
        }
    }
}

public static class MarketEndpoints
{
    public static void AddMarketIntelligence(this IServiceCollection services,string connectionString)
    {
        services.AddSingleton(new MarketFeedCache(connectionString));
        // Suppress standard HTTP client URL logging: provider credentials appear in query strings.
        services.AddHttpClient("QuantDeskMarket",c=>c.Timeout=TimeSpan.FromSeconds(30)).RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false});
        services.AddHostedService<MarketFeeds>();
    }
    static bool Visible(string key, IConfiguration config) => key switch
    {
        var k when k.StartsWith("alpha-crypto-",StringComparison.Ordinal) => config.GetValue<bool>("Market:EnableAlphaVantage") && config.GetValue<bool>("Market:EnableCrypto") && !string.IsNullOrWhiteSpace(config["Market:AlphaVantageKey"]),
        var k when k.StartsWith("alpha-fund-",StringComparison.Ordinal) => config.GetValue<bool>("Market:EnableAlphaVantage") && config.GetValue<bool>("Market:EnableFundamentals") && !string.IsNullOrWhiteSpace(config["Market:AlphaVantageKey"]),
        var k when k.StartsWith("coinbase-",StringComparison.Ordinal) => config.GetValue<bool>("Market:EnableCoinbaseCrypto"),
        var k when k.StartsWith("news-marketaux-",StringComparison.Ordinal) => config.GetValue<bool>("Market:EnableMarketauxNews") && !string.IsNullOrWhiteSpace(config["Market:MarketauxToken"]),
        "news-tunisia-import" => !string.IsNullOrWhiteSpace(config["Market:TunisiaNewsImportPath"]),
        "bvmt-import" => !string.IsNullOrWhiteSpace(config["Market:BvmtImportPath"]),
        var k when k.StartsWith("alpha-options-",StringComparison.Ordinal) => config.GetValue<bool>("Market:EnableAlphaVantage") && config.GetValue<bool>("Market:EnablePremiumOptions") && !string.IsNullOrWhiteSpace(config["Market:AlphaVantageKey"]),
        var k when k.StartsWith("alpha-",StringComparison.Ordinal) => config.GetValue<bool>("Market:EnableAlphaVantage") && !string.IsNullOrWhiteSpace(config["Market:AlphaVantageKey"]),
        "authorized-import" => !string.IsNullOrWhiteSpace(config["Market:AuthorizedImportPath"]),
        _ => false
    };
    public static void MapMarketIntelligence(this WebApplication app)
    {
        app.MapGet("/api/markets/overview",async (MarketFeedCache cache,IConfiguration config,CancellationToken ct)=>{
            try { return Results.Ok((await cache.Read(ct)).Where(f => Visible(f.Key, config)).ToArray()); }
            catch(NpgsqlException) { return Results.Problem("Market cache unavailable. Apply the Market Intelligence migration and check PostgreSQL.",statusCode:503); }
        }).RequireAuthorization();
    }
}
