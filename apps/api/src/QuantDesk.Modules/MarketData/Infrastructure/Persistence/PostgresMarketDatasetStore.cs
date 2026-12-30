using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using QuantDesk.Modules.MarketData.Application.Datasets;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Infrastructure.Persistence;

public sealed class PostgresMarketDatasetStore(string connectionString, MarketDatasetSettings settings) : IMarketDatasetStore
{
    // DB clock is authoritative for schedule leases. Dataset version bytes are never overwritten.
    private const string DatasetColumns = "dataset_id,dataset_version,created_at_utc,manifest::text";
    private const string ScheduleColumns = "id,venue,isin,include_today,next_due_utc,last_run_utc,last_status,last_reason";
    private async Task<NpgsqlConnection> Open(CancellationToken ct)
    {
        var conn = new NpgsqlConnection(connectionString);
        try { await conn.OpenAsync(ct); return conn; }
        catch { await conn.DisposeAsync(); throw; }
    }
    private static void Identity(NpgsqlCommand cmd, Guid owner, string id, string version)
    {
        cmd.Parameters.AddWithValue("owner", owner); cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("version", version);
    }
    private static DatasetDescriptor Descriptor(NpgsqlDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2),
            JsonSerializer.Deserialize<DatasetManifest>(r.GetString(3), DatasetIdentity.Json) ??
                throw new DatasetFailure("DATASET_INTEGRITY_FAILED", 503));
    private static IngestionSchedule Schedule(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetFieldValue<DateTimeOffset>(4),
            r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetString(6),
            r.IsDBNull(7) ? null : r.GetString(7));
    private static async Task LockOwner(NpgsqlConnection conn, NpgsqlTransaction tx, Guid owner, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@owner AS text), 1030409))", conn, tx);
        cmd.Parameters.AddWithValue("owner", owner);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<DatasetDescriptor> PutAsync(Guid owner, DatasetPayload payload, CancellationToken ct)
    {
        DatasetIdentity.ValidatePayload(payload);
        var d = payload.Descriptor; var m = d.Manifest;
        if (owner == Guid.Empty || m.CsvBytes > settings.MaxBytesPerRepresentation || m.EventsBytes > settings.MaxBytesPerRepresentation ||
            m.TradeCount > settings.MaxRows) throw new DatasetFailure("DATASET_LIMIT", 413);
        await using var conn = await Open(ct); await using var tx = await conn.BeginTransactionAsync(ct);
        await LockOwner(conn, tx, owner, ct);
        DatasetDescriptor? existing = null;
        await using (var cmd = new NpgsqlCommand($"SELECT {DatasetColumns} FROM market_data.dataset_version WHERE owner_user_id=@owner AND dataset_id=@id AND dataset_version=@version", conn, tx))
        {
            Identity(cmd,owner,d.DatasetId,d.DatasetVersion);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct)) existing = Descriptor(r);
        }
        if (existing is not null)
        {
            if (DatasetIdentity.Version(existing.Manifest) != d.DatasetVersion)
                throw new DatasetFailure("DATASET_INTEGRITY_FAILED", 503);
            await tx.CommitAsync(ct); return existing;
        }
        await using (var cmd = new NpgsqlCommand("SELECT count(*),coalesce(sum(octet_length(csv_bytes)::bigint+octet_length(event_bytes)::bigint),0)::bigint FROM market_data.dataset_version WHERE owner_user_id=@owner", conn, tx))
        {
            cmd.Parameters.AddWithValue("owner", owner);
            await using var r = await cmd.ExecuteReaderAsync(ct); await r.ReadAsync(ct);
            if (r.GetInt64(0) >= settings.MaxDatasetsPerOwner ||
                r.GetInt64(1) + m.CsvBytes + m.EventsBytes > settings.MaxStoredBytesPerOwner)
                throw new DatasetFailure("DATASET_OWNER_QUOTA", 409);
        }
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO market_data.dataset_version(owner_user_id,dataset_id,dataset_version,created_at_utc,uses_direct,manifest,csv_bytes,event_bytes)
            VALUES (@owner,@id,@version,@created,@direct,@manifest,@csv,@events)
            """, conn, tx))
        {
            Identity(cmd,owner,d.DatasetId,d.DatasetVersion);
            cmd.Parameters.AddWithValue("created", d.CreatedAtUtc);
            cmd.Parameters.AddWithValue("direct", m.Days.Any(x => x.Provider == "deutsche-boerse"));
            cmd.Parameters.AddWithValue("manifest", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(m, DatasetIdentity.Json));
            cmd.Parameters.AddWithValue("csv", NpgsqlDbType.Bytea, payload.Csv);
            cmd.Parameters.AddWithValue("events", NpgsqlDbType.Bytea, payload.Events);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct); return d;
    }
    public async Task<DatasetDescriptor?> FindAsync(Guid owner, string id, string version, bool allowDirect, CancellationToken ct)
    {
        if (!DatasetIdentity.Valid(id, version)) return null;
        await using var conn = await Open(ct);
        await using var cmd = new NpgsqlCommand($"SELECT {DatasetColumns} FROM market_data.dataset_version WHERE owner_user_id=@owner AND dataset_id=@id AND dataset_version=@version AND (@direct OR NOT uses_direct)", conn);
        Identity(cmd,owner,id,version); cmd.Parameters.AddWithValue("direct", allowDirect);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var d = Descriptor(r);
        if (DatasetIdentity.Version(d.Manifest) != d.DatasetVersion) throw new DatasetFailure("DATASET_INTEGRITY_FAILED", 503);
        return !allowDirect && d.Manifest.Days.Any(x=>x.Provider=="deutsche-boerse") ? null : d;
    }
    public async Task<DatasetPayload?> ReadAsync(Guid owner, string id, string version, bool allowDirect, CancellationToken ct)
    {
        if (!DatasetIdentity.Valid(id,version)) return null;
        await using var conn = await Open(ct);
        await using var cmd = new NpgsqlCommand($"SELECT {DatasetColumns},csv_bytes,event_bytes FROM market_data.dataset_version WHERE owner_user_id=@owner AND dataset_id=@id AND dataset_version=@version AND (@direct OR NOT uses_direct) AND octet_length(csv_bytes)<=@bound AND octet_length(event_bytes)<=@bound",conn);
        Identity(cmd,owner,id,version); cmd.Parameters.AddWithValue("direct",allowDirect);
        cmd.Parameters.AddWithValue("bound",settings.MaxBytesPerRepresentation);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var payload = new DatasetPayload(Descriptor(r),r.GetFieldValue<byte[]>(4),r.GetFieldValue<byte[]>(5));
        DatasetIdentity.ValidatePayload(payload);
        return !allowDirect && payload.Descriptor.Manifest.Days.Any(x=>x.Provider=="deutsche-boerse") ? null : payload;
    }
    public async Task<IReadOnlyList<DatasetDescriptor>> ListAsync(Guid owner, bool allowDirect, int offset, int limit, CancellationToken ct)
    {
        if (offset is < 0 or > 10000 || limit is < 1 or > 100) throw new ArgumentException("Invalid dataset page.");
        await using var conn = await Open(ct);
        await using var cmd = new NpgsqlCommand($"SELECT {DatasetColumns} FROM market_data.dataset_version WHERE owner_user_id=@owner AND (@direct OR NOT uses_direct) ORDER BY created_at_utc DESC,dataset_id,dataset_version LIMIT @limit OFFSET @offset",conn);
        cmd.Parameters.AddWithValue("owner",owner); cmd.Parameters.AddWithValue("direct",allowDirect);
        cmd.Parameters.AddWithValue("limit",limit); cmd.Parameters.AddWithValue("offset",offset);
        await using var r = await cmd.ExecuteReaderAsync(ct); var items = new List<DatasetDescriptor>();
        while (await r.ReadAsync(ct))
        {
            var d = Descriptor(r);
            if (DatasetIdentity.Version(d.Manifest) != d.DatasetVersion) throw new DatasetFailure("DATASET_INTEGRITY_FAILED",503);
            if (allowDirect || !d.Manifest.Days.Any(x=>x.Provider=="deutsche-boerse")) items.Add(d);
        }
        return items;
    }
    public async Task<IReadOnlyList<IngestionSchedule>> SchedulesAsync(Guid owner, CancellationToken ct)
    {
        await using var conn = await Open(ct);
        await using var cmd = new NpgsqlCommand($"SELECT {ScheduleColumns} FROM market_data.ingestion_schedule WHERE owner_user_id=@owner ORDER BY venue,isin",conn);
        cmd.Parameters.AddWithValue("owner",owner);
        await using var r = await cmd.ExecuteReaderAsync(ct); var items = new List<IngestionSchedule>();
        while (await r.ReadAsync(ct)) items.Add(Schedule(r));
        return items;
    }
    public async Task<IngestionSchedule> ScheduleAsync(Guid owner, IngestionRequest request, CancellationToken ct)
    {
        if (request is null || request.Venue is null || request.Isin is null) throw new ArgumentException("Instrument required.");
        var key = TradeDay.Create(request.Venue,request.Isin,new(2000,1,1));
        await using var conn = await Open(ct); await using var tx = await conn.BeginTransactionAsync(ct);
        await LockOwner(conn,tx,owner,ct);
        await using (var quota = new NpgsqlCommand("SELECT count(*) FROM market_data.ingestion_schedule WHERE owner_user_id=@owner AND NOT (venue=@venue AND isin=@isin)",conn,tx))
        {
            quota.Parameters.AddWithValue("owner",owner); quota.Parameters.AddWithValue("venue",key.Venue);
            quota.Parameters.AddWithValue("isin",key.Isin);
            if ((long)(await quota.ExecuteScalarAsync(ct))! >= settings.MaxSchedulesPerOwner)
                throw new DatasetFailure("INGESTION_OWNER_QUOTA");
        }
        IngestionSchedule saved;
        await using (var cmd = new NpgsqlCommand($"""
            INSERT INTO market_data.ingestion_schedule(id,owner_user_id,venue,isin,include_today,next_due_utc)
            VALUES (@id,@owner,@venue,@isin,@today,now())
            ON CONFLICT(owner_user_id,venue,isin) DO UPDATE SET include_today=EXCLUDED.include_today
            RETURNING {ScheduleColumns}
            """,conn,tx))
        {
            cmd.Parameters.AddWithValue("id",Guid.NewGuid()); cmd.Parameters.AddWithValue("owner",owner);
            cmd.Parameters.AddWithValue("venue",key.Venue); cmd.Parameters.AddWithValue("isin",key.Isin);
            cmd.Parameters.AddWithValue("today",request.IncludeToday);
            await using var r = await cmd.ExecuteReaderAsync(ct); await r.ReadAsync(ct); saved = Schedule(r);
        }
        await tx.CommitAsync(ct); return saved;
    }
    public async Task<bool> RemoveScheduleAsync(Guid owner, Guid id, CancellationToken ct)
    {
        await using var conn = await Open(ct);
        await using var cmd = new NpgsqlCommand("DELETE FROM market_data.ingestion_schedule WHERE owner_user_id=@owner AND id=@id",conn);
        cmd.Parameters.AddWithValue("owner",owner); cmd.Parameters.AddWithValue("id",id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }
    public async Task<IngestionClaim?> ClaimAsync(Guid[] owners, CancellationToken ct)
    {
        if (owners.Length == 0) return null;
        await using var conn = await Open(ct);
        var lease = Guid.NewGuid();
        await using var cmd = new NpgsqlCommand($"""
            WITH candidate AS (
                SELECT s.id FROM market_data.ingestion_schedule s
                JOIN utilisateurs u ON u.id=s.owner_user_id
                WHERE s.owner_user_id=ANY(@owners) AND u.status='Active' AND s.next_due_utc<=now()
                ORDER BY s.next_due_utc,s.id LIMIT 1 FOR UPDATE OF s SKIP LOCKED
            )
            UPDATE market_data.ingestion_schedule t SET lease_token=@lease,next_due_utc=now()+interval '10 minutes'
            FROM candidate WHERE t.id=candidate.id
            RETURNING t.id,t.venue,t.isin,t.include_today,t.next_due_utc,t.last_run_utc,t.last_status,t.last_reason,t.owner_user_id
            """,conn);
        cmd.Parameters.AddWithValue("owners",NpgsqlDbType.Array | NpgsqlDbType.Uuid,owners);
        cmd.Parameters.AddWithValue("lease",lease);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new(r.GetGuid(8),Schedule(r),lease) : null;
    }
    public async Task CompleteAsync(IngestionClaim claim, string status, string? reason, CancellationToken ct)
    {
        await using var conn = await Open(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE market_data.ingestion_schedule SET lease_token=NULL,last_run_utc=now(),last_status=@status,
                last_reason=@reason,next_due_utc=now()+make_interval(secs=>@seconds)
            WHERE id=@id AND owner_user_id=@owner AND lease_token=@lease
            """,conn);
        cmd.Parameters.AddWithValue("status",status); cmd.Parameters.AddWithValue("reason",NpgsqlDbType.Text,(object?)reason??DBNull.Value);
        cmd.Parameters.AddWithValue("seconds",settings.ScheduleIntervalSeconds);
        cmd.Parameters.AddWithValue("id",claim.Schedule.Id); cmd.Parameters.AddWithValue("owner",claim.Owner);
        cmd.Parameters.AddWithValue("lease",claim.Lease);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
