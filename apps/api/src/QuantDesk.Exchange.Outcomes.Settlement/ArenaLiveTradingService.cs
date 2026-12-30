using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Application.Contracts;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.Portfolio.Infrastructure.Services;
using System.Text.Json;
using V = QuantDesk.Contracts.V2.Exchange;
using W = QuantDesk.Contracts.V1.Exchange;

namespace QuantDesk.Exchange.Outcomes.Settlement;

public sealed record ArenaPlayerOrder(Guid OrderId, string InstrumentId, string Side, long Quantity,
    decimal LimitPrice, long FilledQuantity, long RemainingQuantity, string ReservationStatus, string SubmissionState, bool SubmissionReconciled, Guid? CancellationCommandId, string? CancellationState, bool CancellationReconciled = false);
public sealed record ArenaPricePoint(int Step, decimal Price, DateTimeOffset AtUtc);
public sealed record ArenaPlayerMarket(string InstrumentId, int Step, decimal ReferencePrice, DateTimeOffset PlannedAtUtc,
    ArenaPricePoint[]? History = null, ArenaBookDepth? Book = null);
public sealed record ArenaPlayerDecision(Guid OrderId, Guid CommandId, string Decision, bool Reconciled);

public interface IArenaLiveTradingBackend
{
    Task<PortfolioAccountSnapshot> PortfolioAsync(Guid owner, Guid match, CancellationToken ct);
    Task<IReadOnlyList<ArenaPlayerOrder>> OrdersAsync(Guid owner, Guid match, CancellationToken ct);
    Task<ArenaPlayerMarket?> MarketAsync(Guid owner, Guid match, CancellationToken ct);
    Task<ArenaPlayerDecision> SubmitAsync(Guid owner, Guid match, Guid order, string side, long quantity, decimal price, CancellationToken ct);
    Task<ArenaPlayerDecision> CancelAsync(Guid owner, Guid match, Guid order, Guid command, CancellationToken ct);
}

