using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Infrastructure.Persistence;

public sealed class PostgresMarketCatalogStore(string connectionString) : IMarketCatalogStore
{
    private static void Add(NpgsqlCommand command, string name, NpgsqlDbType type, object? value)
        => command.Parameters.AddWithValue(name, type, value ?? DBNull.Value);
    private static string? NullableText(NpgsqlDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
    private static T? NullableValue<T>(NpgsqlDataReader reader, int i) where T : struct
        => reader.IsDBNull(i) ? null : reader.GetFieldValue<T>(i);
    private const string ListingColumns = """
        venue, isin, listing_id, name, symbol, kind, currency, status, product_code, underlying_isin,
        expiry, strike, option_right, contract_multiplier, source_as_of, source, import_id
        """;
    private static ReferenceListing ReadListing(NpgsqlDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), NullableText(r,4), r.GetString(5),
        r.GetString(6), r.GetString(7), NullableText(r,8), NullableText(r,9), NullableValue<DateOnly>(r,10),
        NullableValue<decimal>(r,11), NullableText(r,12), NullableValue<decimal>(r,13),
        r.GetFieldValue<DateOnly>(14), r.GetString(15), r.GetGuid(16));

    public async Task<CatalogImportResult> ImportAsync(CatalogImportBatch batch, CancellationToken ct)
    {
        var count = batch.Instruments.Count + batch.Days.Count;
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        // One transaction across replicas; no partly applied batches or same-day write races.
        await using (var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(8704210203::bigint)", connection, tx))
            await gate.ExecuteNonQueryAsync(ct);
        await using var insert = new NpgsqlCommand("""
            INSERT INTO market_data.catalog_import_batch
                (id, source, source_as_of, source_reference, sha256, input_rows, applied_rows)
            VALUES (@id,@source,@asof,@reference,@sha,@count,0)
            ON CONFLICT (source, source_as_of, sha256) DO NOTHING RETURNING id
            """, connection, tx);
        Add(insert,"id",NpgsqlDbType.Uuid,id);
        Add(insert,"source",NpgsqlDbType.Text,batch.Source);
        Add(insert,"asof",NpgsqlDbType.Date,batch.SourceAsOf);
        Add(insert,"reference",NpgsqlDbType.Text,batch.SourceReference);
        Add(insert,"sha",NpgsqlDbType.Text,batch.Sha256);
        Add(insert,"count",NpgsqlDbType.Integer,count);
        if (await insert.ExecuteScalarAsync(ct) is null)
        {
            await using var read = new NpgsqlCommand("""
                SELECT id,input_rows,applied_rows FROM market_data.catalog_import_batch
                WHERE source=@source AND source_as_of=@asof AND sha256=@sha
                """, connection, tx);
            Add(read,"source",NpgsqlDbType.Text,batch.Source);
            Add(read,"asof",NpgsqlDbType.Date,batch.SourceAsOf);
            Add(read,"sha",NpgsqlDbType.Text,batch.Sha256);
            CatalogImportResult replay;
            await using (var r = await read.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Catalog import index missing.");
                replay = new(r.GetGuid(0),batch.Source,batch.SourceAsOf,batch.Sha256,r.GetInt32(1),r.GetInt32(2),true);
            }
            await tx.CommitAsync(ct);
            return replay;
        }
        var applied = 0;
        if (batch.Instruments.Count != 0)
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO market_data.reference_listing AS target
                    (venue,isin,listing_id,name,symbol,kind,currency,status,product_code,underlying_isin,
                     expiry,strike,option_right,contract_multiplier,source_as_of,source,import_id)
                SELECT venue,isin,listing_id,name,symbol,kind,currency,status,product_code,underlying_isin,
                       expiry,strike,option_right,contract_multiplier,@asof,@source,@id
                FROM jsonb_to_recordset(@rows) AS x(venue text,isin text,listing_id text,name text,symbol text,
                    kind text,currency text,status text,product_code text,underlying_isin text,expiry date,
                    strike numeric,option_right text,contract_multiplier numeric)
                ON CONFLICT (venue,isin,listing_id) DO UPDATE SET
                    name=EXCLUDED.name,symbol=EXCLUDED.symbol,kind=EXCLUDED.kind,currency=EXCLUDED.currency,
                    status=EXCLUDED.status,product_code=EXCLUDED.product_code,underlying_isin=EXCLUDED.underlying_isin,
                    expiry=EXCLUDED.expiry,strike=EXCLUDED.strike,option_right=EXCLUDED.option_right,
                    contract_multiplier=EXCLUDED.contract_multiplier,source_as_of=EXCLUDED.source_as_of,
                    source=EXCLUDED.source,import_id=EXCLUDED.import_id
                WHERE target.source_as_of <= EXCLUDED.source_as_of
                """,connection,tx) { CommandTimeout = 60 };
            var json = JsonSerializer.Serialize(batch.Instruments.Select(r => new
            {
                venue=r.Venue,isin=r.Isin,listing_id=r.ListingId,name=r.Name,symbol=r.Symbol,kind=r.Kind,
                currency=r.Currency,status=r.Status,product_code=r.ProductCode,underlying_isin=r.UnderlyingIsin,
                expiry=r.Expiry,strike=r.Strike,option_right=r.OptionRight,contract_multiplier=r.ContractMultiplier
            }));
            Add(cmd,"rows",NpgsqlDbType.Jsonb,json);
            Add(cmd,"asof",NpgsqlDbType.Date,batch.SourceAsOf);
            Add(cmd,"source",NpgsqlDbType.Text,batch.Source);
            Add(cmd,"id",NpgsqlDbType.Uuid,id);
            applied += await cmd.ExecuteNonQueryAsync(ct);
        }
        if (batch.Days.Count != 0)
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO market_data.venue_calendar AS target(venue,utc_day,status,reason,source_as_of,import_id)
                SELECT venue,utc_day,status,reason,@asof,@id
                FROM jsonb_to_recordset(@rows) AS x(venue text,utc_day date,status text,reason text)
                ON CONFLICT(venue,utc_day) DO UPDATE SET status=EXCLUDED.status,reason=EXCLUDED.reason,
                    source_as_of=EXCLUDED.source_as_of,import_id=EXCLUDED.import_id
                WHERE target.source_as_of <= EXCLUDED.source_as_of
                """,connection,tx);
            Add(cmd,"rows",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(batch.Days.Select(d =>
                new { venue=d.Venue,utc_day=d.Date,status=d.Status,reason=d.Reason })));
            Add(cmd,"asof",NpgsqlDbType.Date,batch.SourceAsOf);
            Add(cmd,"id",NpgsqlDbType.Uuid,id);
            applied += await cmd.ExecuteNonQueryAsync(ct);
        }
        await using (var done = new NpgsqlCommand("UPDATE market_data.catalog_import_batch SET applied_rows=@count WHERE id=@id",connection,tx))
        {
            Add(done,"count",NpgsqlDbType.Integer,applied);
            Add(done,"id",NpgsqlDbType.Uuid,id);
            await done.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return new(id,batch.Source,batch.SourceAsOf,batch.Sha256,count,applied,false);
    }

