using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using V = QuantDesk.Contracts.V2.Exchange;

namespace QuantDesk.Exchange.Outcomes.Settlement;

public sealed record ArenaTapePrint(DateTimeOffset AtUtc, long Sequence, decimal Price, long Quantity, string? YourSide, Guid? YourOrderId);
public sealed record ArenaActivityOrder(Guid OrderId, DateTimeOffset AdmittedAtUtc, string Side, long Quantity, decimal LimitPrice,
    long FilledQuantity, string Status, string Decision, string? CancellationDecision);
public sealed record ArenaActivity(Guid MatchId, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc,
    bool Completed, long Checkpoint, ArenaTapePrint[] Prints, ArenaActivityOrder[] Orders);

/// <summary>Read-only, participant-scoped projection of reconciled receipts. No native process or new schema required.</summary>
public sealed class ArenaActivityReader(string connectionString)
{
    private readonly ArenaMatchRepository repo = new(connectionString, allowSharedLobby: true);
    public async Task<ArenaActivity?> ReadAsync(Guid owner, Guid matchId, CancellationToken ct = default)
    {
        await using var c = await repo.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var snapshot = await ArenaMatchRepository.ReadCoreAsync(c, tx, matchId, ct);
        if (snapshot is null || snapshot.Match.Mode != ArenaMode.PvP) return null;
        var m = snapshot.Match;
        var participant = m.Participants.SingleOrDefault(p => p.Competitor.Kind == ArenaCompetitorKind.Human && p.Competitor.Id == owner);
        if (participant?.TradingAccountId is not Guid account || m.StartedAtUtc is not DateTimeOffset starts || m.EffectiveTradingEndsAtUtc is not DateTimeOffset ends ||
            m.State is not (ArenaMatchState.Running or ArenaMatchState.Finalizing or ArenaMatchState.Completed)) return null;
        long head;
        Guid epoch;
        await using (var q = new NpgsqlCommand("SELECT journal_epoch,last_command_sequence FROM qd_arena.settlement_checkpoints WHERE match_id=@id", c, tx))
        {
            q.Parameters.AddWithValue("id", matchId);
            await using var rd = await q.ExecuteReaderAsync(ct);
            if (!await rd.ReadAsync(ct)) return null;
            epoch = rd.GetGuid(0); head = rd.GetInt64(1);
        }
        if (head is < 0 or > 2048) throw new InvalidDataException("Activity checkpoint out of range.");
        await using var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options);
        await db.Database.UseTransactionAsync(tx, ct);
        var settlements = await db.EquitySettlements.AsNoTracking().Where(x => x.SessionId == m.SessionId).ToDictionaryAsync(x => x.ExecutionId, ct);
        var prints = new List<ArenaTapePrint>();
        long bookSequence = 0;
        await using (var q = new NpgsqlCommand("""
            SELECT order_id,decision_sequence,receipt FROM qd_arena.dispatch_intents
            WHERE match_id=@id AND journal_epoch=@epoch AND decision_sequence<=@head ORDER BY decision_sequence
            """, c, tx))
        {
            q.Parameters.AddWithValue("id", matchId); q.Parameters.AddWithValue("epoch", epoch); q.Parameters.AddWithValue("head", head);
            await using var rd = await q.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                var receipt = V.CommandReceipt.Parser.ParseFrom(rd.GetFieldValue<byte[]>(2));
                OutcomeWire.ValidateReceipt(receipt, epoch, rd.GetGuid(0));
                if (OutcomeWire.Sequence(receipt.Record) != rd.GetInt64(1)) throw new InvalidDataException("Activity receipt sequence mismatch.");
                if (receipt.Record.Accepted?.Submitted is not { } submitted) continue;
                foreach (var wire in submitted.Fills)
                {
                    var f = ExchangeWire.MapFill(wire);
                    if (f.BookExecutionSequence != ++bookSequence || !settlements.Remove(f.ExecutionId, out var s) || f.SessionId != m.SessionId || s.InstrumentId != f.InstrumentId ||
                        s.BuyerAccountId != f.BuyerAccountId || s.SellerAccountId != f.SellerAccountId || s.BuyOrderId != f.BuyOrderId || s.SellOrderId != f.SellOrderId ||
                        s.Quantity != f.Quantity || s.ExecutionPrice != f.ExecutionPrice || f.ExecutedAtUtc < starts || f.ExecutedAtUtc >= ends)
                        throw new InvalidDataException("Activity execution and settlement mismatch.");
                    var side = f.BuyerAccountId == account ? "Buy" : f.SellerAccountId == account ? "Sell" : null;
                    Guid? order = side == "Buy" ? f.BuyOrderId : side == "Sell" ? f.SellOrderId : null;
                    prints.Add(new(f.ExecutedAtUtc, f.BookExecutionSequence, f.ExecutionPrice, f.Quantity, side, order));
                }
            }
        }
        // Fail closed if a checkpoint has accounting rows not represented by durable receipts.
        if (settlements.Count != 0) throw new InvalidDataException("Activity history is incomplete.");
        var reservations = await db.EquityOrderReservations.AsNoTracking().Where(x => x.SessionId == m.SessionId && x.AccountId == account).ToDictionaryAsync(x => x.OrderId, ct);
        var orders = new List<ArenaActivityOrder>();
        await using (var q = new NpgsqlCommand("""
            SELECT a.order_id,a.admitted_ticks,d.decision_sequence,d.receipt,x.command_id,x.decision_sequence,x.receipt
            FROM qd_arena.order_admissions a
            LEFT JOIN qd_arena.dispatch_intents d ON d.order_id=a.order_id
            LEFT JOIN qd_arena.cancellation_intents x ON x.order_id=a.order_id
            WHERE a.match_id=@id AND a.competitor_id=@owner ORDER BY a.admitted_ticks,a.order_id
            """, c, tx))
        {
            q.Parameters.AddWithValue("id", matchId); q.Parameters.AddWithValue("owner", owner);
            await using var rd = await q.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                var id = rd.GetGuid(0);
                if (!reservations.Remove(id, out var row)) throw new InvalidDataException("Activity order account mismatch.");
                string Decision(int seqIndex, int receiptIndex, Guid commandId)
                {
                    if (rd.IsDBNull(seqIndex) || rd.GetInt64(seqIndex) > head) return "Pending";
                    var receipt = V.CommandReceipt.Parser.ParseFrom(rd.GetFieldValue<byte[]>(receiptIndex));
                    OutcomeWire.ValidateReceipt(receipt, epoch, commandId);
                    if (OutcomeWire.Sequence(receipt.Record) != rd.GetInt64(seqIndex)) throw new InvalidDataException("Activity decision mismatch.");
                    return receipt.Record.Accepted is not null ? "Accepted" : "Rejected";
                }
                orders.Add(new(id, new DateTimeOffset(rd.GetInt64(1), TimeSpan.Zero), row.Side.ToString(), row.OriginalQuantity, row.LimitPrice,
                    row.FilledQuantity, row.Status.ToString(), Decision(2,3,id), rd.IsDBNull(4) ? null : Decision(5,6,rd.GetGuid(4))));
            }
        }
        if (reservations.Count != 0) throw new InvalidDataException("Activity order history incomplete.");
        await tx.CommitAsync(ct);
        return new(matchId, starts, ends, m.State == ArenaMatchState.Completed, head, prints.OrderBy(x => x.AtUtc).ThenBy(x => x.Sequence).ToArray(), orders.ToArray());
    }
}
