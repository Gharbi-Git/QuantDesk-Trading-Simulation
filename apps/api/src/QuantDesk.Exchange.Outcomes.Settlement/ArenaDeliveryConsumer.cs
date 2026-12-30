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
using W = QuantDesk.Contracts.V1.Exchange;
using V = QuantDesk.Contracts.V2.Exchange;

namespace QuantDesk.Exchange.Outcomes.Settlement;

/// <summary>Explicit local-test-only consumer. Requires an isolated journal and stopped competing
/// financial writers. A checkpoint advances only after all idempotent M07 effects commit.
/// Cancellation requires a persisted intent and verified journal receipt.</summary>
public sealed class ArenaDeliveryConsumer
{
    private readonly ArenaMatchRepository repo;
    private readonly IArenaDispatchTransport exchange;
    private readonly DbContextOptions<QuantDeskDbContext> options;
    private readonly ReservedEquitySettlementService settlement;
    private readonly PortfolioReservationService reservations;

    public ArenaDeliveryConsumer(string connectionString, IArenaDispatchTransport transport)
    {
        repo = new ArenaMatchRepository(connectionString, allowSharedLobby: true);
        exchange = transport ?? throw new ArgumentNullException(nameof(transport));
        ExchangeWire.ValidateEpoch(exchange.JournalEpoch);
        exchange.Scope.Validate();
        options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(connectionString).Options;
        settlement = new(options); reservations = new(options);
    }

