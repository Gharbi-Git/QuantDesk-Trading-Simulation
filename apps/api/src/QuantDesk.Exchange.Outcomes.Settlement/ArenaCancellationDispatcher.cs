using Google.Protobuf;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using V = QuantDesk.Contracts.V2.Exchange;

namespace QuantDesk.Exchange.Outcomes.Settlement;

/// <summary>Trusted local-test coordinator. A cancel is not a financial release;
/// only the ordered consumer can release a confirmed remainder.</summary>
public sealed class ArenaCancellationDispatcher
{
    private readonly ArenaMatchRepository repo;
    private readonly IArenaCancellationTransport exchange;
    private readonly ArenaDeliveryConsumer authorization;
    public ArenaCancellationDispatcher(string connectionString, IArenaCancellationTransport transport)
    {
        repo = new(connectionString, allowSharedLobby: true); exchange = transport ?? throw new ArgumentNullException(nameof(transport));
        authorization = new(connectionString, transport);
    }

    public async Task PrepareAsync(Guid matchId, Guid ownerId, Guid orderId, Guid commandId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId); ExchangeWire.Id(ownerId); ExchangeWire.Id(orderId); ExchangeWire.Id(commandId);
        if (orderId == commandId) throw new ArgumentException("Cancellation needs a distinct command UUID.");
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        var match = await LockMatchAsync(c, tx, matchId, exchange, ct);
        var source = await authorization.ReadAuthorizedAsync(c, tx, match, orderId, ct);
        if (source.Owner != ownerId || source.Receipt.Record.Accepted?.Submitted is null)
            throw new InvalidOperationException("Accepted submission for cancellation owner required.");
        // Retry an existing intent even if the ordered consumer already released the hold.
        await using (var q = new NpgsqlCommand("SELECT command_id FROM qd_arena.cancellation_intents WHERE order_id=@order", c, tx))
        {
            q.Parameters.AddWithValue("order", orderId);
            if (await q.ExecuteScalarAsync(ct) is Guid existing)
            {
                if (existing != commandId) throw new InvalidOperationException("Cancellation UUID conflict.");
                var prior = await ReadIntentAsync(c, tx, matchId, exchange.JournalEpoch, commandId, ct);
                if (prior.Owner != ownerId || prior.OrderId != orderId) throw new InvalidOperationException("Cancellation identity conflict.");
                await tx.CommitAsync(ct); return;
            }
        }
        if (source.Hold.Status != EquityReservationStatus.Active) throw new InvalidOperationException("Active remainder required.");
        await using (var q = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM qd_arena.order_admissions WHERE order_id=@id)", c, tx))
        {
            q.Parameters.AddWithValue("id", commandId);
            if (await q.ExecuteScalarAsync(ct) is true) throw new InvalidOperationException("Cancellation UUID used for submission.");
        }
        await using (var q = new NpgsqlCommand("INSERT INTO qd_arena.cancellation_intents(command_id,order_id,match_id,journal_epoch,owner_id) VALUES (@id,@order,@match,@epoch,@owner) ON CONFLICT(command_id) DO NOTHING", c, tx))
        {
            q.Parameters.AddWithValue("id", commandId); q.Parameters.AddWithValue("order", orderId);
            q.Parameters.AddWithValue("match", matchId); q.Parameters.AddWithValue("epoch", exchange.JournalEpoch); q.Parameters.AddWithValue("owner", ownerId);
            if (await q.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Cancellation command UUID conflict.");
        }
        await tx.CommitAsync(ct);
    }

