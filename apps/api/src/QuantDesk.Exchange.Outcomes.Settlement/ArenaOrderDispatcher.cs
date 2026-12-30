using Google.Protobuf;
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
using W = QuantDesk.Contracts.V1.Exchange;
using V = QuantDesk.Contracts.V2.Exchange;

namespace QuantDesk.Exchange.Outcomes.Settlement;

/// <summary>Explicit local-test-only trusted coordinator. No public endpoint, worker, book provisioning,
/// settlement or reservation release. All other exchange and financial writers must be stopped.
/// An uncertain command retains its hold; only ordered settlement may later release it.</summary>
public sealed class ArenaOrderDispatcher
{
    private readonly ArenaMatchRepository repo;
    private readonly IArenaDispatchTransport exchange;
    private readonly TimeProvider clock;
    public ArenaOrderDispatcher(ArenaMatchRepository repository, IArenaDispatchTransport transport, TimeProvider clock)
    {
        repo = repository ?? throw new ArgumentNullException(nameof(repository));
        exchange = transport ?? throw new ArgumentNullException(nameof(transport));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        ExchangeWire.ValidateEpoch(exchange.JournalEpoch);
        exchange.Scope.Validate();
    }

    // Conservatively narrow the exact 100ns domain window to native microseconds.
    public static ArenaTransportScope ScopeFor(ArenaMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (match.StartedAtUtc is not DateTimeOffset start || match.TradingEndsAtUtc is not DateTimeOffset end)
            throw new InvalidOperationException("Started match required.");
        var p = match.Participants.OrderBy(x => x.Slot).ToArray();
        if (p.Length != 2) throw new InvalidOperationException("Two participants required.");
        var first = ArenaPvpOrderPolicy.ResolveAccount(match, p[0].Competitor.Id, match.SessionId);
        var second = ArenaPvpOrderPolicy.ResolveAccount(match, p[1].Competitor.Id, match.SessionId);
        long startTicks = start.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        long endTicks = end.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        if (startTicks <= 0 || endTicks <= 0) throw new InvalidOperationException("Positive Unix times required.");
        var scope = new ArenaTransportScope(match.SessionId, first, second, (startTicks + 9) / 10, endTicks / 10);
        scope.Validate(); return scope;
    }

    internal static async Task<ArenaTransportScope> ScopeForAsync(NpgsqlConnection c,NpgsqlTransaction tx,ArenaMatch match,CancellationToken ct)
    {
        var scope=ScopeFor(match);
        var maker=await ArenaFinancialScope.ReadMakerAsync(c,tx,match,ct);
        if(maker is not null) scope=scope with {LiquidityAccountId=maker.Account,LiquidityInstrumentId=maker.Instrument};
        scope.Validate(); return scope;
    }