    public async Task<DeliveryProgress> ProcessNextAsync(Guid matchId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId);
        await using var c = await repo.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        // Same lock order as ArenaOrderDispatcher; do not lock accounts in this outer transaction.
        await using (var q = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@match FOR UPDATE", c, tx))
        {
            q.Parameters.AddWithValue("match", matchId);
            if (await q.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Match not found.");
        }
        var match = (await ArenaMatchRepository.ReadCoreAsync(c, tx, matchId, ct))!.Match;
        if (await ArenaOrderDispatcher.ScopeForAsync(c,tx,match,ct) != exchange.Scope)
            throw new InvalidOperationException("Arena transport scope mismatch.");
        await using (var q = new NpgsqlCommand("SELECT journal_epoch FROM qd_arena.dispatch_journals WHERE match_id=@match", c, tx))
        {
            q.Parameters.AddWithValue("match", matchId);
            if (await q.ExecuteScalarAsync(ct) is not Guid epoch || epoch != exchange.JournalEpoch)
                throw new InvalidOperationException("Persisted journal binding required.");
        }
        await using (var q = new NpgsqlCommand("INSERT INTO qd_arena.settlement_checkpoints(match_id,journal_epoch,last_command_sequence) VALUES (@match,@epoch,0) ON CONFLICT(match_id) DO NOTHING", c, tx))
        {
            q.Parameters.AddWithValue("match", matchId); q.Parameters.AddWithValue("epoch", exchange.JournalEpoch);
            await q.ExecuteNonQueryAsync(ct);
        }
        long cursor;
        await using (var q = new NpgsqlCommand("SELECT last_command_sequence FROM qd_arena.settlement_checkpoints WHERE match_id=@match AND journal_epoch=@epoch FOR UPDATE", c, tx))
        {
            q.Parameters.AddWithValue("match", matchId); q.Parameters.AddWithValue("epoch", exchange.JournalEpoch);
            if (await q.ExecuteScalarAsync(ct) is not long n || n < 0) throw new InvalidOperationException("Invalid Arena checkpoint.");
            cursor = n;
        }
        var batch = await exchange.GetDeliveryBatchAsync(cursor, 1, ct);
        OutcomeWire.ValidateDelivery(batch, exchange.JournalEpoch, cursor, 1);
        if (batch.Records.Count == 0)
        {
            await tx.CommitAsync(ct); return new(cursor, batch.HighWatermark, false);
        }
        var record = batch.Records[0];
        long seq = OutcomeWire.Sequence(record);
        var commandId = ExchangeWire.ParseId(OutcomeWire.CommandId(record));
        var journalReceipt = await exchange.GetCommandReceiptAsync(commandId, ct) ?? throw new InvalidDataException("Journal receipt missing.");
        OutcomeWire.ValidateReceipt(journalReceipt, exchange.JournalEpoch, commandId);
        if (!journalReceipt.Record.Equals(record)) throw new InvalidDataException("Journal delivery/receipt mismatch.");
        var registration = record.Accepted?.Registered?.Book ?? record.Rejected?.RejectedRegistration?.Book;
        if (registration is not null) exchange.Scope.RequireBook(registration); // no financial effect
        else if (record.Accepted?.Cancelled is not null || record.Rejected?.RejectedCancel is not null)
        {
            var cancellation = await ArenaCancellationDispatcher.ReadIntentAsync(c, tx, match.Id, exchange.JournalEpoch, commandId, ct);
            var source = await ReadAuthorizedAsync(c, tx, match, cancellation.OrderId, ct);
            if (source.Owner != cancellation.Owner || source.Receipt.Record.Accepted?.Submitted is null ||
                OutcomeWire.Sequence(source.Receipt.Record) > cursor || cancellation.Receipt is null || !cancellation.Receipt.Equals(journalReceipt))
                throw new InvalidOperationException("Verified cancellation and earlier accepted submission required.");
            ArenaCancellationDispatcher.RequireDecision(journalReceipt, exchange.JournalEpoch, commandId, source);
            if (record.Accepted is not null)
            {
                if (source.Hold.Status is not (EquityReservationStatus.Active or EquityReservationStatus.Released) ||
                    source.Hold.FilledQuantity >= source.Hold.OriginalQuantity)
                    throw new InvalidOperationException("Accepted cancel requires an unfilled remainder.");
                await reservations.ReleaseConfirmedAsync(source.Owner, source.Hold.AccountId, match.SessionId, cancellation.OrderId, ct);
            }
            // A rejected cancellation never releases a hold. Earlier fills may already have closed it.
        }
        else
        {
            var order = record.Accepted?.Submitted?.Order ?? record.Rejected?.RejectedSubmit
                ?? throw new InvalidOperationException("Unsupported Arena decision; checkpoint retained.");
            if (commandId != ExchangeWire.ParseId(order.OrderId)) throw new InvalidDataException("Unexpected submission command identity.");
            var source = await ReadAuthorizedAsync(c, tx, match, commandId, ct);
            if (!source.Receipt.Equals(journalReceipt)) throw new InvalidDataException("Dispatch receipt differs from journal decision.");
            OutcomeWire.RequireSubmission(record, source.Order);
            if (record.Rejected is not null)
            {
                if (source.Hold.FilledQuantity != 0 || source.Hold.Status is not (EquityReservationStatus.Active or EquityReservationStatus.Released))
                    throw new InvalidOperationException("Rejected order must have an unfilled reservation.");
                await reservations.ReleaseConfirmedAsync(source.Owner, source.Hold.AccountId, match.SessionId, commandId, ct);
            }
            else
            {
                if (source.Hold.Status == EquityReservationStatus.Released) throw new InvalidOperationException("Accepted order hold was released.");
                // Validate ALL counterparties and execution identities before any effect.
                var fills = new List<ExchangeFill>();
                var submitted = record.Accepted?.Submitted
                    ?? throw new InvalidDataException("Accepted Arena submission missing; checkpoint retained.");
                foreach (var wire in submitted.Fills)
                {
                    exchange.Scope.RequireBook(wire.Book);
                    var f = ExchangeWire.MapFill(wire);
                    exchange.Scope.RequireAccount(f.BuyerAccountId); exchange.Scope.RequireAccount(f.SellerAccountId);
                    if (wire.ExecutionTimeUtcUnixMicros < exchange.Scope.StartsAtMicros || wire.ExecutionTimeUtcUnixMicros >= exchange.Scope.EndsAtMicros ||
                        (match.EffectiveTradingEndsAtUtc is DateTimeOffset cutoff && ExchangeWire.ToUtc(wire.ExecutionTimeUtcUnixMicros) >= cutoff))
                        throw new InvalidDataException("Fill outside Arena trading window.");
                    var makerId = f.BuyOrderId == commandId ? f.SellOrderId : f.BuyOrderId;
                    var maker = await ReadAuthorizedAsync(c, tx, match, makerId, ct);
                    if (maker.Receipt.Record.Accepted?.Submitted is null || OutcomeWire.Sequence(maker.Receipt.Record) > cursor || maker.Hold.Status == EquityReservationStatus.Released)
                        throw new InvalidOperationException("Counterparty requires a previously reconciled accepted order.");
                    var buy = f.BuyOrderId == commandId ? source.Order : maker.Order;
                    var sell = f.SellOrderId == commandId ? source.Order : maker.Order;
                    if (buy.OrderId != ExchangeWire.Id(f.BuyOrderId) || sell.OrderId != ExchangeWire.Id(f.SellOrderId) ||
                        buy.AccountId != ExchangeWire.Id(f.BuyerAccountId) || sell.AccountId != ExchangeWire.Id(f.SellerAccountId) ||
                        buy.Side != W.Side.Buy || sell.Side != W.Side.Sell || !buy.Book.Equals(wire.Book) || !sell.Book.Equals(wire.Book) ||
                        wire.ExecutionPriceUnits > buy.LimitPriceUnits || wire.ExecutionPriceUnits < sell.LimitPriceUnits)
                        throw new InvalidDataException("Fill does not match both authorized orders.");
                    fills.Add(f);
                }
                foreach (var f in fills)
                    await settlement.SettleAsync(new TrustedReservedEquityExecution(f.ExecutionId, f.BuyerAccountId, f.SellerAccountId,
                        f.InstrumentId, f.Quantity, f.ExecutionPrice, f.BuyOrderId, f.SellOrderId, f.SessionId), ct);
            }
        }
        await using (var q = new NpgsqlCommand("UPDATE qd_arena.settlement_checkpoints SET last_command_sequence=@next WHERE match_id=@match AND journal_epoch=@epoch AND last_command_sequence=@prior", c, tx))
        {
            q.Parameters.AddWithValue("next", seq); q.Parameters.AddWithValue("match", matchId);
            q.Parameters.AddWithValue("epoch", exchange.JournalEpoch); q.Parameters.AddWithValue("prior", cursor);
            if (await q.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Checkpoint conflict.");
        }
        await tx.CommitAsync(ct); return new(seq, batch.HighWatermark, true);
    }

    internal sealed record Authorized(Guid Owner, W.EquityLimitOrder Order, V.CommandReceipt Receipt, EquityOrderReservation Hold);
    internal async Task<Authorized> ReadAuthorizedAsync(NpgsqlConnection c, NpgsqlTransaction tx, ArenaMatch match, Guid id, CancellationToken ct)
    {
        Guid owner; long admitted, seq; W.EquityLimitOrder order; V.CommandReceipt receipt;
        await using (var q = new NpgsqlCommand("""
            SELECT a.owner_id,a.admitted_ticks,d.payload,d.decision_sequence,d.receipt
            FROM qd_arena.order_admissions a JOIN qd_arena.dispatch_intents d ON d.order_id=a.order_id AND d.match_id=a.match_id
            WHERE a.match_id=@match AND a.order_id=@id AND d.journal_epoch=@epoch AND d.receipt IS NOT NULL
            """, c, tx))
        {
            q.Parameters.AddWithValue("match", match.Id); q.Parameters.AddWithValue("id", id); q.Parameters.AddWithValue("epoch", exchange.JournalEpoch);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Durable Arena dispatch authorization missing.");
            owner = r.GetGuid(0); admitted = r.GetInt64(1); order = W.EquityLimitOrder.Parser.ParseFrom(r.GetFieldValue<byte[]>(2));
            seq = r.GetInt64(3); receipt = V.CommandReceipt.Parser.ParseFrom(r.GetFieldValue<byte[]>(4));
        }
        OutcomeWire.ValidateReceipt(receipt, exchange.JournalEpoch, id); OutcomeWire.RequireSubmission(receipt.Record, order);
        if (seq != OutcomeWire.Sequence(receipt.Record) || order.OrderId != ExchangeWire.Id(id) ||
            admitted < match.StartedAtUtc!.Value.UtcTicks || admitted >= match.TradingEndsAtUtc!.Value.UtcTicks)
            throw new InvalidDataException("Invalid authorization sequence, identity or admission time.");
        var maker=await ArenaFinancialScope.ReadMakerAsync(c,tx,match,ct);
        var account = ArenaFinancialScope.Resolve(match,maker,owner);
        var accountType=ArenaFinancialScope.AccountType(maker,owner);
        exchange.Scope.RequireAccount(account); exchange.Scope.RequireBook(order.Book);
        if (order.AccountId != ExchangeWire.Id(account)) throw new InvalidDataException("Order account differs from participant.");
        await using var db = new QuantDeskDbContext(options);
        if (!await db.ComptesTrading.AsNoTracking().AnyAsync(a => a.Id == account && a.OwnerUserId == owner && a.AccountType == accountType && a.Currency == "USD", ct))
            throw new InvalidOperationException("Owned Arena account required.");
        var hold = await db.EquityOrderReservations.AsNoTracking().SingleOrDefaultAsync(h => h.OrderId == id, ct);
        if (hold is null || hold.AccountId != account || hold.SessionId != match.SessionId || hold.InstrumentId != order.Book.InstrumentId ||
            hold.OriginalQuantity != order.Quantity || hold.LimitPrice != ExchangeWire.ToUsd(order.LimitPriceUnits) ||
            hold.Side != (order.Side == W.Side.Buy ? EquityReservationSide.Buy : EquityReservationSide.Sell))
            throw new InvalidOperationException("Arena reservation payload mismatch.");
        return new(owner, order, receipt, hold);
    }
}