    public async Task<V.CommandReceipt> DispatchAsync(Guid matchId, Guid commandId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId); ExchangeWire.Id(commandId);
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        var match = await LockMatchAsync(c, tx, matchId, exchange, ct);
        var row = await ReadIntentAsync(c, tx, matchId, exchange.JournalEpoch, commandId, ct);
        var source = await authorization.ReadAuthorizedAsync(c, tx, match, row.OrderId, ct);
        if (source.Owner != row.Owner || source.Receipt.Record.Accepted?.Submitted is null)
            throw new InvalidOperationException("Cancellation source conflict.");
        var receipt = await exchange.GetCommandReceiptAsync(commandId, ct);
        if (row.Receipt is not null && (receipt is null || !row.Receipt.Equals(receipt)))
            throw new InvalidDataException("Stored cancellation receipt missing or changed.");
        receipt ??= await exchange.CancelOrderAsync(commandId, source.Order.Book.Clone(), row.OrderId, source.Hold.AccountId, ct);
        RequireDecision(receipt, exchange.JournalEpoch, commandId, source);
        long seq = OutcomeWire.Sequence(receipt.Record);
        var page = await exchange.GetDeliveryBatchAsync(seq - 1, 1, ct);
        OutcomeWire.ValidateDelivery(page, exchange.JournalEpoch, seq - 1, 1);
        if (page.Records.Count != 1 || !page.Records[0].Equals(receipt.Record)) throw new InvalidDataException("Cancellation delivery mismatch.");
        if (row.Receipt is null)
        {
            await using var q = new NpgsqlCommand("UPDATE qd_arena.cancellation_intents SET receipt=@receipt,decision_sequence=@seq WHERE command_id=@id AND receipt IS NULL", c, tx);
            q.Parameters.AddWithValue("id", commandId); q.Parameters.AddWithValue("receipt", receipt.ToByteArray()); q.Parameters.AddWithValue("seq", seq);
            if (await q.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Cancellation transition conflict.");
        }
        await tx.CommitAsync(ct); return receipt;
    }

    internal static async Task<ArenaMatch> LockMatchAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, IArenaDispatchTransport exchange, CancellationToken ct)
    {
        await using (var q = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE", c, tx))
        {
            q.Parameters.AddWithValue("id", id);
            if (await q.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Arena match not found.");
        }
        var match = (await ArenaMatchRepository.ReadCoreAsync(c, tx, id, ct))!.Match;
        if (match.State is not (ArenaMatchState.Running or ArenaMatchState.Finalizing) || await ArenaOrderDispatcher.ScopeForAsync(c,tx,match,ct) != exchange.Scope)
            throw new InvalidOperationException("Started Arena match and matching transport required.");
        await using (var q = new NpgsqlCommand("SELECT journal_epoch FROM qd_arena.dispatch_journals WHERE match_id=@id", c, tx))
        {
            q.Parameters.AddWithValue("id", id);
            if (await q.ExecuteScalarAsync(ct) is not Guid epoch || epoch != exchange.JournalEpoch)
                throw new InvalidOperationException("Arena journal binding required.");
        }
        return match;
    }

    internal sealed record Intent(Guid Owner, Guid OrderId, V.CommandReceipt? Receipt);
    internal static async Task<Intent> ReadIntentAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid matchId, Guid epoch, Guid id, CancellationToken ct)
    {
        await using var q = new NpgsqlCommand("SELECT owner_id,order_id,decision_sequence,receipt FROM qd_arena.cancellation_intents WHERE match_id=@match AND journal_epoch=@epoch AND command_id=@id", c, tx);
        q.Parameters.AddWithValue("match", matchId); q.Parameters.AddWithValue("epoch", epoch); q.Parameters.AddWithValue("id", id);
        await using var r = await q.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Durable Arena cancellation required.");
        var receipt = r.IsDBNull(3) ? null : V.CommandReceipt.Parser.ParseFrom(r.GetFieldValue<byte[]>(3));
        if (receipt is not null)
        {
            OutcomeWire.ValidateReceipt(receipt, epoch, id);
            if (r.IsDBNull(2) || r.GetInt64(2) != OutcomeWire.Sequence(receipt.Record)) throw new InvalidDataException("Cancellation sequence mismatch.");
        }
        return new(r.GetGuid(0), r.GetGuid(1), receipt);
    }

    internal static void RequireDecision(V.CommandReceipt receipt, Guid epoch, Guid commandId, ArenaDeliveryConsumer.Authorized source)
    {
        OutcomeWire.ValidateReceipt(receipt, epoch, commandId);
        var actual = receipt.Record.Accepted?.Cancelled ?? receipt.Record.Rejected?.RejectedCancel;
        if (actual is null || !actual.Book.Equals(source.Order.Book) || actual.OrderId != source.Order.OrderId || actual.AccountId != source.Order.AccountId ||
            OutcomeWire.Sequence(receipt.Record) <= OutcomeWire.Sequence(source.Receipt.Record))
            throw new InvalidDataException("Cancellation does not match the durable accepted submission.");
    }
}
