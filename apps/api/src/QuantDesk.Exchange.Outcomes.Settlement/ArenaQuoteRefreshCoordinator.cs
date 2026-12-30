using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.Portfolio.Infrastructure.Services;

namespace QuantDesk.Exchange.Outcomes.Settlement;

public sealed class ArenaTickElapsedException() : InvalidOperationException("Market tick elapsed; retry refresh.");

public sealed record ArenaQuoteRefreshReport(int Step, long ReferenceUnits, int Planned, long ReconciledSequence);

/// <summary>Explicit, local-test-only market tick. One isolated exchange and stopped competing
/// writers required. Advisory transaction lock serializes refresh callers only. No hosted worker,
/// public API, engine provisioning or settlement bypass. Uncertain outcomes block replacement.</summary>
public sealed class ArenaQuoteRefreshCoordinator
{
    private const int MaxCommands = 2048; // consistent with existing closure ceiling
    private readonly ArenaMatchRepository repo;
    private readonly IArenaCancellationTransport exchange;
    private readonly TimeProvider clock;
    private readonly ArenaMarketPolicy policy;
    private readonly ArenaMarketPlanStore planner;
    private readonly ArenaOrderDispatcher dispatch;
    private readonly ArenaCancellationDispatcher cancel;
    private readonly ArenaDeliveryConsumer consumer;
    private readonly ArenaPvpOrderAdmissionService admission;

    public ArenaQuoteRefreshCoordinator(string connectionString, IArenaCancellationTransport transport,
        TimeProvider clock, ArenaMarketPolicy policy)
    {
        repo = new(connectionString, allowSharedLobby: true);
        exchange = transport ?? throw new ArgumentNullException(nameof(transport));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.policy = policy ?? throw new ArgumentNullException(nameof(policy)); policy.Validate();
        exchange.Scope.Validate(); ExchangeWire.ValidateEpoch(exchange.JournalEpoch);
        if (exchange.Scope.LiquidityAccountId is null || exchange.Scope.LiquidityInstrumentId is not string instrument)
            throw new ArgumentException("Maker-enabled exchange required.");
        planner = new(connectionString, exchange, clock, policy);
        dispatch = new(repo, exchange, clock); cancel = new(connectionString, exchange);
        consumer = new(connectionString, exchange); admission = new(repo, clock, new[] { instrument });
    }