    public async Task<CatalogImportInfo?> GetImportAsync(Guid id, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT id,source,source_as_of,source_reference,sha256,imported_at_utc,input_rows,applied_rows
            FROM market_data.catalog_import_batch WHERE id=@id
            """,connection);
        Add(cmd,"id",NpgsqlDbType.Uuid,id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new(r.GetGuid(0),r.GetString(1),r.GetFieldValue<DateOnly>(2),
            r.GetString(3),r.GetString(4),r.GetFieldValue<DateTimeOffset>(5),r.GetInt32(6),r.GetInt32(7)) : null;
    }

    public async Task<CatalogPage<ReferenceListing>> SearchAsync(CatalogSearch search, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT " + ListingColumns + " " + """
            FROM market_data.reference_listing
            WHERE (@venue IS NULL OR venue=@venue) AND (@kind IS NULL OR kind=@kind)
              AND (@status IS NULL OR status=@status) AND (@underlying IS NULL OR underlying_isin=@underlying)
              AND (@product IS NULL OR product_code=@product) AND (@expiry IS NULL OR expiry=@expiry)
              AND (@q IS NULL OR strpos(lower(isin),lower(@q))>0 OR strpos(lower(coalesce(symbol,'')),lower(@q))>0
                   OR strpos(lower(name),lower(@q))>0 OR strpos(lower(coalesce(product_code,'')),lower(@q))>0)
            ORDER BY CASE WHEN lower(isin)=lower(@q) THEN 0 WHEN lower(symbol)=lower(@q) THEN 1
                WHEN lower(product_code)=lower(@q) THEN 2 ELSE 3 END,
                expiry NULLS LAST,strike NULLS LAST,option_right NULLS LAST,venue,isin,listing_id
            LIMIT @take OFFSET @skip
            """,connection);
        Add(cmd,"venue",NpgsqlDbType.Text,search.Venue);
        Add(cmd,"kind",NpgsqlDbType.Text,search.Kind);
        Add(cmd,"status",NpgsqlDbType.Text,search.Status);
        Add(cmd,"underlying",NpgsqlDbType.Text,search.UnderlyingIsin);
        Add(cmd,"product",NpgsqlDbType.Text,search.ProductCode);
        Add(cmd,"expiry",NpgsqlDbType.Date,search.Expiry);
        Add(cmd,"q",NpgsqlDbType.Text,search.Query);
        Add(cmd,"take",NpgsqlDbType.Integer,search.Limit+1);
        Add(cmd,"skip",NpgsqlDbType.Integer,search.Offset);
        var list = new List<ReferenceListing>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadListing(r));
        return new(list.Take(search.Limit).ToArray(),search.Offset,search.Limit,list.Count>search.Limit);
    }

    public async Task<IReadOnlyList<ReferenceListing>> FindAsync(string venue, string isin, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT " + ListingColumns + " " + """
            FROM market_data.reference_listing WHERE venue=@venue AND isin=@isin ORDER BY listing_id LIMIT 1001
            """,connection);
        Add(cmd,"venue",NpgsqlDbType.Text,venue); Add(cmd,"isin",NpgsqlDbType.Text,isin);
        var list = new List<ReferenceListing>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(ReadListing(r));
        if (list.Count > 1000) throw new ArgumentException("Too many listings; use paginated search.");
        return list;
    }

    public async Task<IReadOnlyList<CoverageEvidence>> CoverageAsync(string venue, string isin, DateOnly from,
        DateOnly to, bool allowDirect, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT d.utc_day,a.archive_index::text,c.status,c.reason,c.source_as_of,b.source_reference,
                o.status,o.reason,o.provider,o.zip_sha256,o.observed_at_utc
            FROM (SELECT @start + g.i AS utc_day FROM generate_series(0,@span) AS g(i)) d
            LEFT JOIN market_data.trade_day_cache a ON a.venue=@venue AND a.isin=@isin AND a.utc_day=d.utc_day
                AND (@direct OR (a.archive_index->'Manifest'->>'Provider') IS DISTINCT FROM 'deutsche-boerse')
            LEFT JOIN market_data.venue_calendar c ON c.venue=@venue AND c.utc_day=d.utc_day
            LEFT JOIN market_data.catalog_import_batch b ON b.id=c.import_id
            LEFT JOIN market_data.trade_day_observation o ON o.venue=@venue AND o.isin=@isin AND o.utc_day=d.utc_day
                AND (@direct OR o.provider IS DISTINCT FROM 'deutsche-boerse')
            ORDER BY d.utc_day
            """,connection);
        Add(cmd,"start",NpgsqlDbType.Date,from); Add(cmd,"span",NpgsqlDbType.Integer,to.DayNumber-from.DayNumber);
        Add(cmd,"venue",NpgsqlDbType.Text,venue); Add(cmd,"isin",NpgsqlDbType.Text,isin);
        Add(cmd,"direct",NpgsqlDbType.Boolean,allowDirect);
        var list = new List<CoverageEvidence>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var date = r.GetFieldValue<DateOnly>(0);
            var raw = NullableText(r,1);
            var archive = raw is null ? null : Index(raw, new(venue,isin,date), allowDirect);
            var calendar = r.IsDBNull(2) ? null : new CalendarEvidence(r.GetString(2),NullableText(r,3),
                r.GetFieldValue<DateOnly>(4),r.GetString(5));
            var observation = r.IsDBNull(6) ? null : new AcquisitionEvidence(r.GetString(6),NullableText(r,7),
                NullableText(r,8),NullableText(r,9),r.GetFieldValue<DateTimeOffset>(10));
            list.Add(new(date,archive,raw is not null && archive is null,calendar,observation));
        }
        return list;
    }

    private static ArchiveIndex? Index(string raw, TradeDay day, bool allowDirect)
    {
        try
        {
            var index = JsonSerializer.Deserialize<ArchiveIndex>(raw);
            if (index is null || index.Manifest is not { } m || m.Day != day || m.SchemaVersion != 1 ||
                m.TradeCount < 1 || !Enum.IsDefined(m.Coverage) ||
                (m.Provider != "sparcero" && !(allowDirect && m.Provider == "deutsche-boerse")) ||
                index.ZipSha256 is not { Length: 64 } ||
                index.ZipSha256.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
                return null;
            return index;
        }
        catch (JsonException) { return null; }
    }

    public async Task<CatalogPage<ArchiveInventory>> InventoryAsync(DateOnly from, DateOnly to, string? venue,
        int offset, int limit, bool allowDirect, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT venue,isin,min(utc_day),max(utc_day),count(*),
                count(*) FILTER (WHERE m->>'Coverage'='Snapshot'),
                count(*) FILTER (WHERE m->>'Coverage'='Partial'),
                count(*) FILTER (WHERE m->>'Coverage'='InProgress'),
                sum((m->>'TradeCount')::bigint)::bigint
            FROM (SELECT venue,isin,utc_day,archive_index->'Manifest' AS m FROM market_data.trade_day_cache
                  WHERE utc_day BETWEEN @start AND @end AND (@venue IS NULL OR venue=@venue)) q
            WHERE (m->>'Provider'='sparcero' OR (@direct AND m->>'Provider'='deutsche-boerse'))
              AND m->>'Coverage' IN ('Snapshot','Partial','InProgress')
              AND m->>'TradeCount' ~ '^[1-9][0-9]{0,8}$'
            GROUP BY venue,isin ORDER BY venue,isin LIMIT @take OFFSET @skip
            """,connection);
        Add(cmd,"start",NpgsqlDbType.Date,from); Add(cmd,"end",NpgsqlDbType.Date,to);
        Add(cmd,"venue",NpgsqlDbType.Text,venue); Add(cmd,"direct",NpgsqlDbType.Boolean,allowDirect);
        Add(cmd,"take",NpgsqlDbType.Integer,limit+1); Add(cmd,"skip",NpgsqlDbType.Integer,offset);
        var list = new List<ArchiveInventory>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(new(r.GetString(0),r.GetString(1),r.GetFieldValue<DateOnly>(2),
            r.GetFieldValue<DateOnly>(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),r.GetInt64(7),r.GetInt64(8)));
        return new(list.Take(limit).ToArray(),offset,limit,list.Count>limit);
    }

    public async Task RecordOutcomesAsync(string venue, string isin, IReadOnlyList<DaySummary> days,
        DateTimeOffset observedAtUtc, CancellationToken ct)
    {
        if (days.Count == 0) return;
        try
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO market_data.trade_day_observation AS target(venue,isin,utc_day,status,reason,provider,zip_sha256,observed_at_utc)
                SELECT @venue,@isin,utc_day,status,reason,provider,zip_sha256,@observed
                FROM jsonb_to_recordset(@rows) AS x(utc_day date,status text,reason text,provider text,zip_sha256 text)
                ON CONFLICT(venue,isin,utc_day) DO UPDATE SET status=EXCLUDED.status,reason=EXCLUDED.reason,
                    provider=EXCLUDED.provider,zip_sha256=EXCLUDED.zip_sha256,observed_at_utc=EXCLUDED.observed_at_utc
                WHERE target.observed_at_utc <= EXCLUDED.observed_at_utc
                """,connection) { CommandTimeout=3 };
            Add(cmd,"venue",NpgsqlDbType.Text,venue); Add(cmd,"isin",NpgsqlDbType.Text,isin);
            Add(cmd,"observed",NpgsqlDbType.TimestampTz,observedAtUtc);
            Add(cmd,"rows",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(days.Select(d => new
            { utc_day=d.Date,status=d.Status,reason=d.Reason,provider=d.Provider,zip_sha256=d.ZipSha256 })));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (NpgsqlException ex) { throw new CatalogObservationException(ex); }
        catch (TimeoutException ex) { throw new CatalogObservationException(ex); }
    }
}
