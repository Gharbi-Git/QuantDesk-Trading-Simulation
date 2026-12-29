using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Domain.Entities;

namespace QuantDesk.Modules.MarketData.Infrastructure.Persistence;

// Dedicated M01 SQL migration; deliberately does not alter the shared EF model/snapshot.
public sealed class PostgresArchiveIndex(string connectionString) : IArchiveIndex
{
    public async Task<ArchiveIndex?> ReadAsync(TradeDay day, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT archive_index::text FROM market_data.trade_day_cache WHERE venue=@venue AND isin=@isin AND utc_day=@day", connection);
        Keys(command, day);
        var value = await command.ExecuteScalarAsync(ct);
        return value is string s ? JsonSerializer.Deserialize<ArchiveIndex>(s) ?? throw new InvalidDataException("Invalid market archive index.") : null;
    }
    public async Task WriteAsync(TradeDay day, ArchiveIndex index, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO market_data.trade_day_cache(venue, isin, utc_day, archive_index)
            VALUES (@venue, @isin, @day, @payload)
            ON CONFLICT (venue, isin, utc_day) DO UPDATE SET archive_index=EXCLUDED.archive_index, updated_at=now()
            """, connection);
        Keys(command, day);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(index));
        await command.ExecuteNonQueryAsync(ct);
    }
    private static void Keys(NpgsqlCommand command, TradeDay day)
    {
        command.Parameters.AddWithValue("venue", day.Venue);
        command.Parameters.AddWithValue("isin", day.Isin);
        command.Parameters.AddWithValue("day", NpgsqlDbType.Date, day.Date);
    }
}