    public async Task<ArenaQuoteRefreshReport> RefreshAsync(Guid matchId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId);
        // Separate connection: the lock survives individual committed financial operations,
        // and is automatically released on transaction disposal even after exceptions.
        await using var guard = await repo.OpenAsync(ct);
        await using var lease = await guard.BeginTransactionAsync(ct);
        await using (var q = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(hashtextextended(@key,0))", guard, lease))
        {
            q.Parameters.AddWithValue("key", $"qd-arena-refresh:{matchId:D}");
            if (await q.ExecuteScalarAsync(ct) is not true) throw new InvalidOperationException("Market refresh already in progress.");
        }
        var snapshot = await InspectAsync(matchId, true, ct);
        var prior = snapshot.Plan;
        // Resolve earlier maker commands before consuming deliveries. Never transmit a stale
        // prepared submission without a durable receipt. Current-tick retries retain the UUID.
        foreach (var w in snapshot.Work.Where(w => w.Prepared && !w.Decided))
        {
            if (prior is not null && prior.Step == CurrentStep())
                await dispatch.DispatchBeforeAsync(matchId, w.Id, TickEnd(prior.Step), ct);
            else await dispatch.ExpireAsync(matchId, w.Id, ct);
        }
        foreach (var w in snapshot.Work.Where(w => w.CancelId.HasValue && !w.CancelDecided))
            await cancel.DispatchAsync(matchId, w.CancelId!.Value, ct);
        if (exchange is IArenaExpiryTransport)
        {
            // Retry original player command IDs; no new orders or cancellations.
            await using var pendingConnection = await repo.OpenAsync(ct);
            var playerOrders = new List<Guid>(); var playerCancels = new List<Guid>();
            await using (var query = new NpgsqlCommand("""
                SELECT d.order_id FROM qd_arena.dispatch_intents d JOIN qd_arena.order_admissions a ON a.order_id=d.order_id
                WHERE d.match_id=@id AND a.competitor_id IS NOT NULL AND d.receipt IS NULL ORDER BY d.order_id
                """,pendingConnection))
            {
                query.Parameters.AddWithValue("id",matchId); await using var reader=await query.ExecuteReaderAsync(ct);
                while(await reader.ReadAsync(ct)) playerOrders.Add(reader.GetGuid(0));
            }
            await using (var query = new NpgsqlCommand("""
                SELECT k.command_id FROM qd_arena.cancellation_intents k JOIN qd_arena.order_admissions a ON a.order_id=k.order_id
                WHERE k.match_id=@id AND a.competitor_id IS NOT NULL AND k.receipt IS NULL ORDER BY k.command_id
                """,pendingConnection))
            {
                query.Parameters.AddWithValue("id",matchId); await using var reader=await query.ExecuteReaderAsync(ct);
                while(await reader.ReadAsync(ct)) playerCancels.Add(reader.GetGuid(0));
            }
            foreach(var id in playerOrders) await dispatch.DispatchAsync(matchId,id,ct);
            foreach(var id in playerCancels) await cancel.DispatchAsync(matchId,id,ct);
        }
        await DrainAsync(matchId, ct);
        snapshot = await InspectAsync(matchId, false, ct);
        prior = snapshot.Plan;
        if (prior is not null && prior.Step < snapshot.Step)
        {
            // Old unprepared holds are safe to release only with the match lock and verified
            // absence of a dispatch intent. Prepared holds require a journal decision instead.
            await ReleaseUnpreparedAsync(matchId, prior, ct);
            snapshot = await InspectAsync(matchId, false, ct);
            foreach (var w in snapshot.Work.Where(w => w.Status == EquityReservationStatus.Active))
            {
                if (!w.Prepared || !w.Decided || w.CancelId.HasValue)
                    throw new InvalidOperationException("Old quote has unresolved or rejected cancellation; hold retained.");
                await cancel.PrepareAsync(matchId, snapshot.Owner, w.Id, Guid.NewGuid(), ct);
                // Read the persisted ID again after prepare; if a reply is lost a retry uses it.
                var persisted = (await InspectAsync(matchId, false, ct)).Work.Single(x => x.Id == w.Id);
                await cancel.DispatchAsync(matchId, persisted.CancelId!.Value, ct);
                await DrainAsync(matchId, ct);
            }
            if ((await InspectAsync(matchId, false, ct)).Work.Any(w => w.Status == EquityReservationStatus.Active))
                throw new InvalidOperationException("Old maker holds remain; replacement blocked.");
        }
        var plan = await planner.PlanCurrentAsync(matchId, ct);
        foreach (var quote in plan.Quotes)
        {
            RequireStep(plan.Step);
            // Existing historical reservation is an idempotent read. Never replenish a filled
            // or released quote during the same tick; a new tick generates a new UUID.
            var reserved = await admission.ReserveLiquidityAsync(matchId, plan.SessionId, quote.OrderId,
                plan.InstrumentId, quote.Quote.Side, quote.Quote.Quantity, quote.Quote.LimitPrice, ct);
            if (reserved.Reservation.Status != EquityReservationStatus.Active) continue;
            var work = (await InspectAsync(matchId, false, ct)).Work.Single(w => w.Id == quote.OrderId);
            if (!work.Prepared)
            {
                RequireStep(plan.Step);
                await dispatch.PrepareAsync(matchId, quote.OrderId, ct);
            }
            RequireStep(plan.Step);
            await dispatch.DispatchBeforeAsync(matchId, quote.OrderId, TickEnd(plan.Step), ct);
            await DrainAsync(matchId, ct);
        }
        long cursor = await DrainAsync(matchId, ct);
        RequireStep(plan.Step);
        await lease.CommitAsync(ct);
        return new(plan.Step, plan.ReferenceUnits, plan.Quotes.Length, cursor);
    }

    private int CurrentStep() => policy.StepAt(ExchangeWire.ToUtc(exchange.Scope.StartsAtMicros),
        ExchangeWire.ToUtc(exchange.Scope.EndsAtMicros), clock.GetUtcNow());
    private void RequireStep(int step)
    {
        if (CurrentStep() != step) throw new ArenaTickElapsedException();
    }
    private DateTimeOffset TickEnd(int step)
    {
        var end = ExchangeWire.ToUtc(exchange.Scope.EndsAtMicros);
        var start = ExchangeWire.ToUtc(exchange.Scope.StartsAtMicros);
        long elapsed = checked((step + 1L) * policy.IntervalSeconds * TimeSpan.TicksPerSecond);
        return elapsed >= end.UtcTicks - start.UtcTicks ? end : start.AddTicks(elapsed);
    }
    private async Task<long> DrainAsync(Guid matchId, CancellationToken ct)
    {
        for (int i = 0; i <= MaxCommands; i++)
        {
            var p = await consumer.ProcessNextAsync(matchId, ct);
            if (p.HighWatermark > MaxCommands) throw new InvalidOperationException("Journal exceeds local closure ceiling.");
            if (!p.AppliedCommand)
            {
                if (p.LastCommandSequence != p.HighWatermark) throw new InvalidOperationException("Journal not drained.");
                return p.LastCommandSequence;
            }
        }
        throw new InvalidOperationException("Reconciliation limit exceeded.");
    }