    // Durable intent is committed BEFORE any RPC. The admitted order UUID is also the command UUID.
    public async Task PrepareAsync(Guid matchId, Guid orderId, CancellationToken ct = default)
    {
        ExchangeWire.Id(matchId); ExchangeWire.Id(orderId);
        await using var c = await repo.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var match = await LockMatchAsync(c, tx, matchId, ct);
        await using var db = await OpenDbAsync(c, tx, ct);
        var source = await ReadSourceAsync(c, tx, db, match, orderId, ct);
        var prior = await ReadIntentAsync(c, tx, matchId, orderId, ct);
        if (prior is not null) RequirePayload(prior, source.Order);
        else
        {
            await RequireSendAllowedAsync(c, tx, db, match, source, ct);
            await using (var collision = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM qd_arena.cancellation_intents WHERE command_id=@id)", c, tx))
            {
                collision.Parameters.AddWithValue("id", orderId);
                if (await collision.ExecuteScalarAsync(ct) is true) throw new InvalidOperationException("Order UUID already used for cancellation.");
            }
            await using (var bind = new NpgsqlCommand("INSERT INTO qd_arena.dispatch_journals(match_id,journal_epoch) VALUES (@match,@epoch) ON CONFLICT(match_id) DO NOTHING", c, tx))
            {
                bind.Parameters.AddWithValue("match", matchId); bind.Parameters.AddWithValue("epoch", exchange.JournalEpoch);
                await bind.ExecuteNonQueryAsync(ct);
            }
            await using (var check = new NpgsqlCommand("SELECT journal_epoch FROM qd_arena.dispatch_journals WHERE match_id=@match", c, tx))
            {
                check.Parameters.AddWithValue("match", matchId);
                if (await check.ExecuteScalarAsync(ct) is not Guid epoch || epoch != exchange.JournalEpoch)
                    throw new InvalidOperationException("Arena journal epoch conflict.");
            }
            await using var insert = new NpgsqlCommand("INSERT INTO qd_arena.dispatch_intents(order_id,match_id,journal_epoch,payload) VALUES (@order,@match,@epoch,@payload)", c, tx);
            insert.Parameters.AddWithValue("order", orderId); insert.Parameters.AddWithValue("match", matchId);
            insert.Parameters.AddWithValue("epoch", exchange.JournalEpoch); insert.Parameters.AddWithValue("payload", source.Order.ToByteArray());
            await insert.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    // Serialize per match, including lifecycle changes, while doing bounded RPCs.
    // Unknown/failed RPC or DB commit leaves the existing intent and reservation intact.
    public Task<V.CommandReceipt> DispatchAsync(Guid matchId, Guid orderId, CancellationToken ct = default) =>
        DispatchCoreAsync(matchId, orderId, null, false, ct);

    // Market refresh must never send an old prepared quote merely to resolve its outcome.
    internal Task<V.CommandReceipt> RecoverAsync(Guid matchId, Guid orderId, CancellationToken ct) =>
        DispatchCoreAsync(matchId, orderId, null, true, ct);
    internal Task<V.CommandReceipt> ExpireAsync(Guid matchId, Guid orderId, CancellationToken ct) =>
        DispatchCoreAsync(matchId, orderId, null, true, ct, expireMissing: true);
    internal Task<V.CommandReceipt> DispatchBeforeAsync(Guid matchId, Guid orderId, DateTimeOffset tickEnd, CancellationToken ct) =>
        DispatchCoreAsync(matchId, orderId, tickEnd, false, ct);

    private async Task<V.CommandReceipt> DispatchCoreAsync(Guid matchId, Guid orderId, DateTimeOffset? tickEnd, bool recoverOnly, CancellationToken ct, bool expireMissing = false)
    {
        ExchangeWire.Id(matchId); ExchangeWire.Id(orderId);
        await using var c = await repo.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var match = await LockMatchAsync(c, tx, matchId, ct);
        var row = await ReadIntentAsync(c, tx, matchId, orderId, ct) ?? throw new InvalidOperationException("Durable Arena dispatch intent required.");
        await using var db = await OpenDbAsync(c, tx, ct);
        var source = await ReadSourceAsync(c, tx, db, match, orderId, ct);
        RequirePayload(row, source.Order);
        var receipt = await exchange.GetCommandReceiptAsync(orderId, ct);
        if (row.Receipt is not null && (receipt is null || !row.Receipt.Equals(receipt)))
            throw new InvalidDataException("Stored decision missing or changed; manual reconciliation required.");
        if (receipt is null)
        {
            if (expireMissing && exchange is IArenaExpiryTransport expiry)
                receipt = await expiry.ExpireSubmissionAsync(orderId, row.Order.Clone(), ct);
            else
            {
                if (recoverOnly) throw new InvalidOperationException("Prepared quote has no durable receipt; hold retained.");
                if (tickEnd is DateTimeOffset end && clock.GetUtcNow() >= end)
                    throw new ArenaTickElapsedException();
                await RequireSendAllowedAsync(c, tx, db, match, source, ct);
                if (tickEnd is DateTimeOffset deadline && clock.GetUtcNow() >= deadline)
                    throw new ArenaTickElapsedException();
                receipt = await exchange.SubmitOrderAsync(orderId, row.Order.Clone(), ct);
            }
        }
        OutcomeWire.ValidateReceipt(receipt, exchange.JournalEpoch, orderId);
        OutcomeWire.RequireSubmission(receipt.Record, row.Order);
        if (receipt.Record.Accepted?.Submitted is { } submitted)
            foreach (var fill in submitted.Fills)
            {
                exchange.Scope.RequireBook(fill.Book);
                exchange.Scope.RequireAccount(ExchangeWire.ParseId(fill.BuyerAccountId));
                exchange.Scope.RequireAccount(ExchangeWire.ParseId(fill.SellerAccountId));
                if (fill.ExecutionTimeUtcUnixMicros < exchange.Scope.StartsAtMicros || fill.ExecutionTimeUtcUnixMicros >= exchange.Scope.EndsAtMicros)
                    throw new InvalidDataException("Fill outside Arena window.");
            }
        long seq = OutcomeWire.Sequence(receipt.Record);
        var page = await exchange.GetDeliveryBatchAsync(seq - 1, 1, ct);
        OutcomeWire.ValidateDelivery(page, exchange.JournalEpoch, seq - 1, 1);
        if (page.Records.Count != 1 || !page.Records[0].Equals(receipt.Record))
            throw new InvalidDataException("Receipt differs from durable journal delivery.");
        if (row.Receipt is null)
        {
            await using var update = new NpgsqlCommand("UPDATE qd_arena.dispatch_intents SET decision_sequence=@seq,receipt=@receipt WHERE order_id=@order AND receipt IS NULL", c, tx);
            update.Parameters.AddWithValue("seq", seq); update.Parameters.AddWithValue("receipt", receipt.ToByteArray()); update.Parameters.AddWithValue("order", orderId);
            if (await update.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Dispatch intent changed.");
        }
        await tx.CommitAsync(ct);
        return receipt;
    }

    private async Task<ArenaMatch> LockMatchAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE", c, tx);
        cmd.Parameters.AddWithValue("id", id);
        if (await cmd.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Arena match not found.");
        var match = (await ArenaMatchRepository.ReadCoreAsync(c, tx, id, ct))!.Match;
        if (await ScopeForAsync(c,tx,match,ct) != exchange.Scope) throw new InvalidOperationException("Transport scope differs from persisted match.");
        return match;
    }
    private static async Task<QuantDeskDbContext> OpenDbAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var db = new QuantDeskDbContext(new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options);
        try { await db.Database.UseTransactionAsync(tx, ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
    private sealed record Source(Guid User, W.EquityLimitOrder Order);
    private static async Task<Source> ReadSourceAsync(NpgsqlConnection c, NpgsqlTransaction tx, QuantDeskDbContext db, ArenaMatch match, Guid orderId, CancellationToken ct)
    {
        Guid user; long admitted;
        await using (var cmd = new NpgsqlCommand("SELECT owner_id,admitted_ticks FROM qd_arena.order_admissions WHERE match_id=@match AND order_id=@order", c, tx))
        {
            cmd.Parameters.AddWithValue("match", match.Id); cmd.Parameters.AddWithValue("order", orderId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Arena admission required.");
            user = r.GetGuid(0); admitted = r.GetInt64(1);
        }
        if (admitted < match.StartedAtUtc!.Value.UtcTicks || admitted >= match.TradingEndsAtUtc!.Value.UtcTicks)
            throw new InvalidOperationException("Invalid admission timestamp.");
        var maker=await ArenaFinancialScope.ReadMakerAsync(c,tx,match,ct);
        Guid account = ArenaFinancialScope.Resolve(match,maker,user);
        var hold = await db.EquityOrderReservations.AsNoTracking().SingleOrDefaultAsync(x => x.OrderId == orderId, ct);
        if (hold is null || hold.AccountId != account || hold.SessionId != match.SessionId)
            throw new InvalidOperationException("Admission/reservation mismatch.");
        ArenaFinancialScope.RequireInstrument(maker,hold.InstrumentId);
        var side = hold.Side switch { EquityReservationSide.Buy => W.Side.Buy, EquityReservationSide.Sell => W.Side.Sell, _ => throw new InvalidOperationException("Invalid reservation side.") };
        return new(user, ExchangeWire.CreateOrder(match.SessionId, hold.InstrumentId, orderId, account, side, hold.LimitPrice, hold.OriginalQuantity));
    }
    private async Task RequireSendAllowedAsync(NpgsqlConnection c, NpgsqlTransaction tx, QuantDeskDbContext db, ArenaMatch match, Source source, CancellationToken ct)
    {
        ArenaPvpOrderPolicy.RequireOpen(match, clock.GetUtcNow());
        // Recheck both identities and lock them against suspension before transmitting a new command.
        foreach (var p in match.Participants.OrderBy(p => p.Competitor.Id))
        {
            await using var cmd = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@id FOR SHARE", c, tx);
            cmd.Parameters.AddWithValue("id", p.Competitor.Id);
            if (await cmd.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Both PvP identities must be active.");
        }
        await using (var cmd = new NpgsqlCommand("SELECT count(*) FROM qd_arena.readiness_confirmations WHERE match_id=@id", c, tx))
        {
            cmd.Parameters.AddWithValue("id", match.Id);
            if (await cmd.ExecuteScalarAsync(ct) is not 2L) throw new InvalidOperationException("Persisted readiness required.");
        }
        var maker=await ArenaFinancialScope.ReadMakerAsync(c,tx,match,ct);
        if(maker is not null) await ArenaFinancialScope.RequireMakerIdentityAsync(c,tx,maker,ct);
        exchange.Scope.RequireBook(source.Order.Book);
        exchange.Scope.RequireAccount(ExchangeWire.ParseId(source.Order.AccountId));
        var account = await PortfolioReservationService.LockOwnedAccountAsync(db, source.User, ExchangeWire.ParseId(source.Order.AccountId), ct);
        if (account.AccountType != ArenaFinancialScope.AccountType(maker,source.User)) throw new InvalidOperationException("Arena account required.");
        var orderId = ExchangeWire.ParseId(source.Order.OrderId);
        var hold = await db.EquityOrderReservations.AsNoTracking().SingleAsync(x => x.OrderId == orderId, ct);
        if (hold.Status != EquityReservationStatus.Active || hold.RemainingQuantity != source.Order.Quantity || hold.FilledQuantity != 0 ||
            hold.AccountId != account.Id || hold.SessionId != match.SessionId || hold.InstrumentId != source.Order.Book.InstrumentId ||
            hold.LimitPrice != ExchangeWire.ToUsd(source.Order.LimitPriceUnits) || hold.OriginalQuantity != source.Order.Quantity ||
            (source.Order.Side == W.Side.Buy ? hold.Side != EquityReservationSide.Buy : hold.Side != EquityReservationSide.Sell))
            throw new InvalidOperationException("Exact full active Arena hold required.");
        var now = clock.GetUtcNow();
        ArenaPvpOrderPolicy.RequireOpen(match, now);
        if (now < ExchangeWire.ToUtc(exchange.Scope.StartsAtMicros) || now >= ExchangeWire.ToUtc(exchange.Scope.EndsAtMicros))
            throw new InvalidOperationException("Outside conservative native trading window.");
    }
    private sealed record Intent(W.EquityLimitOrder Order, V.CommandReceipt? Receipt);
    private async Task<Intent?> ReadIntentAsync(NpgsqlConnection c, NpgsqlTransaction tx, Guid matchId, Guid orderId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT match_id,journal_epoch,payload,decision_sequence,receipt FROM qd_arena.dispatch_intents WHERE order_id=@order FOR UPDATE", c, tx);
        cmd.Parameters.AddWithValue("order", orderId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        if (r.GetGuid(0) != matchId || r.GetGuid(1) != exchange.JournalEpoch) throw new InvalidOperationException("Dispatch identity or epoch conflict.");
        var order = W.EquityLimitOrder.Parser.ParseFrom(r.GetFieldValue<byte[]>(2));
        var receipt = r.IsDBNull(4) ? null : V.CommandReceipt.Parser.ParseFrom(r.GetFieldValue<byte[]>(4));
        if (receipt is not null)
        {
            OutcomeWire.ValidateReceipt(receipt, exchange.JournalEpoch, orderId);
            OutcomeWire.RequireSubmission(receipt.Record, order);
            if (r.IsDBNull(3) || r.GetInt64(3) != OutcomeWire.Sequence(receipt.Record)) throw new InvalidDataException("Stored sequence mismatch.");
        }
        return new(order, receipt);
    }
    private static void RequirePayload(Intent intent, W.EquityLimitOrder source)
    {
        if (!intent.Order.Equals(source)) throw new InvalidOperationException("Persisted dispatch payload conflict.");
    }
}
