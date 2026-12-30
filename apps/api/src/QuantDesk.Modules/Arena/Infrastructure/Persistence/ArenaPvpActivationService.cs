using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public sealed class ArenaCapacityException() : InvalidOperationException("All competition slots are occupied. Stay ready and retry shortly.") { }

public sealed record ArenaReadinessSnapshot(ArenaMatchSnapshot Snapshot, IReadOnlyList<Guid> ConfirmedUserIds);

/// <summary>Trusted internal review coordinator; local quantdesk_test only. userId must
/// come from an authenticated identity when a future boundary is implemented. No order admission.</summary>
public sealed class ArenaPvpActivationService(ArenaMatchRepository repository, TimeProvider clock,
    ArenaLiquidityFundingPolicy? liquidityPolicy = null, bool allowSharedExecution = false, int maxActiveMatches = 1)
{
    public async Task<ArenaReadinessSnapshot?> ReadAsync(Guid matchId, Guid userId, CancellationToken ct = default)
    {
        if (matchId == Guid.Empty || userId == Guid.Empty) return null;
        await using var c = await repository.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        // Match lock gives a coherent snapshot of the aggregate and consents.
        await using (var cmd = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR SHARE", c, tx))
        {
            cmd.Parameters.AddWithValue("id", matchId);
            if (await cmd.ExecuteScalarAsync(ct) is null) return null;
        }
        var snapshot = await ArenaMatchRepository.ReadCoreAsync(c, tx, matchId, ct);
        if (snapshot is null || snapshot.Match.Mode != ArenaMode.PvP ||
            snapshot.Match.Participants.Count != 2 || snapshot.Match.Participants.Any(p => p.Competitor.Kind != ArenaCompetitorKind.Human) ||
            !snapshot.Match.Participants.Any(p => p.Competitor.Id == userId)) return null;
        await RequireActiveAsync(c, tx, new[] { userId }, ct);
        var confirmations = await ReadConfirmationsAsync(c, tx, matchId, ct);
        await tx.CommitAsync(ct);
        return Result(snapshot, confirmations);
    }

    public async Task<ArenaReadinessSnapshot> ConfirmAsync(Guid matchId, Guid userId, long expectedVersion,
        CancellationToken ct = default)
    {
        if (userId == Guid.Empty || expectedVersion < 0) throw new ArgumentException("Valid user and version required.");
        await using var c = await repository.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var snapshot = await LockReadAsync(c, tx, matchId, ct);
        var match = snapshot.Match;
        if (!match.Participants.Any(p => p.Competitor.Id == userId))
            throw new InvalidOperationException("User is not a participant.");
        var confirmations = await ReadConfirmationsAsync(c, tx, matchId, ct);
        // Historical retry returns current state, never re-funds or restarts a match.
        if (confirmations.ContainsKey(userId))
        {
            await RequireActiveAsync(c, tx, new[] { userId }, ct);
            await tx.CommitAsync(ct);
            return Result(snapshot, confirmations);
        }
        if (snapshot.Version != expectedVersion) throw new ArenaConcurrencyException();
        if (match.State != ArenaMatchState.Waiting || match.Participants.Any(p => p.IsReady))
            throw new InvalidOperationException("New confirmation requires an unready Waiting match.");
        await RequireActiveAsync(c, tx, match.Participants.Select(p => p.Competitor.Id), ct);
        var now = Now(match, confirmations);
        if (ArenaPvpReadinessPolicy.IsExpired(match, now))
            throw new InvalidOperationException("Readiness deadline reached.");
        await using (var cmd = new NpgsqlCommand("INSERT INTO qd_arena.readiness_confirmations(match_id,competitor_id,confirmed_ticks) VALUES (@id,@user,@ticks)", c, tx))
        {
            cmd.Parameters.AddWithValue("id", matchId);
            cmd.Parameters.AddWithValue("user", userId);
            cmd.Parameters.AddWithValue("ticks", now.UtcTicks);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        confirmations.Add(userId, now);
        if (confirmations.Count == 2)
            await FundPairAsync(c, tx, snapshot, confirmations, now, ct);
        // Even the first consent advances the version; aggregate lifecycle timestamps
        // remain unchanged until funding/readiness, consent has its own timestamp.
        var saved = await ArenaMatchRepository.PersistCoreAsync(c, tx, match, expectedVersion, ct);
        await tx.CommitAsync(ct);
        return Result(saved, confirmations);
    }

    /// <summary>Trusted local lifecycle seam. Both reversible room intents are
    /// converted into financial consent and all three account geneses atomically.
    /// Do not expose this to HTTP until an authenticated native supervisor owns the lifecycle.</summary>
    public async Task<ArenaReadinessSnapshot> StartFromRoomAsync(Guid matchId, Guid userId,
        long expectedVersion, long firstRoomVersion, long secondRoomVersion, CancellationToken ct = default)
    {
        if (userId == Guid.Empty || expectedVersion < 0 || firstRoomVersion < 0 || secondRoomVersion < 0)
            throw new ArgumentException("Valid start identity and revisions required.");
        if (liquidityPolicy is null) throw new InvalidOperationException("Reviewed market maker policy required.");
        await using var c = await repository.OpenAsync(ct);
        // Shared financial activation requires the explicitly authorized hosted runtime.
        if (c.Database != "quantdesk_test" && (!allowSharedExecution || c.Database != "quantdesk"))
            throw new InvalidOperationException("Trusted shared lifecycle authorization required.");
        await using var tx = await c.BeginTransactionAsync(ct);
        if (allowSharedExecution)
        {
            // Serialize bounded native competition admission across HTTP hosts.
            if (maxActiveMatches is < 1 or > 3) throw new InvalidOperationException("Unsupported Arena capacity.");
            await using var slot = new NpgsqlCommand("SELECT pg_advisory_xact_lock(6130902)", c, tx);
            await slot.ExecuteNonQueryAsync(ct);
        }
        var snapshot = await LockReadAsync(c, tx, matchId, ct);
        var match = snapshot.Match;
        if (!match.Participants.Any(p => p.Competitor.Id == userId)) throw new KeyNotFoundException("Room not found.");
        await RequireActiveAsync(c, tx, match.Participants.Select(p => p.Competitor.Id), ct);
        var confirmations = await ReadConfirmationsAsync(c, tx, matchId, ct);
        // Match lock also protects room edits and leave. Exact revisions prevent
        // stale clicks from starting after another player toggled readiness.
        await using (var cmd = new NpgsqlCommand("SELECT first_ready,second_ready,first_version,second_version FROM qd_arena.room_intents WHERE match_id=@id", c, tx))
        {
            cmd.Parameters.AddWithValue("id", matchId);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct) || !rd.GetBoolean(0) || !rd.GetBoolean(1))
                throw new InvalidOperationException("Both room players must be ready.");
            if (rd.GetInt64(2) != firstRoomVersion || rd.GetInt64(3) != secondRoomVersion)
                throw new ArenaConcurrencyException();
        }
        if (match.State is ArenaMatchState.Warmup or ArenaMatchState.Countdown or ArenaMatchState.Running or ArenaMatchState.Finalizing or ArenaMatchState.Completed)
        {
            if (confirmations.Count != 2 || match.Participants.Any(p => !p.IsReady || p.TradingAccountId is null))
                throw new InvalidOperationException("Invalid activated room.");
            await tx.CommitAsync(ct);
            return Result(snapshot, confirmations);
        }
        if (allowSharedExecution)
        {
            await using var occupied = new NpgsqlCommand("SELECT count(*) FROM qd_arena.arena_matches WHERE mode=1 AND state IN (3,4,5,6) AND id<>@id", c, tx);
            occupied.Parameters.AddWithValue("id", matchId);
            if ((long)(await occupied.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("Missing capacity count.")) >= maxActiveMatches)
                throw new ArenaCapacityException();
        }
        if (snapshot.Version != expectedVersion) throw new ArenaConcurrencyException();
        if (match.State != ArenaMatchState.Waiting || confirmations.Count != 0 || match.Participants.Any(p => p.IsReady || p.TradingAccountId is not null))
            throw new InvalidOperationException("Unfunded waiting room required.");
        var now = Now(match, confirmations);
        if (ArenaPvpReadinessPolicy.IsExpired(match, now)) throw new InvalidOperationException("Readiness expired.");
        foreach (var participant in match.Participants)
        {
            await using var cmd = new NpgsqlCommand("INSERT INTO qd_arena.readiness_confirmations(match_id,competitor_id,confirmed_ticks) VALUES (@id,@user,@ticks)", c, tx);
            cmd.Parameters.AddWithValue("id", matchId);
            cmd.Parameters.AddWithValue("user", participant.Competitor.Id);
            cmd.Parameters.AddWithValue("ticks", now.UtcTicks);
            await cmd.ExecuteNonQueryAsync(ct);
            confirmations.Add(participant.Competitor.Id, now);
        }
        await FundPairAsync(c, tx, snapshot, confirmations, now, ct);
        var saved = await ArenaMatchRepository.PersistCoreAsync(c, tx, match, expectedVersion, ct);
        await tx.CommitAsync(ct);
        return Result(saved, confirmations);
    }

    private async Task FundPairAsync(NpgsqlConnection c, NpgsqlTransaction tx, ArenaMatchSnapshot snapshot,
        Dictionary<Guid,DateTimeOffset> confirmations, DateTimeOffset now, CancellationToken ct)
    {
        var match = snapshot.Match;
        var expectedVersion = snapshot.Version;
        if (liquidityPolicy is not null)
        {
            await new ArenaLiquidityAccountService(repository, clock, liquidityPolicy)
                .ProvisionCoreAsync(c, tx, snapshot, expectedVersion, ct);
            now = Now(match, confirmations);
            if (ArenaPvpReadinessPolicy.IsExpired(match, now))
                throw new InvalidOperationException("Readiness deadline reached during liquidity funding.");
        }
        // Fund both or neither on the normal matchmaking path. Existing M13.4
        // attachments are accepted only if independently verified pristine.
        await using var db = await EnlistAsync(c, tx, ct);
        foreach (var participant in match.Participants.ToArray())
        {
            var owner = participant.Competitor.Id;
            if (participant.TradingAccountId is Guid account)
                await ArenaAccountProvisioningService.VerifyPristineAsync(db, match, owner, account, ct);
            else
            {
                var created = CompteTrading.OpenArena(owner, match.Rules.StartingCash);
                db.ComptesTrading.Add(created);
                match.AttachTradingAccount(owner, created.Id, now);
            }
        }
        foreach (var participant in match.Participants.ToArray()) match.MarkReady(participant.Competitor.Id, now);
        match.BeginWarmup(now);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Trusted scheduler seam, not a participant command. One explicit target
    /// per call; early transitions reject. Expiry cancels only unconfirmed Waiting matches.</summary>
    public Task<ArenaMatchSnapshot> AdvanceAsync(Guid matchId, long expectedVersion,
        ArenaMatchState target, CancellationToken ct = default)
        => AdvanceCoreAsync(matchId, expectedVersion, target, null, ct);

    // Trusted settlement assembly only. A pre-launched journal uses the immutable
    // countdown deadline, never the wall-clock time at which an RPC returns.
    internal Task<ArenaMatchSnapshot> StartPreparedAsync(Guid matchId, long expectedVersion,
        Guid journalEpoch, CancellationToken ct)
    {
        if (journalEpoch == Guid.Empty) throw new ArgumentException("Journal epoch required.");
        return AdvanceCoreAsync(matchId, expectedVersion, ArenaMatchState.Running, journalEpoch, ct);
    }

    private async Task<ArenaMatchSnapshot> AdvanceCoreAsync(Guid matchId, long expectedVersion,
        ArenaMatchState target, Guid? preparedEpoch, CancellationToken ct)
    {
        if (expectedVersion < 0 || target is not (ArenaMatchState.Countdown or ArenaMatchState.Running or ArenaMatchState.Cancelled))
            throw new ArgumentException("Invalid lifecycle target or version.");
        await using var c = await repository.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var snapshot = await LockReadAsync(c, tx, matchId, ct);
        var match = snapshot.Match;
        var confirmations = await ReadConfirmationsAsync(c, tx, matchId, ct);
        if (target != ArenaMatchState.Cancelled && confirmations.Count != 2)
            throw new InvalidOperationException("Two persisted confirmations are required.");
        if (match.State == target)
        {
            await tx.CommitAsync(ct);
            return snapshot;
        }
        if (snapshot.Version != expectedVersion) throw new ArenaConcurrencyException();
        if (target == ArenaMatchState.Cancelled)
        {
            var now = Now(match, confirmations);
            if (!ArenaPvpReadinessPolicy.IsExpired(match, now))
                throw new InvalidOperationException("Only expired Waiting matches can be cancelled by this command.");
            match.CancelBeforeStart(now);
        }
        else
        {
            if ((target == ArenaMatchState.Countdown && match.State != ArenaMatchState.Warmup) ||
                (target == ArenaMatchState.Running && match.State != ArenaMatchState.Countdown))
                throw new InvalidOperationException("Lifecycle stages cannot be skipped or reopened.");
            await RequireActiveAsync(c, tx, match.Participants.Select(p => p.Competitor.Id), ct);
            await using var db = await EnlistAsync(c, tx, ct);
            foreach (var participant in match.Participants)
            {
                if (!participant.IsReady || participant.TradingAccountId is not Guid account)
                    throw new InvalidOperationException("Funded ready participants required.");
                await ArenaAccountProvisioningService.VerifyPristineAsync(db, match, participant.Competitor.Id, account, ct);
            }
            var now = Now(match, confirmations);
            if (target == ArenaMatchState.Countdown) match.BeginCountdown(now);
            else
            {
                // The legacy scheduler cannot bypass a prepared launch. Hold the
                // match row throughout; launch preparation takes the same lock.
                await using var launch = new NpgsqlCommand("SELECT journal_epoch,registration_confirmed FROM qd_arena.market_launches WHERE match_id=@id FOR SHARE", c, tx);
                launch.Parameters.AddWithValue("id", matchId);
                await using var rd = await launch.ExecuteReaderAsync(ct);
                var exists = await rd.ReadAsync(ct);
                if (preparedEpoch is Guid epoch)
                {
                    if (!exists || rd.GetGuid(0) != epoch || !rd.GetBoolean(1))
                        throw new InvalidOperationException("Confirmed prepared launch required.");
                    var scheduled = match.CountdownEndsAtUtc ?? throw new InvalidOperationException("Countdown deadline required.");
                    now = Now(match, confirmations);
                    // Explicitly bounded local scheduler tolerance; never silently
                    // extend the native window or start after a long interruption.
                    if (now < scheduled || now - scheduled > TimeSpan.FromSeconds(1))
                        throw new InvalidOperationException("Prepared start outside the local scheduler tolerance.");
                    match.Start(scheduled);
                }
                else
                {
                    if (exists) throw new InvalidOperationException("Prepared launch requires authenticated start.");
                    match.Start(now);
                }
            }
        }
        var saved = await ArenaMatchRepository.PersistCoreAsync(c, tx, match, expectedVersion, ct);
        await tx.CommitAsync(ct);
        return saved;
    }

    private DateTimeOffset Now(ArenaMatch match, Dictionary<Guid,DateTimeOffset> confirmations)
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        if (now < match.LastChangedAtUtc || confirmations.Values.Any(t => t > now))
            throw new InvalidOperationException("Match clock cannot move backwards.");
        return now;
    }

    private static async Task<ArenaMatchSnapshot> LockReadAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        if (id == Guid.Empty) throw new ArgumentException("Match ID required.");
        await using (var cmd = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE", c, tx))
        {
            cmd.Parameters.AddWithValue("id", id);
            if (await cmd.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Arena match not found.");
        }
        var snapshot = await ArenaMatchRepository.ReadCoreAsync(c, tx, id, ct) ?? throw new KeyNotFoundException("Arena match not found.");
        if (snapshot.Match.Mode != ArenaMode.PvP || snapshot.Match.Participants.Count != 2 ||
            snapshot.Match.Participants.Any(p => p.Competitor.Kind != ArenaCompetitorKind.Human))
            throw new InvalidOperationException("A paired human PvP match is required.");
        return snapshot;
    }

    private static async Task<Dictionary<Guid,DateTimeOffset>> ReadConfirmationsAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT competitor_id,confirmed_ticks FROM qd_arena.readiness_confirmations WHERE match_id=@id", c, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var result = new Dictionary<Guid,DateTimeOffset>();
        while (await reader.ReadAsync(ct)) result.Add(reader.GetGuid(0), new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero));
        return result;
    }

    private static ArenaReadinessSnapshot Result(ArenaMatchSnapshot snapshot, Dictionary<Guid,DateTimeOffset> confirmations)
        => new(snapshot, Array.AsReadOnly(snapshot.Match.Participants.Select(p => p.Competitor.Id).Where(confirmations.ContainsKey).ToArray()));

    private static async Task RequireActiveAsync(NpgsqlConnection c, NpgsqlTransaction tx, IEnumerable<Guid> users, CancellationToken ct)
    {
        foreach (var user in users.OrderBy(x => x))
        {
            await using var cmd = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@id FOR SHARE", c, tx);
            cmd.Parameters.AddWithValue("id", user);
            if (await cmd.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Active local human identity required.");
        }
    }

    private static async Task<QuantDeskDbContext> EnlistAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options;
        var db = new QuantDeskDbContext(options);
        try { await db.Database.UseTransactionAsync(tx, ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
}
