using Grpc.Net.Client;
using QuantDesk.Exchange.Client;
using W = QuantDesk.Contracts.V1.Exchange;
using V = QuantDesk.Contracts.V2.Exchange;
using A = QuantDesk.Contracts.V3.Arena;

namespace QuantDesk.Exchange.Outcomes.Client;

// Internal trusted-backend transport only. No database admission or settlement here.
public sealed record ArenaTransportScope(Guid SessionId, Guid FirstAccountId, Guid SecondAccountId,
    long StartsAtMicros, long EndsAtMicros, Guid? LiquidityAccountId = null, string? LiquidityInstrumentId = null)
{
    public void Validate()
    {
        ExchangeWire.Id(SessionId); ExchangeWire.Id(FirstAccountId); ExchangeWire.Id(SecondAccountId);
        if (FirstAccountId == SecondAccountId || StartsAtMicros <= 0 || EndsAtMicros <= StartsAtMicros || EndsAtMicros > ExchangeWire.MaxUtcMicros)
            throw new ArgumentException("Invalid Arena scope.");
        if (LiquidityAccountId is Guid maker)
        {
            ExchangeWire.Id(maker);
            if (maker == FirstAccountId || maker == SecondAccountId || LiquidityInstrumentId is null ||
                LiquidityInstrumentId.Length is < 1 or > 128 || LiquidityInstrumentId.Any(c => c is < '!' or > '~'))
                throw new ArgumentException("Invalid Arena liquidity scope.");
        }
        else if (LiquidityInstrumentId is not null) throw new ArgumentException("Liquidity account required.");
    }
    public void RequireBook(W.BookKey book)
    {
        ExchangeWire.ValidateBook(book);
        if (book.SessionId != ExchangeWire.Id(SessionId) ||
            (LiquidityInstrumentId is not null && book.InstrumentId != LiquidityInstrumentId))
            throw new ArgumentException("Wrong Arena session or instrument.");
    }
    public void RequireAccount(Guid account)
    {
        if (account != FirstAccountId && account != SecondAccountId && account != LiquidityAccountId) throw new ArgumentException("Wrong Arena account.");
    }
}

// Trusted internal adapter contract; implementations must authenticate the journal and scope.
public interface IArenaDispatchTransport
{
    ArenaTransportScope Scope { get; }
    Guid JournalEpoch { get; }
    Task<V.CommandReceipt?> GetCommandReceiptAsync(Guid id, CancellationToken ct = default);
    Task<V.CommandReceipt> SubmitOrderAsync(Guid id, W.EquityLimitOrder order, CancellationToken ct = default);
    Task<V.DeliveryBatch> GetDeliveryBatchAsync(long after, uint maxCommands = 64, CancellationToken ct = default);
}

public interface IArenaCancellationTransport : IArenaDispatchTransport
{
    Task<V.CommandReceipt> CancelOrderAsync(Guid id, W.BookKey book, Guid orderId, Guid accountId, CancellationToken ct = default);
}

public sealed record ArenaSeal(long HighWatermark, long SealedAtMicros, long FrozenAtMicros = 0);
public interface IArenaEarlyFreezeTransport
{
    Task<long> FreezeAsync(CancellationToken ct = default);
}
public interface IArenaClosureTransport : IArenaCancellationTransport
{
    Task<ArenaSeal> SealAsync(CancellationToken ct = default);
}

public interface IArenaMarketTransport : IArenaClosureTransport
{
    Task<V.CommandReceipt> RegisterBookAsync(Guid id, W.BookKey book, CancellationToken ct = default);
}