    private sealed record Work(Guid Id, EquityReservationStatus Status, bool Prepared, bool Decided, Guid? CancelId, bool CancelDecided);
    private sealed record Snapshot(int Step, Guid Owner, ArenaMarketCycle? Plan, List<Work> Work);

    private async Task<(ArenaMatch Match, ArenaMakerBinding Maker)> LockAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        await using (var q = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE", c, tx))
        {
            q.Parameters.AddWithValue("id", id);
            if (await q.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Match not found.");
        }
        var match = (await ArenaMatchRepository.ReadCoreAsync(c, tx, id, ct))!.Match;
        ArenaPvpOrderPolicy.RequireOpen(match, clock.GetUtcNow());
        var maker = await ArenaFinancialScope.ReadMakerAsync(c, tx, match, ct) ?? throw new InvalidOperationException("Funded maker required.");
        if (await ArenaOrderDispatcher.ScopeForAsync(c, tx, match, ct) != exchange.Scope) throw new InvalidOperationException("Market scope mismatch.");
        await ArenaFinancialScope.RequireMakerIdentityAsync(c, tx, maker, ct);
        foreach (var p in match.Participants.OrderBy(p => p.Competitor.Id))
        {
            await using var q = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@id FOR SHARE", c, tx);
            q.Parameters.AddWithValue("id", p.Competitor.Id);
            if (await q.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Active players required.");
        }
        return (match, maker);
    }
    private async Task<ArenaMarketCycle?> LatestAsync(NpgsqlConnection c, NpgsqlTransaction tx, ArenaMatch match, ArenaMakerBinding maker, int step, CancellationToken ct)
    {
        await using var q = new NpgsqlCommand("SELECT step,policy,plan FROM qd_arena.market_cycles WHERE match_id=@id ORDER BY step DESC LIMIT 1", c, tx);
        q.Parameters.AddWithValue("id", match.Id);
        await using var r = await q.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        if (r.GetString(1) != JsonSerializer.Serialize(policy)) throw new InvalidOperationException("Immutable market policy conflict.");
        var p = JsonSerializer.Deserialize<ArenaMarketCycle>(r.GetString(2)) ?? throw new InvalidDataException("Missing quote plan.");
        if (p.Step != r.GetInt32(0) || p.Step > step || p.MatchId != match.Id || p.SessionId != match.SessionId ||
            p.MakerAccountId != maker.Account || p.InstrumentId != maker.Instrument || p.JournalEpoch != exchange.JournalEpoch ||
            p.PlannedTicks > clock.GetUtcNow().UtcTicks || p.ReferenceUnits != policy.ReferenceAt(p.Step) ||
            p.Quotes is null || p.Quotes.Length > 2 * policy.Levels || p.Quotes.Any(x => x.OrderId == Guid.Empty) ||
            p.Quotes.Select(x => x.OrderId).Distinct().Count() != p.Quotes.Length ||
            !p.Quotes.Select(x => x.Quote).SequenceEqual(policy.Plan(p.Step, p.CashUnits, p.Shares, p.Shares)))
            throw new InvalidOperationException("Invalid persisted plan or clock regression.");
        return p;
    }
    private async Task<Snapshot> InspectAsync(Guid id, bool bind, CancellationToken ct)
    {
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        var (match, maker) = await LockAsync(c, tx, id, ct);
        int step = CurrentStep();
        var prior = await LatestAsync(c, tx, match, maker, step, ct);
        await using (var q = new NpgsqlCommand("SELECT opening_price FROM qd_arena.liquidity_accounts WHERE match_id=@id", c, tx))
        {
            q.Parameters.AddWithValue("id", id);
            if (await q.ExecuteScalarAsync(ct) is not decimal opening || opening != policy.ReferenceAt(0)/10000m)
                throw new InvalidOperationException("Reference and funded opening price conflict.");
        }
        Guid? epoch;
        await using (var q = new NpgsqlCommand("SELECT journal_epoch FROM qd_arena.dispatch_journals WHERE match_id=@id", c, tx))
        { q.Parameters.AddWithValue("id", id); epoch = (Guid?)await q.ExecuteScalarAsync(ct); }
        if (epoch is null && bind)
        {
            // Only a clean, pre-registered or empty journal may be adopted before first dispatch.
            var page = await exchange.GetDeliveryBatchAsync(0, 1, ct);
            OutcomeWire.ValidateDelivery(page, exchange.JournalEpoch, 0, 1);
            if (page.HighWatermark > 1 || page.Records.Any(r => r.Accepted?.Registered?.Book is null))
                throw new InvalidOperationException("Initial maker journal must be empty or contain only its book registration.");
            foreach (var r in page.Records) exchange.Scope.RequireBook(r.Accepted.Registered.Book);
            await using var q = new NpgsqlCommand("INSERT INTO qd_arena.dispatch_journals(match_id,journal_epoch) VALUES (@id,@epoch)", c, tx);
            q.Parameters.AddWithValue("id", id); q.Parameters.AddWithValue("epoch", exchange.JournalEpoch); await q.ExecuteNonQueryAsync(ct);
            epoch = exchange.JournalEpoch;
        }
        if (epoch != exchange.JournalEpoch) throw new InvalidOperationException("Market journal epoch conflict.");
        var work = await ReadWorkAsync(c, tx, match, maker, prior, ct);
        await tx.CommitAsync(ct); return new(step, maker.Owner, prior, work);
    }
    private static async Task<List<Work>> ReadWorkAsync(NpgsqlConnection c, NpgsqlTransaction tx, ArenaMatch match,
        ArenaMakerBinding maker, ArenaMarketCycle? plan, CancellationToken ct)
    {
        var rows = new Dictionary<Guid,(bool Prepared,bool Decided,Guid? Cancel,bool CancelDecided)>();
        await using (var q = new NpgsqlCommand("""
            SELECT a.order_id,d.order_id IS NOT NULL,d.receipt IS NOT NULL,k.command_id,k.receipt IS NOT NULL
            FROM qd_arena.order_admissions a LEFT JOIN qd_arena.dispatch_intents d ON d.order_id=a.order_id
            LEFT JOIN qd_arena.cancellation_intents k ON k.order_id=a.order_id
            WHERE a.match_id=@id AND a.owner_id=@owner
            """, c, tx))
        {
            q.Parameters.AddWithValue("id", match.Id); q.Parameters.AddWithValue("owner", maker.Owner);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) rows.Add(r.GetGuid(0),(r.GetBoolean(1),r.GetBoolean(2),r.IsDBNull(3)?null:r.GetGuid(3),r.GetBoolean(4)));
        }
        await using var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options);
        await db.Database.UseTransactionAsync(tx, ct);
        var holds = await db.EquityOrderReservations.AsNoTracking().Where(h=>h.AccountId==maker.Account).ToListAsync(ct);
        if (holds.Count != rows.Count) throw new InvalidOperationException("Untracked maker reservation.");
        var quotes = plan?.Quotes.ToDictionary(q=>q.OrderId) ?? new Dictionary<Guid,ArenaPlannedQuote>();
        var result = new List<Work>();
        foreach (var h in holds)
        {
            if (!rows.TryGetValue(h.OrderId, out var row) || h.SessionId != match.SessionId || h.InstrumentId != maker.Instrument)
                throw new InvalidOperationException("Maker hold provenance mismatch.");
            if (!quotes.TryGetValue(h.OrderId,out var q))
            {
                if (h.Status == EquityReservationStatus.Active || (row.Prepared && !row.Decided) || (row.Cancel.HasValue && !row.CancelDecided))
                    throw new InvalidOperationException("Active or uncertain hold outside latest quote plan.");
                continue;
            }
            if (h.Side != q.Quote.Side || h.OriginalQuantity != q.Quote.Quantity || h.LimitPrice != q.Quote.LimitPrice)
                throw new InvalidOperationException("Quote reservation payload conflict.");
            result.Add(new(h.OrderId,h.Status,row.Prepared,row.Decided,row.Cancel,row.CancelDecided));
        }
        return result.OrderBy(w=>w.Id).ToList();
    }
    private async Task ReleaseUnpreparedAsync(Guid id, ArenaMarketCycle old, CancellationToken ct)
    {
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        var (match,maker) = await LockAsync(c,tx,id,ct);
        int step = CurrentStep();
        var latest = await LatestAsync(c,tx,match,maker,step,ct);
        if (latest is null || latest.Step != old.Step || latest.Step >= step) throw new InvalidOperationException("Old quote plan changed.");
        var work = await ReadWorkAsync(c,tx,match,maker,latest,ct);
        await using var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options);
        await db.Database.UseTransactionAsync(tx,ct);
        var account = await PortfolioReservationService.LockOwnedAccountAsync(db,maker.Owner,maker.Account,ct);
        foreach (var w in work.Where(w=>!w.Prepared && w.Status==EquityReservationStatus.Active))
        {
            if (w.CancelId.HasValue || await exchange.GetCommandReceiptAsync(w.Id,ct) is not null)
                throw new InvalidOperationException("Unprepared quote has unexpected exchange evidence.");
            var hold = await db.EquityOrderReservations.SingleAsync(h=>h.OrderId==w.Id,ct);
            if (hold.FilledQuantity!=0 || hold.Status!=EquityReservationStatus.Active) throw new InvalidOperationException("Unprepared quote state conflict.");
            hold.Release(); account.AdvanceReservationVersion();
        }
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
}
