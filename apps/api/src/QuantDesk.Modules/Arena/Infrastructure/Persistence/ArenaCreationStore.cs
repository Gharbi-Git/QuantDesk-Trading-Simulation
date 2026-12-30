using Npgsql;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

// Reuses the M13.2 local-test-only repository and its schema checks.
public sealed class ArenaCreationStore(ArenaMatchRepository repository) : IArenaCreationStore
{
    public async Task<ArenaCreationRecord?> ReadAsync(Guid matchId, CancellationToken ct = default)
    {
        var snapshot = await repository.ReadAsync(matchId, ct);
        return snapshot is null ? null : Map(snapshot);
    }

    public async Task<ArenaCreationRecord> CreateOrReadAsync(ArenaMatch candidate, CancellationToken ct = default)
    {
        try { return Map(await repository.CreateAsync(candidate, ct)); }
        catch (PostgresException e) when (e.SqlState == "23505" && e.SchemaName == "qd_arena" &&
            e.TableName == "arena_matches" && e.ConstraintName == "arena_matches_pkey")
        {
            // The failed insert transaction has been disposed. A separate read sees
            // the committed winner. Never swallow a session uniqueness violation.
            var winner = await ReadAsync(candidate.Id, ct);
            if (winner is null) throw;
            return winner;
        }
    }

    private static ArenaCreationRecord Map(ArenaMatchSnapshot snapshot) => new(snapshot.Match.Id,
        snapshot.Match.SessionId, snapshot.Match.Mode, snapshot.Match.Rules, snapshot.Match.CreatedAtUtc,
        snapshot.Match.State, snapshot.Version);
}
