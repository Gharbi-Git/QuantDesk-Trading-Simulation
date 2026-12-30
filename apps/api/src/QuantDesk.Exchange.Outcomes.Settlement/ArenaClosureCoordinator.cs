using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

namespace QuantDesk.Exchange.Outcomes.Settlement;

public sealed record ArenaClosureReport(ArenaSeal Seal, ArenaTerminalProgress FinancialState);

/// <summary>Explicit, bounded local-test close orchestration. One trusted caller per match;
/// stop all other writers. Does not provision journals, resolve absent prepared submissions,
/// advance lifecycle, score or start workers. An error always blocks scoring.</summary>
public sealed class ArenaClosureCoordinator
{
    private readonly ArenaMatchRepository repo;
    private readonly IArenaClosureTransport exchange;
    private readonly ArenaOrderDispatcher orders;
    private readonly ArenaCancellationDispatcher cancels;
    private readonly ArenaDeliveryConsumer consumer;
    private readonly ArenaTerminalReconciliation terminal;
    private readonly TimeProvider clock;
    private const int MaxCommands = 2048;

    public ArenaClosureCoordinator(string connectionString, IArenaClosureTransport transport, TimeProvider clock)
    {
        repo = new(connectionString, allowSharedLobby: true);
        exchange = transport ?? throw new ArgumentNullException(nameof(transport));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        orders = new(repo, exchange, clock);
        cancels = new(connectionString, exchange);
        consumer = new(connectionString, exchange);
        terminal = new(connectionString, exchange, clock);
    }