/// <summary>Single configured match, local review only. No process startup or scheduler.
/// All mutations share the market runner's advisory lease. Other trusted writers must be stopped.
/// The exchange factory is trusted and must authenticate the exact persisted journal.</summary>
public sealed class ArenaLiveTradingService(string cs, Guid configuredMatch, TimeProvider clock,
    Func<ArenaTransportScope, Guid, IArenaCancellationTransport> connect) : IArenaLiveTradingBackend
{
    private readonly ArenaMatchRepository repo = new(cs, allowSharedLobby: true);
    private readonly DbContextOptions<QuantDeskDbContext> options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs).Options;
    // 64 submissions + at most one cancellation per order, leaving room in the
    // runner's 256-command participant allowance. Count reservations, not only successful sends.
    public const int ParticipantOrderLimit = 64;

    private async Task<(ArenaMatch Match, Guid Account)> OwnedAsync(Guid owner, Guid match, CancellationToken ct)
    {
        if (owner == Guid.Empty || match == Guid.Empty || match != configuredMatch) throw new KeyNotFoundException();
        var snapshot = await repo.ReadAsync(match, ct) ?? throw new KeyNotFoundException();
        var m = snapshot.Match;
        if (m.Mode != ArenaMode.PvP || !m.Participants.Any(p => p.Competitor.Kind == ArenaCompetitorKind.Human && p.Competitor.Id == owner))
            throw new KeyNotFoundException();
        return (m, ArenaPvpOrderPolicy.ResolveAccount(m, owner, m.SessionId));
    }

    public async Task<PortfolioAccountSnapshot> PortfolioAsync(Guid owner, Guid match, CancellationToken ct)
    {
        var owned = await OwnedAsync(owner, match, ct);
        return await new PortfolioSnapshotReader(options).ReadOwnedAsync(owner, owned.Account, ct) ?? throw new KeyNotFoundException();
    }

    public async Task<IReadOnlyList<ArenaPlayerOrder>> OrdersAsync(Guid owner, Guid match, CancellationToken ct)
    {
        var owned = await OwnedAsync(owner, match, ct);
        await using var c = await repo.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        await using var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options);
        await db.Database.UseTransactionAsync(tx, ct);
        var rows = await db.EquityOrderReservations.AsNoTracking().Where(r => r.AccountId == owned.Account && r.SessionId == owned.Match.SessionId)
            .OrderByDescending(r => r.CreatedAtUtc).ThenBy(r => r.OrderId).Take(ParticipantOrderLimit + 1).ToListAsync(ct);
        if (rows.Count > ParticipantOrderLimit) throw new InvalidOperationException("Local participant order bound exceeded.");
        var result = new List<ArenaPlayerOrder>();
        foreach (var row in rows)
        {
            await using var q = new NpgsqlCommand("""
                SELECT d.order_id,d.receipt,d.decision_sequence,coalesce(s.last_command_sequence,0),x.command_id,x.receipt,x.decision_sequence
                FROM qd_arena.order_admissions a
                LEFT JOIN qd_arena.dispatch_intents d ON d.order_id=a.order_id
                LEFT JOIN qd_arena.settlement_checkpoints s ON s.match_id=a.match_id
                LEFT JOIN qd_arena.cancellation_intents x ON x.order_id=a.order_id
                WHERE a.match_id=@match AND a.order_id=@order AND a.competitor_id=@owner
                """, c, tx);
            q.Parameters.AddWithValue("match", match); q.Parameters.AddWithValue("order", row.OrderId); q.Parameters.AddWithValue("owner", owner);
            await using var rd = await q.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) throw new InvalidDataException("Arena order lacks participant admission.");
            string state = rd.IsDBNull(0) ? "Reserved" : rd.IsDBNull(1) ? "PendingDecision" : Decision(rd.GetFieldValue<byte[]>(1));
            bool reconciled = !rd.IsDBNull(2) && rd.GetInt64(2) <= rd.GetInt64(3);
            Guid? cancel = rd.IsDBNull(4) ? null : rd.GetGuid(4);
            string? cancellation = cancel is null ? null : rd.IsDBNull(5) ? "PendingDecision" : Decision(rd.GetFieldValue<byte[]>(5));
            result.Add(new(row.OrderId, row.InstrumentId, row.Side.ToString(), row.OriginalQuantity, row.LimitPrice,
                row.FilledQuantity, row.RemainingQuantity, row.Status.ToString(), state, reconciled, cancel, cancellation, !rd.IsDBNull(6) && rd.GetInt64(6) <= rd.GetInt64(3)));
        }
        await tx.CommitAsync(ct);
        return result;

    }

    private static string Decision(byte[] bytes) => V.CommandReceipt.Parser.ParseFrom(bytes).Record.Accepted is not null ? "Accepted" : "Rejected";

    public async Task<ArenaPlayerMarket?> MarketAsync(Guid owner, Guid match, CancellationToken ct)
    {
        var owned = await OwnedAsync(owner, match, ct);
        await using var c = await repo.OpenAsync(ct);
        var cycles = new List<ArenaMarketCycle>();
        await using (var q = new NpgsqlCommand("SELECT plan FROM qd_arena.market_cycles WHERE match_id=@id ORDER BY step", c))
        {
            q.Parameters.AddWithValue("id", match); await using var reader=await q.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct))
            {
                var row=JsonSerializer.Deserialize<ArenaMarketCycle>(reader.GetString(0)) ?? throw new InvalidDataException("Invalid market cycle.");
                if(row.MatchId!=match || row.SessionId!=owned.Match.SessionId || row.PlannedTicks>clock.GetUtcNow().UtcTicks) throw new InvalidDataException("Market cycle identity or clock mismatch.");
                cycles.Add(row);
            }
        }
        if(cycles.Count==0) return null;
        var cycle=cycles[^1]; ArenaBookDepth? depth=null;
        if(owned.Match.IsTradingWindowOpen(clock.GetUtcNow()))
        {
            try
            {
                var launch=await ReadLaunchAsync(match,ct);
                var transport=connect(launch.Scope,launch.Epoch);
                try { if(transport is ArenaExchangeClient client) depth=await client.GetBookDepthAsync(ct); }
                finally { (transport as IDisposable)?.Dispose(); }
            }
            catch(Exception ex) when(ex is Grpc.Core.RpcException or IOException or InvalidOperationException or TimeoutException) { /* reference remains available; never invent executable quotes */ }
        }
        return new(cycle.InstrumentId,cycle.Step,cycle.ReferenceUnits/10000m,new(cycle.PlannedTicks,TimeSpan.Zero),
            cycles.Select(x=>new ArenaPricePoint(x.Step,x.ReferenceUnits/10000m,new(x.PlannedTicks,TimeSpan.Zero))).ToArray(),depth);
    }

    private async Task<(ArenaTransportScope Scope, Guid Epoch, Guid Registration)> ReadLaunchAsync(Guid match, CancellationToken ct)
    {
        await using var c = await repo.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using (var q = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE", c, tx))
        {
            q.Parameters.AddWithValue("id", match);
            if (await q.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException();
        }
        var m = (await ArenaMatchRepository.ReadCoreAsync(c, tx, match, ct) ?? throw new KeyNotFoundException()).Match;
        ArenaPvpOrderPolicy.RequireOpen(m, clock.GetUtcNow());
        var scope = await ArenaOrderDispatcher.ScopeForAsync(c, tx, m, ct);
        if (scope.LiquidityAccountId is null) throw new InvalidOperationException("Funded maker required.");
        Guid epoch, registration;
        await using (var q = new NpgsqlCommand("""
            SELECT l.journal_epoch,l.registration_id FROM qd_arena.market_launches l
            JOIN qd_arena.dispatch_journals j ON j.match_id=l.match_id AND j.journal_epoch=l.journal_epoch
            WHERE l.match_id=@id AND l.registration_confirmed AND EXISTS(SELECT 1 FROM qd_arena.market_cycles WHERE match_id=@id)
            """, c, tx))
        {
            q.Parameters.AddWithValue("id", match);
            await using var rd = await q.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) throw new InvalidOperationException("Registered launch and market plan required.");
            epoch = rd.GetGuid(0); registration = rd.GetGuid(1);
        }
        await tx.CommitAsync(ct);
        return (scope, epoch, registration);
    }

    private async Task<ArenaPlayerDecision> MutateAsync(Guid owner, Guid match, Guid order, Guid command,
        string? side, long quantity, decimal price, CancellationToken ct)
    {
        if (order == Guid.Empty || command == Guid.Empty || (side is null && order == command)) throw new ArgumentException("Invalid command identity.");
        var owned = await OwnedAsync(owner, match, ct);
        await using var guard = await repo.OpenAsync(ct);
        await using var lease = await guard.BeginTransactionAsync(ct);
        // Queue on the same per-match transaction lock instead of racing the maker
        // with repeated try-locks. Timeout is confined to this pre-admission step.
        await using (var timeout = new NpgsqlCommand("SET LOCAL lock_timeout = '4s'", guard, lease))
            await timeout.ExecuteNonQueryAsync(ct);
        await using (var q = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))", guard, lease))
        {
            q.Parameters.AddWithValue("key", $"qd-arena-market-run:{match:D}");
            try { await q.ExecuteNonQueryAsync(ct); }
            catch (PostgresException ex) when (ex.SqlState == "55P03")
            { throw new InvalidOperationException("Market busy; retry same command.", ex); }
        }
        await using (var reset = new NpgsqlCommand("SET LOCAL lock_timeout = DEFAULT", guard, lease))
            await reset.ExecuteNonQueryAsync(ct);
        if (await ArenaForfeitStore.ReadCoreAsync(guard,lease,match,ct) is not null)
            throw new InvalidOperationException("Competition forfeited; trading is closed.");
        var launch = await ReadLaunchAsync(match, ct);
        var transport = connect(launch.Scope, launch.Epoch);
        try
        {
            if (transport.Scope != launch.Scope || transport.JournalEpoch != launch.Epoch) throw new InvalidDataException("Wrong journal scope.");
            if (transport is ArenaExchangeClient client && (await client.GetStatusAsync(ct)).SealedAtUtcUnixMicros != 0)
                throw new InvalidOperationException("Journal already sealed.");
            var reg = await transport.GetCommandReceiptAsync(launch.Registration, ct) ?? throw new InvalidDataException("Registration missing.");
            OutcomeWire.ValidateReceipt(reg, launch.Epoch, launch.Registration);
            if (OutcomeWire.Sequence(reg.Record) != 1 || reg.Record.Accepted?.Registered?.Book is not W.BookKey book) throw new InvalidDataException("Registration invalid.");
            launch.Scope.RequireBook(book);
            var first = await transport.GetDeliveryBatchAsync(0, 1, ct);
            OutcomeWire.ValidateDelivery(first, launch.Epoch, 0, 1);
            if (first.Records.Count != 1 || !first.Records[0].Equals(reg.Record)) throw new InvalidDataException("Registration delivery mismatch.");
            if (command == launch.Registration) throw new InvalidOperationException("Command identity already used for registration.");
            V.CommandReceipt receipt;
            if (side is not null)
            {
                // Stable retry is exempt from the count, but payload and owner remain checked by admission.
                await using (var q = new NpgsqlCommand("""
                    SELECT count(*), coalesce(bool_or(order_id=@order AND competitor_id=@owner),false)
                    FROM qd_arena.order_admissions WHERE match_id=@id AND competitor_id IS NOT NULL
                    """, guard, lease))
                {
                    q.Parameters.AddWithValue("id", match); q.Parameters.AddWithValue("order", order); q.Parameters.AddWithValue("owner", owner);
                    await using var rd = await q.ExecuteReaderAsync(ct);
                    if (!await rd.ReadAsync(ct) || (rd.GetInt64(0) >= ParticipantOrderLimit && !rd.GetBoolean(1)))
                        throw new InvalidOperationException("Local match order limit reached.");
                }
                await using (var q = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM qd_arena.cancellation_intents WHERE command_id=@id) OR EXISTS(SELECT 1 FROM qd_arena.market_launches WHERE registration_id=@id)", guard, lease))
                {
                    q.Parameters.AddWithValue("id", order);
                    if (await q.ExecuteScalarAsync(ct) is true) throw new InvalidOperationException("Order identity already used.");
                }
                var instrument = launch.Scope.LiquidityInstrumentId ?? throw new InvalidOperationException("Instrument required.");
                var admission = new ArenaPvpOrderAdmissionService(repo, clock, [instrument]);
                await admission.ReserveAsync(match, owner, owned.Match.SessionId, order, instrument,
                    side == "Buy" ? EquityReservationSide.Buy : EquityReservationSide.Sell, quantity, price, ct);
                var dispatcher = new ArenaOrderDispatcher(repo, transport, clock);
                await dispatcher.PrepareAsync(match, order, ct);
                receipt = await dispatcher.DispatchAsync(match, order, ct);
            }
            else
            {
                await using (var q = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM qd_arena.order_admissions WHERE match_id=@id AND order_id=@order AND competitor_id=@owner)", guard, lease))
                {
                    q.Parameters.AddWithValue("id", match); q.Parameters.AddWithValue("order", order); q.Parameters.AddWithValue("owner", owner);
                    if (await q.ExecuteScalarAsync(ct) is not true) throw new KeyNotFoundException();
                }
                await using (var q = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@owner", guard, lease))
                {
                    q.Parameters.AddWithValue("owner", owner);
                    if (await q.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Active identity required.");
                }
                var dispatcher = new ArenaCancellationDispatcher(cs, transport);
                await dispatcher.PrepareAsync(match, owner, order, command, ct);
                receipt = await dispatcher.DispatchAsync(match, command, ct);
            }
            // Decision is durable; financial effects may lag. Bounded work per HTTP request.
            var target = OutcomeWire.Sequence(receipt.Record);
            var consumer = new ArenaDeliveryConsumer(cs, transport);
            bool reconciled = false;
            for (int i = 0; i < 8; i++)
            {
                var progress = await consumer.ProcessNextAsync(match, ct);
                if (progress.LastCommandSequence >= target) { reconciled = true; break; }
                if (!progress.AppliedCommand) break;
            }
            await lease.CommitAsync(ct);
            return new(order, command, receipt.Record.Accepted is not null ? "Accepted" : "Rejected", reconciled);
        }
        finally { (transport as IDisposable)?.Dispose(); }
    }

    public Task<ArenaPlayerDecision> SubmitAsync(Guid owner, Guid match, Guid order, string side, long quantity, decimal price, CancellationToken ct)
    {
        if (side is not ("Buy" or "Sell") || quantity is < 1 or > 100000 || price <= 0 || price > 1000000m || decimal.Round(price, 4) != price)
            throw new ArgumentException("Invalid limit order.");
        return MutateAsync(owner, match, order, order, side, quantity, price, ct);
    }
    public Task<ArenaPlayerDecision> CancelAsync(Guid owner, Guid match, Guid order, Guid command, CancellationToken ct) =>
        MutateAsync(owner, match, order, command, null, 0, 0, ct);
}
