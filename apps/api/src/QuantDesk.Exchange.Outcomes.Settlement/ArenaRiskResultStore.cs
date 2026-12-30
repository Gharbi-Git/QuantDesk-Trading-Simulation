using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;

namespace QuantDesk.Exchange.Outcomes.Settlement;

public sealed record ArenaRiskResult(Guid MatchId, Guid JournalEpoch, long FinalSequence, string Version,
    int IntervalSeconds, int ExecutionCount, ArenaPlayerRisk[] Players);

/// <summary>Local-test retrospective analytics only. Requires stopped competing writers,
/// a sealed authenticated journal, and the persisted final result. Never changes balances or winner.</summary>
public sealed class ArenaRiskResultStore(string connectionString, IArenaClosureTransport exchange, TimeProvider clock)
{
    private readonly ArenaMatchRepository repo=new(connectionString, allowSharedLobby: true);
    public async Task<ArenaRiskResult> CalculateAsync(Guid matchId,CancellationToken ct=default)
    {
        var result=await new ArenaFinalResultStore(connectionString,exchange,clock).ScoreAsync(matchId,ct);
        await using var c=await repo.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(ct);
        var match=await ArenaCancellationDispatcher.LockMatchAsync(c,tx,matchId,exchange,ct);
        var seal=await exchange.SealAsync(ct);
        if(seal.HighWatermark!=result.FinalSequence || seal.SealedAtMicros!=result.SealedAtMicros || result.FinalSequence is <1 or >2048)
            throw new InvalidOperationException("Sealed risk history required.");
        ArenaMarketPolicy policy;
        decimal makerCash; long makerShares;
        await using(var q=new NpgsqlCommand("""
            SELECT l.policy,a.opening_cash,a.opening_quantity,r.result FROM qd_arena.market_launches l
            JOIN qd_arena.liquidity_accounts a ON a.match_id=l.match_id
            JOIN qd_arena.final_results r ON r.match_id=l.match_id AND r.journal_epoch=l.journal_epoch
            JOIN qd_arena.settlement_checkpoints s ON s.match_id=l.match_id AND s.journal_epoch=l.journal_epoch
            WHERE l.match_id=@id AND l.journal_epoch=@epoch AND s.last_command_sequence=@head AND l.registration_confirmed
            """,c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",exchange.JournalEpoch); q.Parameters.AddWithValue("head",seal.HighWatermark);
            await using var r=await q.ExecuteReaderAsync(ct);
            if(!await r.ReadAsync(ct) || r.GetString(3)!=JsonSerializer.Serialize(result)) throw new InvalidOperationException("Final result or checkpoint changed.");
            policy=JsonSerializer.Deserialize<ArenaMarketPolicy>(r.GetString(0)) ?? throw new InvalidDataException("Missing market policy.");
            makerCash=r.GetDecimal(1); makerShares=r.GetInt64(2);
        }
        ArenaMarketRunner.RequireBudget(exchange.Scope,policy);
        var maker=exchange.Scope.LiquidityAccountId ?? throw new InvalidOperationException("Maker scope required.");
        var accountIds=new[]{result.First.AccountId,result.Second.AccountId,maker};
        await using var db=new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options);
        await db.Database.UseTransactionAsync(tx,ct);
        // Include any receipt touching scoped accounts, even if its session is corrupt.
        var receipts=await db.EquitySettlements.AsNoTracking().Where(x=>x.SessionId==match.SessionId || accountIds.Contains(x.BuyerAccountId) || accountIds.Contains(x.SellerAccountId)).ToDictionaryAsync(x=>x.ExecutionId,ct);
        var fills=new List<ArenaRiskFill>(); var commands=new HashSet<Guid>();
        long cursor=0; long bookSequence=0;
        while(cursor<seal.HighWatermark)
        {
            var page=await exchange.GetDeliveryBatchAsync(cursor,64,ct);
            OutcomeWire.ValidateDelivery(page,exchange.JournalEpoch,cursor,64);
            if(page.HighWatermark!=seal.HighWatermark) throw new InvalidDataException("Journal head changed.");
            foreach(var record in page.Records)
            {
                var command=ExchangeWire.ParseId(OutcomeWire.CommandId(record));
                if(!commands.Add(command)) throw new InvalidDataException("Duplicate journal command.");
                var submitted=record.Accepted?.Submitted;
                if(submitted is not null)
                    foreach(var wire in submitted.Fills)
                    {
                        exchange.Scope.RequireBook(wire.Book);
                        var f=ExchangeWire.MapFill(wire);
                        exchange.Scope.RequireAccount(f.BuyerAccountId); exchange.Scope.RequireAccount(f.SellerAccountId);
                        if(f.BookExecutionSequence!=++bookSequence || !receipts.Remove(f.ExecutionId,out var receipt) ||
                            receipt.SessionId!=f.SessionId || receipt.InstrumentId!=f.InstrumentId || receipt.BuyOrderId!=f.BuyOrderId || receipt.SellOrderId!=f.SellOrderId ||
                            receipt.BuyerAccountId!=f.BuyerAccountId || receipt.SellerAccountId!=f.SellerAccountId || receipt.Quantity!=f.Quantity || receipt.ExecutionPrice!=f.ExecutionPrice)
                            throw new InvalidDataException("Execution and accounting history disagree.");
                        fills.Add(new(f.ExecutionId,f.BuyerAccountId,f.SellerAccountId,f.Quantity,f.ExecutionPrice,f.ExecutedAtUtc.UtcTicks));
                    }
                cursor=OutcomeWire.Sequence(record);
            }
        }
        if(receipts.Count!=0) throw new InvalidDataException("Unmatched accounting execution.");
        var players=ArenaRiskAnalytics.Replay(result.First,result.Second,maker,makerCash,makerShares,
            ExchangeWire.ToUtc(exchange.Scope.StartsAtMicros),seal.FrozenAtMicros == 0 ? ExchangeWire.ToUtc(exchange.Scope.EndsAtMicros) : ExchangeWire.ToUtc(seal.FrozenAtMicros),policy,fills);
        var risk=new ArenaRiskResult(matchId,exchange.JournalEpoch,seal.HighWatermark,ArenaRiskAnalytics.Version,policy.IntervalSeconds,fills.Count,players);
        string json=JsonSerializer.Serialize(risk);
        await using(var q=new NpgsqlCommand("SELECT result FROM qd_arena.risk_results WHERE match_id=@id AND journal_epoch=@epoch",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",exchange.JournalEpoch);
            if(await q.ExecuteScalarAsync(ct) is string prior)
            {
                if(prior!=json) throw new InvalidOperationException("Persisted risk result differs from replay.");
                await tx.CommitAsync(ct); return risk;
            }
        }
        await using(var q=new NpgsqlCommand("INSERT INTO qd_arena.risk_results(match_id,journal_epoch,result) VALUES(@id,@epoch,@result)",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",exchange.JournalEpoch); q.Parameters.AddWithValue("result",json); await q.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct); return risk;
    }
}
