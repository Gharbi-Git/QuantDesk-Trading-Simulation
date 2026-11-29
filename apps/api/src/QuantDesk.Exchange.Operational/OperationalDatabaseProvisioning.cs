using System.Security.Cryptography;
using System.Text;
using Npgsql;
using QuantDesk.Exchange.Outcomes.Client;

namespace QuantDesk.Exchange.Operational;

// Explicit maintenance only. Never registered as a runtime startup service.
public static class OperationalDatabaseProvisioning
{
    private const string V1Hash = "F7CEFD5DFC8376C007F471FF2ACAE7758CECE23CF966FA17E80602845C92C65C";
    private const string V2Hash = "F5EB7618E7282473C6DF9777AC5970D9C2C264C2A4D4E9272F33B539E1D5B2D0";
    private static async Task<string> ReadReviewedAsync(string file, string expected, CancellationToken ct)
    {
        var sql = (await File.ReadAllTextAsync(file, ct)).Replace("\r\n", "\n");
        if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql))) != expected)
            throw new InvalidOperationException("Migration differs from reviewed provisioning source.");
        return sql;
    }

    // Returns true for a new committed installation; false for a verified empty repeat.
    public static async Task<bool> InitializeAsync(string raw, string tlsDirectory, int port, Guid epoch,
        string migrationV1, string migrationV2, CancellationToken ct = default)
    {
        var cs = new NpgsqlConnectionStringBuilder(raw);
        if (cs.Database != "quantdesk_test" || cs.Host is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException("Provisioning requires local quantdesk_test.");
        if (!Path.IsPathFullyQualified(tlsDirectory)) throw new ArgumentException("Absolute TLS directory required.");
        cs.Pooling = false; cs.Multiplexing = false;
        var v1 = await ReadReviewedAsync(migrationV1, V1Hash, ct);
        var v2 = await ReadReviewedAsync(migrationV2, V2Hash, ct);
        using var client = new OutcomeExchangeClient(OutcomeTlsOptions.FromDirectory(tlsDirectory), port, epoch);
        var status = await client.GetStatusAsync(ct);
        if (status.HighWatermark != 0) throw new InvalidOperationException("Provisioning requires empty engine.");
        await using var db = new NpgsqlConnection(cs.ConnectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        async Task<object?> Scalar(string sql)
        {
            await using var q = new NpgsqlCommand(sql, db, tx); return await q.ExecuteScalarAsync(ct);
        }
        async Task Exec(string sql)
        {
            await using var q = new NpgsqlCommand(sql, db, tx); await q.ExecuteNonQueryAsync(ct);
        }
        await Exec("SET LOCAL lock_timeout='5s'; SET LOCAL statement_timeout='30s'");
        if (await Scalar("SELECT current_database()") is not string name || name != "quantdesk_test")
            throw new InvalidOperationException("Wrong database.");
        if (await Scalar("SELECT pg_try_advisory_xact_lock(6061204::bigint)") is not true ||
            await Scalar("SELECT pg_try_advisory_xact_lock(6061203::bigint)") is not true)
            throw new InvalidOperationException("Maintenance lease unavailable.");
        if (await Scalar("SELECT to_regclass('public.equity_order_reservations') IS NOT NULL AND to_regclass('public.equity_trade_settlements') IS NOT NULL") is not true)
            throw new InvalidOperationException("Apply reviewed M07 migrations first.");
        await Exec("LOCK TABLE public.equity_order_reservations, public.equity_trade_settlements IN SHARE ROW EXCLUSIVE MODE");
        if (await Scalar("SELECT EXISTS (SELECT 1 FROM public.equity_order_reservations WHERE status='Active')") is true)
            throw new InvalidOperationException("Active financial reservations block provisioning.");
        var fresh = await Scalar("SELECT to_regnamespace('qd_exchange_v4') IS NULL") is true;
        if (fresh)
        {
            await Exec(v1);
            await Exec("SET LOCAL quantdesk.multi_epoch_review='local-test-provision'");
            await Exec(v2); // Npgsql raw SQL, no EF composite formatting.
            await Exec("CREATE TABLE qd_exchange_v4.provisioning_manifest (singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton), v1_hash text NOT NULL, v2_hash text NOT NULL, initial_epoch uuid NOT NULL, installed_at timestamptz NOT NULL DEFAULT clock_timestamp()); REVOKE ALL ON qd_exchange_v4.provisioning_manifest FROM PUBLIC");
        }
        else
        {
            if (await Scalar("SELECT to_regclass('qd_exchange_v4.provisioning_manifest') IS NOT NULL") is not true)
                throw new InvalidOperationException("Existing schema has no provisioning manifest; manual review required.");
            await Exec("LOCK TABLE qd_exchange_v4.provisioning_manifest, qd_exchange_v4.schema_version, qd_exchange_v4.journal_binding, qd_exchange_v4.commands IN SHARE ROW EXCLUSIVE MODE");
            await using var manifest = new NpgsqlCommand("SELECT count(*)=1 AND bool_and(v1_hash=@v1 AND v2_hash=@v2 AND initial_epoch=@epoch) FROM qd_exchange_v4.provisioning_manifest", db, tx);
            manifest.Parameters.AddWithValue("v1", V1Hash); manifest.Parameters.AddWithValue("v2", V2Hash); manifest.Parameters.AddWithValue("epoch", epoch);
            if (await manifest.ExecuteScalarAsync(ct) is not true) throw new InvalidOperationException("Existing provisioning manifest differs.");
        }
        if (await Scalar("SELECT count(*)=1 AND bool_and(version=2 AND singleton) FROM qd_exchange_v4.schema_version") is not true)
            throw new InvalidOperationException("Expected operational schema v2.");
        status = await client.GetStatusAsync(ct);
        if (status.HighWatermark != 0) throw new InvalidOperationException("Engine changed during provisioning.");
        var store = new OperationalCommandStore(db, tx, 2);
        if (fresh)
        {
            await store.BindEmptyAsync(status, ct);
            await using var manifest = new NpgsqlCommand("INSERT INTO qd_exchange_v4.provisioning_manifest(v1_hash,v2_hash,initial_epoch) VALUES(@v1,@v2,@epoch)", db, tx);
            manifest.Parameters.AddWithValue("v1", V1Hash); manifest.Parameters.AddWithValue("v2", V2Hash); manifest.Parameters.AddWithValue("epoch", epoch);
            await manifest.ExecuteNonQueryAsync(ct);
        }
        var binding = await store.GetBindingAsync(ct);
        if (binding.Epoch != epoch || binding.ObservedHead != 0 || binding.Cursor != 0 ||
            await Scalar("SELECT count(*)=1 FROM qd_exchange_v4.journal_binding") is not true ||
            await Scalar("SELECT NOT EXISTS(SELECT 1 FROM qd_exchange_v4.commands)") is not true)
            throw new InvalidOperationException("Provisioning repeat requires original empty binding; use normal recovery for existing history.");
        await tx.CommitAsync(ct);
        return fresh;
    }
}
