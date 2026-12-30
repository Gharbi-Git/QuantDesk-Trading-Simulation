using System.Data;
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

namespace QuantDesk.Exchange.Outcomes.Settlement;

public sealed record ArenaCompletedResult(long CompletedTicks, ArenaFinalResult Final, ArenaRiskResult Risk, ArenaForfeit? Forfeit = null)
{
    public Guid? CompetitiveWinner => Forfeit is null ? Final.WinnerId : Forfeit.Winner(Final.First.CompetitorId,Final.Second.CompetitorId);
}
public sealed record ArenaHistoryCursor(long CompletedTicks, Guid MatchId);
public sealed record ArenaHistoryEntry(Guid MatchId, long CompletedTicks, Guid OpponentId, Guid? WinnerId,
    decimal FinalEquity, decimal ReturnFraction, ArenaRiskMetrics Risk, string? ForfeitureReason = null);
public sealed record ArenaHistoryPage(IReadOnlyList<ArenaHistoryEntry> Entries, ArenaHistoryCursor? Next);

/// <summary>Explicit local-test orchestration. Requires trusted caller and stopped competing writers.
/// Only this service publishes Completed. History is a trusted read model, not an authentication API.</summary>
public sealed class ArenaCompletionStore(string connectionString, IArenaClosureTransport exchange, TimeProvider clock)
{
    private readonly ArenaMatchRepository repo = new(connectionString, allowSharedLobby: true);

    public async Task<ArenaCompletedResult> CompleteAsync(Guid matchId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId);
        // Serialize completion invocations without holding the match row while scoring opens its own
        // transactions. This advisory key is dedicated to completion, not order/runner locking.
        await using var c = await repo.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using(var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('qd-arena-completion:' || CAST(@id AS text),0))",c,tx))
        { gate.Parameters.AddWithValue("id",matchId); await gate.ExecuteNonQueryAsync(ct); }
        var before = await ArenaMatchRepository.ReadCoreAsync(c,tx,matchId,ct) ?? throw new KeyNotFoundException("Arena match not found.");
        if(before.Match.State == ArenaMatchState.Completed)
        {
            var prior = await ArenaCompletedHistory.ReadCompletedAsync(c,tx,before.Match,ct);
            if(prior.Final.JournalEpoch != exchange.JournalEpoch || await ArenaOrderDispatcher.ScopeForAsync(c,tx,before.Match,ct) != exchange.Scope)
                throw new InvalidOperationException("Completed result belongs to another journal scope.");
            await tx.CommitAsync(ct); return prior;
        }
        if(before.Match.State != ArenaMatchState.Finalizing || before.Match.Mode != ArenaMode.PvP)
            throw new InvalidOperationException("Finalizing PvP match required.");
        // Recompute/verify authoritative risk result (which itself revalidates final scoring and closure).
        var risk = await new ArenaRiskResultStore(connectionString,exchange,clock).CalculateAsync(matchId,ct);
        var match = await ArenaCancellationDispatcher.LockMatchAsync(c,tx,matchId,exchange,ct);
        var snapshot = await ArenaMatchRepository.ReadCoreAsync(c,tx,matchId,ct) ?? throw new KeyNotFoundException();
        if(match.State != ArenaMatchState.Finalizing || snapshot.Version != before.Version)
            throw new ArenaConcurrencyException();
        var (final, persistedRisk, scoredTicks) = await ArenaCompletedHistory.ReadResultsAsync(c,tx,match,ct);
        if(JsonSerializer.Serialize(risk) != JsonSerializer.Serialize(persistedRisk) || final.JournalEpoch != exchange.JournalEpoch)
            throw new InvalidOperationException("Risk result changed before completion.");
        var seal = await exchange.SealAsync(ct);
        if(seal.HighWatermark != final.FinalSequence || seal.SealedAtMicros != final.SealedAtMicros)
            throw new InvalidOperationException("Final journal seal changed.");
        var page = await exchange.GetDeliveryBatchAsync(seal.HighWatermark,1,ct);
        OutcomeWire.ValidateDelivery(page,exchange.JournalEpoch,seal.HighWatermark,1);
        if(page.HighWatermark != seal.HighWatermark || page.Records.Count != 0) throw new InvalidOperationException("Sealed head changed.");
        await using(var q = new NpgsqlCommand("""
            SELECT EXISTS(SELECT 1 FROM qd_arena.settlement_checkpoints WHERE match_id=@id AND journal_epoch=@epoch AND last_command_sequence=@head)
              AND NOT EXISTS(SELECT 1 FROM qd_arena.dispatch_intents WHERE match_id=@id AND (journal_epoch<>@epoch OR receipt IS NULL OR decision_sequence>@head))
              AND NOT EXISTS(SELECT 1 FROM qd_arena.cancellation_intents WHERE match_id=@id AND (journal_epoch<>@epoch OR receipt IS NULL OR decision_sequence>@head))
            """,c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",exchange.JournalEpoch); q.Parameters.AddWithValue("head",seal.HighWatermark);
            if(await q.ExecuteScalarAsync(ct) is not true) throw new InvalidOperationException("Completion checkpoint not final.");
        }
        await using(var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options))
        {
            await db.Database.UseTransactionAsync(tx,ct);
            var accounts = new[]{final.First.AccountId,final.Second.AccountId,exchange.Scope.LiquidityAccountId ?? throw new InvalidOperationException("Maker required.")};
            if(await db.EquityOrderReservations.AnyAsync(h=>(h.SessionId==match.SessionId || accounts.Contains(h.AccountId)) && h.Status==EquityReservationStatus.Active,ct))
                throw new InvalidOperationException("Active financial hold blocks completion.");
        }
        var now = clock.GetUtcNow();
        if(now.Offset!=TimeSpan.Zero || now<match.LastChangedAtUtc || now.UtcTicks<scoredTicks || now<ExchangeWire.ToUtc(seal.SealedAtMicros))
            throw new InvalidOperationException("Completion clock regressed.");
        match.Complete(now);
        await using(var q = new NpgsqlCommand("INSERT INTO qd_arena.match_completions(match_id,journal_epoch,completed_ticks) VALUES(@id,@epoch,@ticks)",c,tx))
        { q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",exchange.JournalEpoch); q.Parameters.AddWithValue("ticks",now.UtcTicks); await q.ExecuteNonQueryAsync(ct); }
        await ArenaMatchRepository.PersistCoreAsync(c,tx,match,snapshot.Version,ct);
        var forfeit = await ArenaForfeitStore.ReadCoreAsync(c,tx,matchId,ct);
        await tx.CommitAsync(ct);
        return new(now.UtcTicks,final,persistedRisk,forfeit);
    }
}

