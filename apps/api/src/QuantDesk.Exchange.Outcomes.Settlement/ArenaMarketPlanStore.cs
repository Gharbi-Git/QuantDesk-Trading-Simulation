using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

namespace QuantDesk.Exchange.Outcomes.Settlement;

public sealed record ArenaPlannedQuote(Guid OrderId, ArenaMarketQuote Quote);
public sealed record ArenaMarketCycle(Guid MatchId, Guid SessionId, Guid MakerAccountId, string InstrumentId,
    Guid JournalEpoch, int Step, long ReferenceUnits, long CashUnits, long Shares, long PlannedTicks, ArenaPlannedQuote[] Quotes);

/// <summary>Local-test-only quote planning, not order authorization. Caller must stop competing
/// financial/engine writers. Does not cancel, reserve, send, schedule or enable a public API.</summary>
public sealed class ArenaMarketPlanStore
{
    private readonly ArenaMatchRepository repo;
    private readonly IArenaDispatchTransport exchange;
    private readonly TimeProvider clock;
    private readonly ArenaMarketPolicy policy;
    public ArenaMarketPlanStore(string connectionString, IArenaDispatchTransport transport, TimeProvider clock, ArenaMarketPolicy policy)
    {
        repo = new(connectionString, allowSharedLobby: true); exchange = transport ?? throw new ArgumentNullException(nameof(transport));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.policy = policy ?? throw new ArgumentNullException(nameof(policy)); policy.Validate();
        ExchangeWire.ValidateEpoch(exchange.JournalEpoch); exchange.Scope.Validate();
    }
    public async Task<ArenaMarketCycle> PlanCurrentAsync(Guid matchId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId);
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        await using (var q = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId);
            if (await q.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Match not found.");
        }
        var match = (await ArenaMatchRepository.ReadCoreAsync(c,tx,matchId,ct))!.Match;
        var maker = await ArenaFinancialScope.ReadMakerAsync(c,tx,match,ct) ?? throw new InvalidOperationException("Funded maker required.");
        await ArenaFinancialScope.RequireMakerIdentityAsync(c,tx,maker,ct);
        if (await ArenaOrderDispatcher.ScopeForAsync(c,tx,match,ct) != exchange.Scope) throw new InvalidOperationException("Market transport scope mismatch.");
        foreach (var p in match.Participants.OrderBy(p=>p.Competitor.Id))
        {
            await using var q = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@id FOR SHARE",c,tx);
            q.Parameters.AddWithValue("id",p.Competitor.Id);
            if (await q.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Active players required.");
        }
        var now = clock.GetUtcNow(); ArenaPvpOrderPolicy.RequireOpen(match,now);
        var start = ExchangeWire.ToUtc(exchange.Scope.StartsAtMicros); var end = ExchangeWire.ToUtc(exchange.Scope.EndsAtMicros);
        int step = policy.StepAt(start,end,now);
        await using (var q = new NpgsqlCommand("SELECT opening_price FROM qd_arena.liquidity_accounts WHERE match_id=@id",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId);
            if (await q.ExecuteScalarAsync(ct) is not decimal opening || opening != policy.ReferenceAt(0)/10000m)
                throw new InvalidOperationException("Market reference must start at funded opening price.");
        }
        string config = JsonSerializer.Serialize(policy);
        ArenaMarketCycle? prior = null;
        await using (var q = new NpgsqlCommand("SELECT policy,plan FROM qd_arena.market_cycles WHERE match_id=@id ORDER BY step DESC LIMIT 1",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId);
            await using var rd = await q.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct))
            {
                if (rd.GetString(0) != config) throw new InvalidOperationException("Immutable market policy conflict.");
                prior = JsonSerializer.Deserialize<ArenaMarketCycle>(rd.GetString(1)) ?? throw new InvalidDataException("Invalid market plan.");
            }
        }
        if (prior is not null)
        {
            if (prior.MatchId != matchId || prior.SessionId != match.SessionId || prior.MakerAccountId != maker.Account ||
                prior.InstrumentId != maker.Instrument || prior.JournalEpoch != exchange.JournalEpoch || prior.Step > step || prior.PlannedTicks > now.UtcTicks)
                throw new InvalidOperationException("Market plan scope or clock conflict.");
            // Read-only retry, never implies submission permission.
            if (prior.Step == step) { await tx.CommitAsync(ct); return prior; }
        }
        long cursor = 0;
        await using (var q = new NpgsqlCommand("""
            SELECT j.journal_epoch,coalesce(s.last_command_sequence,0) FROM qd_arena.dispatch_journals j
            LEFT JOIN qd_arena.settlement_checkpoints s ON s.match_id=j.match_id AND s.journal_epoch=j.journal_epoch WHERE j.match_id=@id
            """,c,tx))
        {
            q.Parameters.AddWithValue("id",matchId);
            await using var rd = await q.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct)) { if (rd.GetGuid(0) != exchange.JournalEpoch) throw new InvalidOperationException("Journal epoch conflict."); cursor=rd.GetInt64(1); }
        }
        var page = await exchange.GetDeliveryBatchAsync(cursor,1,ct);
        OutcomeWire.ValidateDelivery(page,exchange.JournalEpoch,cursor,1);
        if (page.HighWatermark != cursor || page.Records.Count != 0) throw new InvalidOperationException("Reconcile journal before planning.");
        await using (var q = new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM qd_arena.dispatch_intents WHERE match_id=@id AND receipt IS NULL)
                OR EXISTS(SELECT 1 FROM qd_arena.cancellation_intents WHERE match_id=@id AND receipt IS NULL)
            """,c,tx))
        {
            q.Parameters.AddWithValue("id",matchId);
            if (await q.ExecuteScalarAsync(ct) is not false) throw new InvalidOperationException("Unresolved exchange intent.");
        }
        await using var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options);
        await db.Database.UseTransactionAsync(tx,ct);
        if (await db.EquityOrderReservations.AnyAsync(h=>h.AccountId==maker.Account && h.Status==EquityReservationStatus.Active,ct))
            throw new InvalidOperationException("Cancel and reconcile all previous maker holds before planning.");
        var account = await db.ComptesTrading.AsNoTracking().SingleAsync(a=>a.Id==maker.Account,ct);
        var positions = await db.PositionsAction.AsNoTracking().Where(p=>p.CompteTradingId==maker.Account).ToListAsync(ct);
        if (positions.Any(p=>p.InstrumentId!=maker.Instrument) || account.CashBalance < 0 || account.CashBalance > ArenaLiquidityFundingPolicy.NativeMoneyMax || decimal.Round(account.CashBalance,4)!=account.CashBalance)
            throw new InvalidOperationException("Unsupported maker portfolio snapshot.");
        long cash = checked((long)(account.CashBalance*10000m)); long shares=positions.SingleOrDefault()?.Quantity ?? 0;
        var quotes = policy.Plan(step,cash,shares,shares).Select(q=>new ArenaPlannedQuote(Guid.NewGuid(),q)).ToArray();
        var finished = clock.GetUtcNow(); ArenaPvpOrderPolicy.RequireOpen(match,finished);
        if (finished < now || policy.StepAt(start,end,finished)!=step) throw new InvalidOperationException("Market tick changed; retry planning.");
        var plan = new ArenaMarketCycle(matchId,match.SessionId,maker.Account,maker.Instrument,exchange.JournalEpoch,step,policy.ReferenceAt(step),cash,shares,finished.UtcTicks,quotes);
        await using (var q = new NpgsqlCommand("INSERT INTO qd_arena.market_cycles(match_id,step,policy,plan) VALUES (@id,@step,@policy,@plan)",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("step",step);
            q.Parameters.AddWithValue("policy",config); q.Parameters.AddWithValue("plan",JsonSerializer.Serialize(plan)); await q.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct); return plan;
    }
}