public interface IArenaExpiryTransport : IArenaDispatchTransport
{
    Task<V.CommandReceipt> ExpireSubmissionAsync(Guid id, W.EquityLimitOrder order, CancellationToken ct = default);
}
public sealed record ArenaDepthLevel(decimal Price, long Quantity);
public sealed record ArenaBookDepth(long Sequence, ArenaDepthLevel[] Bids, ArenaDepthLevel[] Asks);
public sealed class ArenaExchangeClient : IDisposable, IArenaMarketTransport, IArenaExpiryTransport, IArenaEarlyFreezeTransport
{
    private readonly GrpcChannel channel;
    private readonly A.ArenaExchangeService.ArenaExchangeServiceClient stub;
    private readonly TimeSpan timeout;
    private readonly OutcomeTlsConnection tlsConnection;
    public ArenaTransportScope Scope { get; }
    public Guid JournalEpoch { get; }
    private string Epoch => ExchangeWire.Id(JournalEpoch);
    public ArenaExchangeClient(OutcomeTlsOptions tls, int port, Guid expectedEpoch, ArenaTransportScope scope, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(tls);
        Scope = scope ?? throw new ArgumentNullException(nameof(scope)); Scope.Validate();
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        ExchangeWire.ValidateEpoch(expectedEpoch); JournalEpoch = expectedEpoch;
        this.timeout = timeout ?? TimeSpan.FromSeconds(10);
        if (this.timeout <= TimeSpan.Zero || this.timeout > TimeSpan.FromMinutes(2)) throw new ArgumentOutOfRangeException(nameof(timeout));
        tlsConnection = new OutcomeTlsConnection(tls);
        try
        {
            channel = GrpcChannel.ForAddress($"https://127.0.0.1:{port}", new GrpcChannelOptions
            {
                HttpHandler = tlsConnection.Handler, DisposeHttpClient = true,
                MaxReceiveMessageSize = 1024 * 1024, MaxSendMessageSize = 64 * 1024
            });
            stub = new(channel);
        }
        catch { tlsConnection.Dispose(); throw; }
    }
    private DateTime Deadline() => DateTime.UtcNow.Add(timeout);
    private W.CommandIdentity Identity(Guid id) => new() { ExpectedJournalEpoch = Epoch, CommandId = ExchangeWire.Id(id) };
    public async Task<A.ArenaStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var x = await stub.GetStatusAsync(new W.StatusRequest(), deadline: Deadline(), cancellationToken: ct);
        return ValidateStatus(x);
    }
    private A.ArenaStatus ValidateStatus(A.ArenaStatus x)
    {
        if (!x.SupportsSubmissionExpiry || !x.Healthy || x.JournalEpoch != Epoch || x.HighWatermark < 0 || x.ArenaJournalFormat != (Scope.LiquidityAccountId.HasValue ? 2u : 1u) ||
            x.LiquidityAccountId != (Scope.LiquidityAccountId is Guid maker ? ExchangeWire.Id(maker) : "") ||
            x.LiquidityInstrumentId != (Scope.LiquidityInstrumentId ?? "") ||
            x.SessionId != ExchangeWire.Id(Scope.SessionId) || x.FirstAccountId != ExchangeWire.Id(Scope.FirstAccountId) ||
            x.SecondAccountId != ExchangeWire.Id(Scope.SecondAccountId) || x.StartsAtUtcUnixMicros != Scope.StartsAtMicros || x.EndsAtUtcUnixMicros != Scope.EndsAtMicros)
            throw new InvalidDataException("Unhealthy Arena exchange, wrong epoch, format or scope.");
        if (x.FrozenAtUtcUnixMicros != 0 && (x.FrozenAtUtcUnixMicros <= Scope.StartsAtMicros || x.FrozenAtUtcUnixMicros >= Scope.EndsAtMicros || x.FrozenAtUtcUnixMicros % 1000 != 0))
            throw new InvalidDataException("Invalid early cutoff.");
        if (x.OpenOrders < 0 || x.SealedAtUtcUnixMicros < 0 || (x.SealedAtUtcUnixMicros != 0 &&
            (x.SealedAtUtcUnixMicros < (x.FrozenAtUtcUnixMicros == 0 ? Scope.EndsAtMicros : x.FrozenAtUtcUnixMicros) || x.SealedAtUtcUnixMicros > ExchangeWire.MaxUtcMicros || x.OpenOrders != 0)))
            throw new InvalidDataException("Invalid Arena closure status.");
        return x;
    }
    public async Task<long> FreezeAsync(CancellationToken ct = default)
    {
        var status = await GetStatusAsync(ct);
        if (!status.SupportsEarlyFreeze) throw new InvalidOperationException("Native rebuild required for early termination.");
        var x = ValidateStatus(await stub.FreezeAsync(new A.ArenaSealRequest { ExpectedJournalEpoch = Epoch }, deadline: Deadline(), cancellationToken: ct));
        return x.FrozenAtUtcUnixMicros == 0 ? Scope.EndsAtMicros : x.FrozenAtUtcUnixMicros;
    }
    public async Task<ArenaSeal> SealAsync(CancellationToken ct = default)
    {
        await GetStatusAsync(ct);
        var x = ValidateStatus(await stub.SealAsync(new A.ArenaSealRequest { ExpectedJournalEpoch = Epoch }, deadline: Deadline(), cancellationToken: ct));
        if (x.SealedAtUtcUnixMicros == 0) throw new InvalidDataException("No durable Arena seal.");
        return new(x.HighWatermark, x.SealedAtUtcUnixMicros, x.FrozenAtUtcUnixMicros);
    }
    public async Task<V.CommandReceipt> RegisterBookAsync(Guid id, W.BookKey book, CancellationToken ct = default)
    {
        var b = book.Clone(); Scope.RequireBook(b);
        await GetStatusAsync(ct);
        var r = await stub.RegisterBookAsync(new W.RegisterBookRequest { Identity = Identity(id), Book = b }, deadline: Deadline(), cancellationToken: ct);
        OutcomeWire.ValidateReceipt(r, JournalEpoch, id); RequireScope(r.Record);
        var actual = r.Record.Accepted?.Registered?.Book ?? r.Record.Rejected?.RejectedRegistration?.Book;
        if (actual is null || !actual.Equals(b)) throw new InvalidDataException("Registration payload mismatch.");
        return r;
    }
    public async Task<V.CommandReceipt> SubmitOrderAsync(Guid id, W.EquityLimitOrder order, CancellationToken ct = default)
    {
        var copy = order.Clone(); ExchangeWire.ValidateOrder(copy);
        Scope.RequireBook(copy.Book); Scope.RequireAccount(ExchangeWire.ParseId(copy.AccountId));
        await GetStatusAsync(ct);
        var r = await stub.SubmitOrderAsync(new W.SubmitOrderRequest { Identity = Identity(id), Order = copy }, deadline: Deadline(), cancellationToken: ct);
        OutcomeWire.ValidateReceipt(r, JournalEpoch, id); RequireScope(r.Record);
        OutcomeWire.RequireSubmission(r.Record, copy);
        return r;
    }
    public async Task<V.CommandReceipt> ExpireSubmissionAsync(Guid id, W.EquityLimitOrder order, CancellationToken ct = default)
    {
        var copy = order.Clone(); ExchangeWire.ValidateOrder(copy);
        Scope.RequireBook(copy.Book); Scope.RequireAccount(ExchangeWire.ParseId(copy.AccountId));
        await GetStatusAsync(ct);
        var r = await stub.ExpireSubmissionAsync(new W.SubmitOrderRequest { Identity = Identity(id), Order = copy }, deadline: Deadline(), cancellationToken: ct);
        OutcomeWire.ValidateReceipt(r, JournalEpoch, id); RequireScope(r.Record); OutcomeWire.RequireSubmission(r.Record, copy);
        return r;
    }
    public async Task<ArenaBookDepth> GetBookDepthAsync(CancellationToken ct = default)
    {
        var book = new W.BookKey { SessionId = ExchangeWire.Id(Scope.SessionId), InstrumentId = Scope.LiquidityInstrumentId ?? throw new InvalidOperationException("Maker book required.") };
        Scope.RequireBook(book); await GetStatusAsync(ct);
        var x = await stub.GetBookDepthAsync(new A.ArenaDepthRequest { ExpectedJournalEpoch = Epoch, Book = book }, deadline: Deadline(), cancellationToken: ct);
        if (x.JournalEpoch != Epoch || x.HighWatermark < 0 || x.Bids.Count > 10 || x.Asks.Count > 10 || x.Bids.Concat(x.Asks).Any(l => l.PriceUnits <= 0 || l.Quantity <= 0))
            throw new InvalidDataException("Invalid book snapshot.");
        return new(x.HighWatermark, x.Bids.Select(l=>new ArenaDepthLevel(ExchangeWire.ToUsd(l.PriceUnits),l.Quantity)).ToArray(), x.Asks.Select(l=>new ArenaDepthLevel(ExchangeWire.ToUsd(l.PriceUnits),l.Quantity)).ToArray());
    }
    public async Task<V.CommandReceipt> CancelOrderAsync(Guid id, W.BookKey book, Guid orderId, Guid accountId, CancellationToken ct = default)
    {
        var b = book.Clone(); Scope.RequireBook(b);
        var order = ExchangeWire.Id(orderId); var account = ExchangeWire.Id(accountId);
        Scope.RequireAccount(accountId);
        await GetStatusAsync(ct);
        var r = await stub.CancelOrderAsync(new W.CancelOrderRequest { Identity = Identity(id), Book = b, OrderId = order, AccountId = account }, deadline: Deadline(), cancellationToken: ct);
        OutcomeWire.ValidateReceipt(r, JournalEpoch, id); RequireScope(r.Record);
        var actual = r.Record.Accepted?.Cancelled ?? r.Record.Rejected?.RejectedCancel;
        if (actual is null || !actual.Book.Equals(b) || actual.OrderId != order || actual.AccountId != account)
            throw new InvalidDataException("Cancellation payload mismatch.");
        return r;
    }
    // A lookup returns the original immutable payload. The caller must compare
    // it with its own durable intent before applying any financial effect.
    public async Task<V.CommandReceipt?> GetCommandReceiptAsync(Guid id, CancellationToken ct = default)
    {
        await GetStatusAsync(ct);
        var r = await stub.GetCommandReceiptAsync(new W.ReceiptRequest { Identity = Identity(id) }, deadline: Deadline(), cancellationToken: ct);
        if (r.Receipt is not null) { OutcomeWire.ValidateReceipt(r.Receipt, JournalEpoch, id); RequireScope(r.Receipt.Record); }
        return r.Receipt;
    }
    public async Task<V.DeliveryBatch> GetDeliveryBatchAsync(long after, uint maxCommands = 64, CancellationToken ct = default)
    {
        if (after < 0 || maxCommands is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(after));
        await GetStatusAsync(ct);
        var r = await stub.GetDeliveryBatchAsync(new W.DeliveryRequest { ExpectedJournalEpoch = Epoch, AfterCommandSequence = after, MaxCommands = maxCommands }, deadline: Deadline(), cancellationToken: ct);
        OutcomeWire.ValidateDelivery(r, JournalEpoch, after, maxCommands);
        foreach (var record in r.Records) RequireScope(record);
        return r;
    }
    private void RequireScope(V.DecisionRecord record)
    {
        var accepted = record.Accepted;
        var rejected = record.Rejected;
        var order = accepted?.Submitted?.Order ?? rejected?.RejectedSubmit;
        var cancel = accepted?.Cancelled ?? rejected?.RejectedCancel;
        var book = accepted?.Registered?.Book ?? rejected?.RejectedRegistration?.Book ?? order?.Book ?? cancel?.Book;
        if (book is null) throw new InvalidDataException("Missing Arena book.");
        Scope.RequireBook(book);
        if (order is not null) Scope.RequireAccount(ExchangeWire.ParseId(order.AccountId));
        if (cancel is not null) Scope.RequireAccount(ExchangeWire.ParseId(cancel.AccountId));
        if (accepted?.Submitted is { } submission)
            foreach (var fill in submission.Fills)
            {
                Scope.RequireBook(fill.Book);
                Scope.RequireAccount(ExchangeWire.ParseId(fill.BuyerAccountId));
                Scope.RequireAccount(ExchangeWire.ParseId(fill.SellerAccountId));
                if (fill.ExecutionTimeUtcUnixMicros < Scope.StartsAtMicros || fill.ExecutionTimeUtcUnixMicros >= Scope.EndsAtMicros)
                    throw new InvalidDataException("Fill outside Arena window.");
            }
    }
    public void Dispose() { try { channel.Dispose(); } finally { tlsConnection?.Dispose(); } }
}