    public async Task<ArenaClosureReport> CloseAsync(Guid matchId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId);
        // Verify the persisted effective cutoff against the authenticated journal
        // before expiring any uncertain command or releasing any hold.
        var snapshot = await repo.ReadAsync(matchId,ct) ?? throw new KeyNotFoundException();
        var match = snapshot.Match;
        if (match.State != ArenaMatchState.Finalizing) throw new InvalidOperationException("Finalizing match required.");
        var early = match.EffectiveTradingEndsAtUtc < match.TradingEndsAtUtc;
        if (early && (exchange is not IArenaEarlyFreezeTransport fence ||
            ExchangeWire.ToUtc(await fence.FreezeAsync(ct)) != match.EffectiveTradingEndsAtUtc))
            throw new InvalidOperationException("Native early cutoff mismatch.");
        // Resolve stored intents first. DispatchAsync only recovers a submission after
        // expiry; absent receipt cannot authorize a new order or financial release.
        foreach (var id in await PendingAsync(matchId, false, ct))
            await orders.ExpireAsync(matchId, id, ct);
        foreach (var id in await PendingAsync(matchId, true, ct))
            await cancels.DispatchAsync(matchId, id, ct);
        await DrainAsync(matchId, ct);
        var financial = await terminal.ReconcileAsync(matchId, ct);
        int released = financial.ReleasedUnprepared;
        if (!financial.ReadyForScoring)
        {
            var work = await OpenOrdersAsync(matchId, ct);
            if (work.Count != financial.OutstandingOrders)
                throw new InvalidOperationException("Outstanding reservation set changed; retry closure.");
            foreach (var item in work)
            {
                if (item.ExistingCancel is not null)
                    throw new InvalidOperationException("Existing cancellation failed to close an active hold; investigate.");
                var commandId = Guid.NewGuid();
                await cancels.PrepareAsync(matchId, item.Owner, item.Order, commandId, ct);
                await cancels.DispatchAsync(matchId, commandId, ct);
            }
            await DrainAsync(matchId, ct);
            financial = await terminal.ReconcileAsync(matchId, ct);
            released += financial.ReleasedUnprepared;
            if (!financial.ReadyForScoring)
                throw new InvalidOperationException("Active holds remain; cannot seal for scoring.");
        }
        // Seal is serialized with all native commands, persisted before acknowledgement,
        // and refuses any remaining native resting orders. No new commands after seal.
        var seal = await exchange.SealAsync(ct);
        if ((early ? ExchangeWire.ToUtc(seal.FrozenAtMicros) != match.EffectiveTradingEndsAtUtc : seal.FrozenAtMicros != 0) ||
            seal.SealedAtMicros < (early ? seal.FrozenAtMicros : exchange.Scope.EndsAtMicros) || seal.SealedAtMicros > ExchangeWire.MaxUtcMicros || seal.HighWatermark != financial.ReconciledSequence)
            throw new InvalidOperationException("Seal and financial checkpoint disagree; scoring blocked.");
        var verified = await terminal.ReconcileAsync(matchId, ct);
        if (!verified.ReadyForScoring || verified.ReconciledSequence != seal.HighWatermark)
            throw new InvalidOperationException("Post-seal reconciliation failed.");
        return new(seal, verified with { ReleasedUnprepared = released + verified.ReleasedUnprepared });
    }

    private async Task DrainAsync(Guid matchId, CancellationToken ct)
    {
        for (int i = 0; i <= MaxCommands; i++)
        {
            var progress = await consumer.ProcessNextAsync(matchId, ct);
            if (progress.HighWatermark > MaxCommands) throw new InvalidOperationException("Unexpected journal command ceiling.");
            if (!progress.AppliedCommand)
            {
                if (progress.LastCommandSequence != progress.HighWatermark)
                    throw new InvalidOperationException("Journal drain did not reach head.");
                return;
            }
        }
        throw new InvalidOperationException("Journal drain limit exceeded.");
    }

    private async Task<ArenaMatch> RequireExpiredAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid matchId, CancellationToken ct)
    {
        var match = await ArenaCancellationDispatcher.LockMatchAsync(c, tx, matchId, exchange, ct);
        var now = clock.GetUtcNow();
        if (match.State != ArenaMatchState.Finalizing || now.Offset != TimeSpan.Zero || now < match.LastChangedAtUtc || now < match.EffectiveTradingEndsAtUtc!.Value)
            throw new InvalidOperationException("Expired finalizing match required.");
        return match;
    }

    private async Task<List<Guid>> PendingAsync(Guid matchId, bool cancellation, CancellationToken ct)
    {
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        await RequireExpiredAsync(c, tx, matchId, ct);
        var sql = cancellation
            ? "SELECT command_id FROM qd_arena.cancellation_intents WHERE match_id=@id AND receipt IS NULL ORDER BY command_id LIMIT 2049"
            : "SELECT order_id FROM qd_arena.dispatch_intents WHERE match_id=@id AND receipt IS NULL ORDER BY order_id LIMIT 2049";
        var ids = new List<Guid>();
        await using (var q = new NpgsqlCommand(sql, c, tx))
        {
            q.Parameters.AddWithValue("id", matchId);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        }
        if (ids.Count > MaxCommands) throw new InvalidOperationException("Too many pending intents.");
        await tx.CommitAsync(ct); return ids;
    }

    private sealed record Work(Guid Order, Guid Owner, Guid? ExistingCancel);
    private async Task<List<Work>> OpenOrdersAsync(Guid matchId, CancellationToken ct)
    {
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        var match = await RequireExpiredAsync(c, tx, matchId, ct);
        var items = new List<(Guid Order, Guid? Cancel)>();
        await using (var q = new NpgsqlCommand("""
            SELECT d.order_id,k.command_id FROM qd_arena.dispatch_intents d
            LEFT JOIN qd_arena.cancellation_intents k ON k.order_id=d.order_id
            WHERE d.match_id=@id ORDER BY d.order_id LIMIT 2049
            """, c, tx))
        {
            q.Parameters.AddWithValue("id", matchId);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) items.Add((r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1)));
        }
        if (items.Count > MaxCommands) throw new InvalidOperationException("Too many prepared orders.");
        var result = new List<Work>();
        foreach (var item in items)
        {
            var source = await consumer.ReadAuthorizedAsync(c, tx, match, item.Order, ct);
            if (source.Hold.Status != EquityReservationStatus.Active) continue;
            if (source.Receipt.Record.Accepted?.Submitted is null)
                throw new InvalidOperationException("Active hold lacks accepted submission.");
            result.Add(new(item.Order, source.Owner, item.Cancel));
        }
        await tx.CommitAsync(ct); return result;
    }
}
