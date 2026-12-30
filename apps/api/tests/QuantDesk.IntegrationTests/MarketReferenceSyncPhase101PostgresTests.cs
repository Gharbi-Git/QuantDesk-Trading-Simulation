using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.MarketData.Application.Explorer;
using QuantDesk.Modules.MarketData.Infrastructure.Persistence;

namespace QuantDesk.IntegrationTests;

public sealed class MarketReferenceSyncPhase101PostgresTests
{
    [Fact]
    public async Task PersistentQueueResumesRetriesAndPrioritizesUnseenProducts()
    {
        await using var db = M03PostgreSqlTestDatabase.CreateContext();
        await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db);
        var cs = db.Database.GetConnectionString()!;
        var store = new PostgresReferenceSyncStore(cs);
        var scope = "selected-" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var date = new DateOnly(2026, 12, 28);
        var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        var import = Guid.NewGuid();
        ExplorerProduct a = new(1, "AAA", "Fixture A", "EUR", null);
        ExplorerProduct b = new(2, "BBB", "Fixture B", "EUR", null);
        ExplorerProduct c = new(3, "CCC", "Fixture C", "EUR", null);
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        try
        {
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO market_data.catalog_import_batch
                (id,source,source_as_of,source_reference,sha256,input_rows,applied_rows)
                VALUES (@id,'eurex-contract-upload',@date,'P10.1 isolated test',@sha,1,1)
                """, conn))
            {
                cmd.Parameters.AddWithValue("id", import);
                cmd.Parameters.AddWithValue("date", date);
                cmd.Parameters.AddWithValue("sha", scope["selected-".Length..]);
                await cmd.ExecuteNonQueryAsync();
            }
            await using (var session = await store.TryOpenAsync(default))
            {
                Assert.NotNull(session);
                await using var competing = await store.TryOpenAsync(default);
                Assert.Null(competing);
                await session.ReplaceDiscoveryAsync(scope, date, now, [a,b,c], default);
                var due = await session.DueAsync(scope, date, now, 2, default);
                Assert.Equal(new[] { "AAA", "BBB" }, due.Select(x => x.Product.Code));
                await session.MarkSuccessAsync(scope, due[0], date, now, import, default);
                await session.MarkFailureAsync(scope, due[1], "EXPLORER_UPSTREAM_TIMEOUT", now, default);
                var p = await session.ProgressAsync(scope, date, now, default);
                Assert.Equal(new ReferenceProgress(3,1,1,2,2,1,1), p);
            }
            // Completely new connection/session: progress and retry window survive.
            await using (var session = await new PostgresReferenceSyncStore(cs).TryOpenAsync(default))
            {
                Assert.NotNull(session);
                Assert.Equal(date, (await session.DiscoveryAsync(scope, default))!.SourceDate);
                Assert.Equal("CCC", Assert.Single(await session.DueAsync(scope,date,now,10,default)).Product.Code);
                var retry = await session.DueAsync(scope,date,now.AddMinutes(1),10,default);
                Assert.Equal(2, retry.Length);
                var failed = retry.Single(x=>x.Product.Code=="BBB");
                Assert.Equal(1, failed.Failures);
                await session.MarkSuccessAsync(scope, failed, date, now.AddMinutes(1), import, default);
                await session.ReplaceDiscoveryAsync(scope,date.AddDays(1),now.AddHours(1),[a,b,c],default);
                var next = await session.DueAsync(scope,date.AddDays(1),now.AddHours(1),10,default);
                Assert.Equal("CCC", next[0].Product.Code); // never imported beats stale lower codes
                Assert.Equal(3,next.Length);
                await Assert.ThrowsAsync<ArgumentException>(() =>
                    session.ReplaceDiscoveryAsync(scope,date,now,[a],default));
                Assert.Equal(3,(await session.ProgressAsync(scope,date.AddDays(1),now,default)).Total);
                await session.ReplaceDiscoveryAsync(scope,date.AddDays(1),now.AddHours(2),[a,c],default);
                Assert.Equal(2,(await session.ProgressAsync(scope,date.AddDays(1),now,default)).Total);
                await session.InvalidateDiscoveryAsync(scope,default);
                Assert.Null((await session.DiscoveryAsync(scope,default))!.CheckedAtUtc);
            }
        }
        finally
        {
            await using var cmd = new NpgsqlCommand("""
                DELETE FROM market_data.reference_sync_product WHERE scope=@scope;
                DELETE FROM market_data.reference_sync_scope WHERE scope=@scope;
                DELETE FROM market_data.catalog_import_batch WHERE id=@id;
                """, conn);
            cmd.Parameters.AddWithValue("scope", scope);
            cmd.Parameters.AddWithValue("id", import);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