/// <summary>Completed history remains readable after exchange shutdown. Caller supplies an already
/// authenticated competitor identity in future API integration; this local service authenticates nobody.</summary>
public sealed class ArenaCompletedHistory(string connectionString, bool allowSharedLobby = false)
{
    private readonly ArenaMatchRepository repo = new(connectionString, allowSharedLobby);
    public async Task<ArenaCompletedResult?> GetAsync(Guid competitorId, Guid matchId, CancellationToken ct = default)
    {
        ExchangeWire.Id(competitorId); ExchangeWire.Id(matchId);
        await using var c=await repo.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var snapshot=await ArenaMatchRepository.ReadCoreAsync(c,tx,matchId,ct);
        if(snapshot is null || snapshot.Match.State!=ArenaMatchState.Completed || !snapshot.Match.Participants.Any(p=>p.Competitor.Id==competitorId)) return null;
        var result=await ReadCompletedAsync(c,tx,snapshot.Match,ct); await tx.CommitAsync(ct); return result;
    }
    public async Task<ArenaHistoryPage> ListAsync(Guid competitorId, int limit=20, ArenaHistoryCursor? after=null, CancellationToken ct=default)
    {
        ExchangeWire.Id(competitorId);
        if(limit is <1 or >50 || (after is not null && (after.CompletedTicks<0 || after.CompletedTicks>DateTimeOffset.MaxValue.UtcTicks || after.MatchId==Guid.Empty)))
            throw new ArgumentException("Invalid history page.");
        await using var c=await repo.OpenAsync(ct); await using var tx=await c.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var ids=new List<Guid>();
        var sql="""
            SELECT mc.match_id FROM qd_arena.match_completions mc
            JOIN qd_arena.arena_matches m ON m.id=mc.match_id AND m.state=7
            JOIN qd_arena.arena_participants p ON p.match_id=mc.match_id
            WHERE p.competitor_id=@owner
            """ + (after is null ? "" : " AND (mc.completed_ticks,mc.match_id)<(@ticks,@id)") + " ORDER BY mc.completed_ticks DESC,mc.match_id DESC LIMIT @limit";
        await using(var q=new NpgsqlCommand(sql,c,tx))
        {
            q.Parameters.AddWithValue("owner",competitorId); q.Parameters.AddWithValue("limit",limit+1);
            if(after is not null) { q.Parameters.AddWithValue("ticks",after.CompletedTicks); q.Parameters.AddWithValue("id",after.MatchId); }
            await using var r=await q.ExecuteReaderAsync(ct); while(await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        }
        var entries=new List<ArenaHistoryEntry>();
        foreach(var id in ids.Take(limit))
        {
            var snapshot=await ArenaMatchRepository.ReadCoreAsync(c,tx,id,ct) ?? throw new InvalidDataException("Missing match.");
            var result=await ReadCompletedAsync(c,tx,snapshot.Match,ct);
            var me=result.Final.First.CompetitorId==competitorId ? result.Final.First : result.Final.Second;
            var other=result.Final.First.CompetitorId==competitorId ? result.Final.Second : result.Final.First;
            if(me.CompetitorId!=competitorId) throw new InvalidDataException("History membership mismatch.");
            entries.Add(new(id,result.CompletedTicks,other.CompetitorId,result.CompetitiveWinner,me.FinalEquity,me.ReturnFraction,result.Risk.Players.Single(p=>p.CompetitorId==competitorId).Metrics,result.Forfeit?.Reason));
        }
        await tx.CommitAsync(ct);
        return new(entries,ids.Count>limit ? new ArenaHistoryCursor(entries[^1].CompletedTicks,entries[^1].MatchId) : null);
    }
    internal static async Task<ArenaCompletedResult> ReadCompletedAsync(NpgsqlConnection c,NpgsqlTransaction tx,ArenaMatch match,CancellationToken ct)
    {
        if(match.State!=ArenaMatchState.Completed || match.CompletedAtUtc is null) throw new InvalidDataException("Completed match required.");
        var (final,risk,scoredTicks)=await ReadResultsAsync(c,tx,match,ct);
        await using var q=new NpgsqlCommand("SELECT journal_epoch,completed_ticks FROM qd_arena.match_completions WHERE match_id=@id",c,tx);
        q.Parameters.AddWithValue("id",match.Id); await using var r=await q.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct) || r.GetGuid(0)!=final.JournalEpoch || r.GetInt64(1)!=match.CompletedAtUtc.Value.UtcTicks || r.GetInt64(1)<scoredTicks)
            throw new InvalidDataException("Completion evidence mismatch.");
        await r.DisposeAsync();
        var forfeit = await ArenaForfeitStore.ReadCoreAsync(c,tx,match.Id,ct);
        return new(match.CompletedAtUtc.Value.UtcTicks,final,risk,forfeit);
    }
    internal static async Task<(ArenaFinalResult Final,ArenaRiskResult Risk,long ScoredTicks)> ReadResultsAsync(NpgsqlConnection c,NpgsqlTransaction tx,ArenaMatch match,CancellationToken ct)
    {
        await using var q=new NpgsqlCommand("""
            SELECT f.journal_epoch,f.scored_ticks,f.result,r.result FROM qd_arena.final_results f
            JOIN qd_arena.risk_results r ON r.match_id=f.match_id AND r.journal_epoch=f.journal_epoch WHERE f.match_id=@id
            """,c,tx);
        q.Parameters.AddWithValue("id",match.Id); await using var reader=await q.ExecuteReaderAsync(ct);
        if(!await reader.ReadAsync(ct)) throw new InvalidDataException("Final and risk results required.");
        var epoch=reader.GetGuid(0); var scored=reader.GetInt64(1);
        var f=JsonSerializer.Deserialize<ArenaFinalResult>(reader.GetString(2)) ?? throw new InvalidDataException("Missing final result.");
        var r=JsonSerializer.Deserialize<ArenaRiskResult>(reader.GetString(3)) ?? throw new InvalidDataException("Missing risk result.");
        if(match.Mode!=ArenaMode.PvP || match.Participants.Count!=2 || f.MatchId!=match.Id || r.MatchId!=match.Id || f.SessionId!=match.SessionId || f.JournalEpoch!=epoch || r.JournalEpoch!=epoch ||
            f.RulesVersion!=match.Rules.Version || f.ScoringVersion!=ArenaFinalScoring.Version || r.Version!=ArenaRiskAnalytics.Version || f.TradingEndTicks!=match.EffectiveTradingEndsAtUtc?.UtcTicks ||
            f.FinalSequence!=r.FinalSequence || f.FinalSequence<1 || r.Players.Length!=2 || f.WinnerId!=ArenaFinalScoring.Winner(f.First,f.Second) || scored<match.FinalizingAtUtc?.UtcTicks)
            throw new InvalidDataException("Stored final/risk result scope mismatch.");
        var scores=new[]{f.First,f.Second}; var participants=match.Participants.OrderBy(p=>p.Slot).ToArray();
        for(int i=0;i<2;i++)
        {
            var s=scores[i]; var p=participants[i]; var risk=r.Players[i];
            if(s.CompetitorId!=p.Competitor.Id || s.AccountId!=p.TradingAccountId || s.StartingCash!=match.Rules.StartingCash || risk.CompetitorId!=s.CompetitorId || risk.AccountId!=s.AccountId ||
                risk.Points.Length<2 || risk.Points[^1].Equity!=s.FinalEquity || risk.Metrics.TotalReturn!=s.ReturnFraction)
                throw new InvalidDataException("Stored participant result mismatch.");
        }
        return (f,r,scored);
    }
}
