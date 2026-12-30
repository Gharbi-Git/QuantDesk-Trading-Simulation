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

public sealed record ArenaFinalResult(Guid MatchId, Guid SessionId, Guid JournalEpoch, string RulesVersion,
    string ScoringVersion, string InstrumentId, int MarkStep, long MarkUnits, long TradingEndTicks,
    long SealedAtMicros, long FinalSequence, ArenaPlayerScore First, ArenaPlayerScore Second, Guid? WinnerId);

/// <summary>Local review only. Requires an authenticated persistent maker journal and a trusted
/// caller with competing financial writers stopped. No lifecycle completion or public API.</summary>
public sealed class ArenaFinalResultStore(string connectionString, IArenaClosureTransport exchange, TimeProvider clock)
{
    private readonly ArenaMatchRepository repo = new(connectionString, allowSharedLobby: true);

    public async Task<ArenaFinalResult> ScoreAsync(Guid matchId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId);
        // Re-run the idempotent terminal gate; never accept a caller-supplied closure report.
        var closed = await new ArenaClosureCoordinator(connectionString,exchange,clock).CloseAsync(matchId,ct);
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        var match = await ArenaCancellationDispatcher.LockMatchAsync(c,tx,matchId,exchange,ct);
        var now = clock.GetUtcNow();
        if (match.State != ArenaMatchState.Finalizing || now.Offset != TimeSpan.Zero || now < match.LastChangedAtUtc || now < match.EffectiveTradingEndsAtUtc!.Value)
            throw new InvalidOperationException("Expired finalizing match required.");
        var maker = await ArenaFinancialScope.ReadMakerAsync(c,tx,match,ct) ?? throw new InvalidOperationException("Funded maker required.");
        await ArenaFinancialScope.RequireMakerIdentityAsync(c,tx,maker,ct);
        ArenaMarketPolicy policy;
        await using (var q = new NpgsqlCommand("SELECT policy FROM qd_arena.market_launches WHERE match_id=@id AND journal_epoch=@epoch",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",exchange.JournalEpoch);
            if (await q.ExecuteScalarAsync(ct) is not string config) throw new InvalidOperationException("Persisted market launch required.");
            policy = JsonSerializer.Deserialize<ArenaMarketPolicy>(config) ?? throw new InvalidDataException("Missing market policy.");
        }
        ArenaMarketRunner.RequireBudget(exchange.Scope,policy);
        var start = ExchangeWire.ToUtc(exchange.Scope.StartsAtMicros);
        var end = match.EffectiveTradingEndsAtUtc < match.TradingEndsAtUtc ? match.EffectiveTradingEndsAtUtc!.Value : ExchangeWire.ToUtc(exchange.Scope.EndsAtMicros);
        int step = policy.StepAt(start,end,end.AddTicks(-1));
        long markUnits = policy.ReferenceAt(step);
        decimal mark = markUnits / 10000m;
        decimal makerOpeningCash; long makerOpeningShares;
        await using (var q = new NpgsqlCommand("SELECT opening_cash,opening_quantity,opening_price FROM qd_arena.liquidity_accounts WHERE match_id=@id",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct) || r.GetDecimal(2) != policy.ReferenceAt(0)/10000m)
                throw new InvalidOperationException("Market genesis mismatch.");
            makerOpeningCash = r.GetDecimal(0); makerOpeningShares = r.GetInt64(1);
        }
        // Verify the live sealed head and persisted checkpoint again while holding the match lock.
        var seal = await exchange.SealAsync(ct);
        if (seal != closed.Seal || !closed.FinancialState.ReadyForScoring || seal.HighWatermark != closed.FinancialState.ReconciledSequence ||
            seal.SealedAtMicros < (seal.FrozenAtMicros == 0 ? exchange.Scope.EndsAtMicros : seal.FrozenAtMicros) || seal.SealedAtMicros > ExchangeWire.MaxUtcMicros)
            throw new InvalidOperationException("Authoritative seal mismatch.");
        var page = await exchange.GetDeliveryBatchAsync(seal.HighWatermark,1,ct);
        OutcomeWire.ValidateDelivery(page,exchange.JournalEpoch,seal.HighWatermark,1);
        if (page.HighWatermark != seal.HighWatermark || page.Records.Count != 0)
            throw new InvalidOperationException("Sealed journal head changed.");
        await using (var q = new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM qd_arena.settlement_checkpoints WHERE match_id=@id AND journal_epoch=@epoch AND last_command_sequence=@head)
              AND NOT EXISTS(SELECT 1 FROM qd_arena.dispatch_intents WHERE match_id=@id AND (journal_epoch<>@epoch OR receipt IS NULL OR decision_sequence>@head))
              AND NOT EXISTS(SELECT 1 FROM qd_arena.cancellation_intents WHERE match_id=@id AND (journal_epoch<>@epoch OR receipt IS NULL OR decision_sequence>@head))
            """,c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",exchange.JournalEpoch); q.Parameters.AddWithValue("head",seal.HighWatermark);
            if (await q.ExecuteScalarAsync(ct) is not true) throw new InvalidOperationException("Financial checkpoint not final.");
        }
        await using var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options);
        await db.Database.UseTransactionAsync(tx,ct);
        var owners = match.Participants.Select(p=>p.Competitor.Id).Append(maker.Owner).ToArray();
        var accounts = new Dictionary<Guid,CompteTrading>();
        foreach(var owner in owners.OrderBy(o=>ArenaFinancialScope.Resolve(match,maker,o)))
        {
            var id = ArenaFinancialScope.Resolve(match,maker,owner);
            var a = await PortfolioReservationService.LockOwnedAccountAsync(db,owner,id,ct);
            if(a.AccountType != ArenaFinancialScope.AccountType(maker,owner) || a.Currency != match.Rules.Currency || a.CashBalance < 0)
                throw new InvalidOperationException("Invalid Arena account.");
            accounts.Add(owner,a);
        }
        var accountIds = accounts.Values.Select(a=>a.Id).ToArray();
        if(await db.EquityOrderReservations.AnyAsync(h=>(h.SessionId==match.SessionId || accountIds.Contains(h.AccountId)) && h.Status==EquityReservationStatus.Active,ct))
            throw new InvalidOperationException("Active holds block scoring.");
        var positions = await db.PositionsAction.AsNoTracking().Where(p=>accountIds.Contains(p.CompteTradingId)).ToListAsync(ct);
        if(positions.Any(p=>p.InstrumentId!=maker.Instrument || p.Quantity<0 || p.CostBasis<0 || (p.Quantity==0 && p.CostBasis!=0)))
            throw new InvalidOperationException("Unsupported closing position.");
        if(accounts.Values.Sum(a=>a.CashBalance)!=checked(2*match.Rules.StartingCash+makerOpeningCash) || positions.Sum(p=>p.Quantity)!=makerOpeningShares)
            throw new InvalidOperationException("Arena cash or inventory conservation failed.");
        foreach(var a in accounts.Values)
        {
            var entries = await db.CashJournal.AsNoTracking().Where(j=>j.CompteTradingId==a.Id).ToListAsync(ct);
            var opening = a.AccountType=="Arena" ? match.Rules.StartingCash : makerOpeningCash;
            if(entries.Count(j=>j.EventKey==$"initial-funding:{a.Id:D}" && j.Amount==opening)!=1 || entries.Sum(j=>j.Amount)!=a.CashBalance)
                throw new InvalidOperationException("Cash journal does not reconcile with funded balance.");
        }
        var scores = match.Participants.OrderBy(p=>p.Slot).Select(p=>
        {
            var a=accounts[p.Competitor.Id]; var pos=positions.SingleOrDefault(x=>x.CompteTradingId==a.Id);
            return ArenaFinalScoring.Value(p.Competitor.Id,a.Id,match.Rules.StartingCash,a.CashBalance,
                pos?.Quantity??0,pos?.CostBasis??0m,pos?.RealizedPnl??0m,mark);
        }).ToArray();
        var result = new ArenaFinalResult(match.Id,match.SessionId,exchange.JournalEpoch,match.Rules.Version,
            ArenaFinalScoring.Version,maker.Instrument,step,markUnits,match.EffectiveTradingEndsAtUtc!.Value.UtcTicks,
            seal.SealedAtMicros,seal.HighWatermark,scores[0],scores[1],ArenaFinalScoring.Winner(scores[0],scores[1]));
        string json = JsonSerializer.Serialize(result);
        await using(var q=new NpgsqlCommand("SELECT result FROM qd_arena.final_results WHERE match_id=@id AND journal_epoch=@epoch",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",exchange.JournalEpoch);
            if(await q.ExecuteScalarAsync(ct) is string prior)
            {
                if(prior!=json) throw new InvalidOperationException("Persisted final result conflicts with sealed financial snapshot.");
                await tx.CommitAsync(ct); return result;
            }
        }
        var scored = clock.GetUtcNow();
        if(scored.Offset!=TimeSpan.Zero || scored<now) throw new InvalidOperationException("Scoring clock regressed.");
        await using(var q=new NpgsqlCommand("INSERT INTO qd_arena.final_results(match_id,journal_epoch,scored_ticks,result) VALUES (@id,@epoch,@ticks,@result)",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",exchange.JournalEpoch);
            q.Parameters.AddWithValue("ticks",scored.UtcTicks); q.Parameters.AddWithValue("result",json); await q.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct); return result;
    }
}
