using Npgsql;
using NpgsqlTypes;
using QuantDesk.Modules.MarketData.Application.Explorer;

namespace QuantDesk.Modules.MarketData.Infrastructure.Persistence;

// Non-pooled session owns the advisory lock until disposal, including on exceptions.
public sealed class PostgresReferenceSyncStore(string connectionString)
{
    public async Task<ReferenceSyncSession?> TryOpenAsync(CancellationToken ct)
    {
        var options = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        var connection = new NpgsqlConnection(options.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(8704210204::bigint)", connection);
            if (await cmd.ExecuteScalarAsync(ct) is true) return new ReferenceSyncSession(connection);
            await connection.DisposeAsync();
            return null;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}

public sealed class ReferenceSyncSession(NpgsqlConnection connection) : IAsyncDisposable
{
    private static void Add(NpgsqlCommand cmd, string name, NpgsqlDbType type, object? value) =>
        cmd.Parameters.AddWithValue(name, type, value ?? DBNull.Value);
    private NpgsqlCommand Command(string sql, string scope, NpgsqlTransaction? tx = null)
    {
        var cmd = new NpgsqlCommand(sql, connection, tx);
        Add(cmd, "scope", NpgsqlDbType.Text, scope);
        return cmd;
    }

    public async Task<ReferenceDiscovery?> DiscoveryAsync(string scope, CancellationToken ct)
    {
        await using var cmd = Command("""
            SELECT source_date, checked_at_utc FROM market_data.reference_sync_scope WHERE scope=@scope
            """, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new(r.GetFieldValue<DateOnly>(0),
            r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1)) : null;
    }

    public async Task ReplaceDiscoveryAsync(string scope, DateOnly date, DateTimeOffset now,
        IReadOnlyList<ExplorerProduct> products, CancellationToken ct)
    {
        if (products.Count == 0) throw new ArgumentException("Empty discovery snapshot.");
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using (var cmd = Command("""
            INSERT INTO market_data.reference_sync_scope(scope,source_date,checked_at_utc)
            VALUES (@scope,@date,@now)
            ON CONFLICT(scope) DO UPDATE SET source_date=EXCLUDED.source_date,checked_at_utc=EXCLUDED.checked_at_utc
            WHERE market_data.reference_sync_scope.source_date <= EXCLUDED.source_date
            """, scope, tx))
        {
            Add(cmd, "date", NpgsqlDbType.Date, date);
            Add(cmd, "now", NpgsqlDbType.TimestampTz, now);
            if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new ArgumentException("Regressed discovery date.");
        }
        await using (var cmd = Command("UPDATE market_data.reference_sync_product SET active=false WHERE scope=@scope", scope, tx))
            await cmd.ExecuteNonQueryAsync(ct);
        foreach (var product in products)
        {
            await using var cmd = Command("""
                INSERT INTO market_data.reference_sync_product AS target
                    (scope,product_code,product_id,name,currency,underlying_isin,active)
                VALUES(@scope,@code,@id,@name,@currency,@underlying,true)
                ON CONFLICT(scope,product_code) DO UPDATE SET
                    product_id=EXCLUDED.product_id,name=EXCLUDED.name,currency=EXCLUDED.currency,
                    underlying_isin=EXCLUDED.underlying_isin,active=true,
                    last_success_date=CASE WHEN target.product_id=EXCLUDED.product_id
                        AND target.name=EXCLUDED.name AND target.currency=EXCLUDED.currency
                        AND target.underlying_isin IS NOT DISTINCT FROM EXCLUDED.underlying_isin THEN target.last_success_date END,
                    last_success_utc=CASE WHEN target.product_id=EXCLUDED.product_id
                        AND target.name=EXCLUDED.name AND target.currency=EXCLUDED.currency
                        AND target.underlying_isin IS NOT DISTINCT FROM EXCLUDED.underlying_isin THEN target.last_success_utc END,
                    last_import_id=CASE WHEN target.product_id=EXCLUDED.product_id
                        AND target.name=EXCLUDED.name AND target.currency=EXCLUDED.currency
                        AND target.underlying_isin IS NOT DISTINCT FROM EXCLUDED.underlying_isin THEN target.last_import_id END
                """, scope, tx);
            Add(cmd, "code", NpgsqlDbType.Text, product.Code);
            Add(cmd, "id", NpgsqlDbType.Bigint, product.ProductId);
            Add(cmd, "name", NpgsqlDbType.Text, product.Name);
            Add(cmd, "currency", NpgsqlDbType.Text, product.Currency);
            Add(cmd, "underlying", NpgsqlDbType.Text, product.UnderlyingIsin);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task InvalidateDiscoveryAsync(string scope, CancellationToken ct)
    {
        await using var cmd = Command("UPDATE market_data.reference_sync_scope SET checked_at_utc=NULL WHERE scope=@scope", scope);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<ReferenceProductWork[]> DueAsync(string scope, DateOnly date, DateTimeOffset now, int limit, CancellationToken ct)
    {
        await using var cmd = Command("""
            SELECT product_id,product_code,name,currency,underlying_isin,failures
            FROM market_data.reference_sync_product
            WHERE scope=@scope AND active
                AND (last_success_date IS NULL OR last_success_date < @date)
                AND (retry_at_utc IS NULL OR retry_at_utc <= @now)
            ORDER BY last_success_date NULLS FIRST, last_attempt_utc NULLS FIRST, product_code
            LIMIT @limit
            """, scope);
        Add(cmd, "date", NpgsqlDbType.Date, date);
        Add(cmd, "now", NpgsqlDbType.TimestampTz, now);
        Add(cmd, "limit", NpgsqlDbType.Integer, limit);
        var rows = new List<ReferenceProductWork>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            rows.Add(new(new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4)), r.GetInt32(5)));
        return rows.ToArray();
    }

    public async Task<ReferenceProgress> ProgressAsync(string scope, DateOnly date, DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = Command("""
            SELECT count(*)::int,
                count(*) FILTER (WHERE last_success_date IS NOT NULL)::int,
                count(*) FILTER (WHERE last_success_date >= @date)::int,
                count(*) FILTER (WHERE last_success_date IS NULL)::int,
                count(*) FILTER (WHERE last_success_date IS NULL OR last_success_date < @date)::int,
                count(*) FILTER (WHERE (last_success_date IS NULL OR last_success_date < @date)
                    AND retry_at_utc > @now)::int,
                count(*) FILTER (WHERE (last_success_date IS NULL OR last_success_date < @date)
                    AND (retry_at_utc IS NULL OR retry_at_utc <= @now))::int
            FROM market_data.reference_sync_product WHERE scope=@scope AND active
            """, scope);
        Add(cmd, "date", NpgsqlDbType.Date, date);
        Add(cmd, "now", NpgsqlDbType.TimestampTz, now);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Progress unavailable.");
        return new(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6));
    }

    public async Task MarkSuccessAsync(string scope, ReferenceProductWork work, DateOnly date,
        DateTimeOffset now, Guid importId, CancellationToken ct)
    {
        await using var cmd = Command("""
            UPDATE market_data.reference_sync_product SET
                last_success_date=@date,last_success_utc=@now,last_attempt_utc=@now,
                last_import_id=@import,failures=0,retry_at_utc=NULL,last_error=NULL
            WHERE scope=@scope AND product_code=@code AND product_id=@id AND active
            """, scope);
        Add(cmd, "date", NpgsqlDbType.Date, date);
        Add(cmd, "now", NpgsqlDbType.TimestampTz, now);
        Add(cmd, "import", NpgsqlDbType.Uuid, importId);
        Add(cmd, "code", NpgsqlDbType.Text, work.Product.Code);
        Add(cmd, "id", NpgsqlDbType.Bigint, work.Product.ProductId);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Product identity changed.");
    }

    public async Task MarkFailureAsync(string scope, ReferenceProductWork work, string error, DateTimeOffset now, CancellationToken ct)
    {
        var failures = Math.Min(30, work.Failures + 1);
        await using var cmd = Command("""
            UPDATE market_data.reference_sync_product SET last_attempt_utc=@now,
                failures=@failures,retry_at_utc=@retry,last_error=@error
            WHERE scope=@scope AND product_code=@code AND product_id=@id AND active
            """, scope);
        Add(cmd, "now", NpgsqlDbType.TimestampTz, now);
        Add(cmd, "failures", NpgsqlDbType.Integer, failures);
        Add(cmd, "retry", NpgsqlDbType.TimestampTz, now + ReferenceSyncRules.RetryDelay(failures));
        Add(cmd, "error", NpgsqlDbType.Text, error);
        Add(cmd, "code", NpgsqlDbType.Text, work.Product.Code);
        Add(cmd, "id", NpgsqlDbType.Bigint, work.Product.ProductId);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Product identity changed.");
    }

    public async Task<XetraSyncCheckpoint?> XetraAsync(CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT source_date,checked_at_utc FROM market_data.reference_sync_xetra WHERE singleton", connection);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new(r.GetFieldValue<DateOnly>(0), r.GetFieldValue<DateTimeOffset>(1)) : null;
    }

    public async Task MarkXetraAsync(DateOnly date, DateTimeOffset now, Guid importId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO market_data.reference_sync_xetra(singleton,source_date,checked_at_utc,import_id)
            VALUES(true,@date,@now,@import) ON CONFLICT(singleton) DO UPDATE SET
                source_date=EXCLUDED.source_date,checked_at_utc=EXCLUDED.checked_at_utc,import_id=EXCLUDED.import_id
            WHERE market_data.reference_sync_xetra.source_date <= EXCLUDED.source_date
            """, connection);
        Add(cmd, "date", NpgsqlDbType.Date, date);
        Add(cmd, "now", NpgsqlDbType.TimestampTz, now);
        Add(cmd, "import", NpgsqlDbType.Uuid, importId);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new ArgumentException("Regressed Xetra source date.");
    }

    public ValueTask DisposeAsync() => connection.DisposeAsync();
}
