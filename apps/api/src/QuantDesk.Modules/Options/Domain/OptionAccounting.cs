namespace QuantDesk.Modules.Options.Domain;

public enum OptionKind { Call, Put }
public enum OptionEventKind { ReserveBuy, ReserveSell, Fill, Release, Expire }
public enum OptionSide { Buy, Sell }
public enum OptionOrderStatus { Active, Filled, Released }

/// <summary>Internal domain contract; adapter maps Dev 1's identifiers and financial clock.
/// Initial support: long-only, European, cash-settled USD options. Premium is per underlying unit.</summary>
public sealed record OptionTerms(Guid ScopeId, string InstrumentId, string UnderlyingId,
    OptionKind Kind, decimal Strike, int Multiplier, DateTime ExpiresAtMarketUtc);
public sealed record OptionHolding(long Quantity, decimal CostBasis, decimal RealizedPnl, bool Expired = false)
{
    public static OptionHolding Empty => new(0, 0m, 0m);
}
public sealed record OptionReservation(Guid OrderId, OptionSide Side, long OriginalQuantity,
    long FilledQuantity, decimal LimitPremium, OptionOrderStatus Status)
{
    public long Remaining => Status == OptionOrderStatus.Active ? OriginalQuantity - FilledQuantity : 0L;
}
/// <summary>Trusted instruction, never a browser request. EventId identifies one account leg;
/// a duplicate ID with different terms must be rejected by the transaction store.</summary>
public sealed record OptionInstruction(Guid EventId, Guid ScopeId, string InstrumentId,
    OptionEventKind Kind, DateTime MarketTimeUtc, Guid? OrderId = null,
    long Quantity = 0, decimal Price = 0m);
public sealed record OptionTransition(OptionHolding Holding, OptionReservation? Reservation, decimal CashDelta);

public static class OptionAccountingRules
{
    public const decimal MaxCash = 9999999999999999.9999m;
    private const decimal MaxBasis = 99999999999999999999.99999999m;

    public static void ValidateTerms(OptionTerms t)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (t.ScopeId == Guid.Empty || !ValidId(t.InstrumentId) || !ValidId(t.UnderlyingId) ||
            !Enum.IsDefined(t.Kind) || t.Multiplier <= 0 || t.ExpiresAtMarketUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Invalid option terms.");
        ValidatePrice(t.Strike, false);
    }
    private static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 128 && id == id.Trim();
    private static void ValidatePrice(decimal price, bool allowZero)
    {
        if (price < 0 || (!allowZero && price == 0) || price > MaxCash || decimal.Round(price, 4) != price)
            throw new ArgumentOutOfRangeException(nameof(price), "Invalid option premium or settlement price.");
    }
    public static decimal Notional(long contracts, int multiplier, decimal premium, bool allowZero = false)
    {
        if (contracts <= 0 || multiplier <= 0) throw new ArgumentOutOfRangeException(nameof(contracts));
        ValidatePrice(premium, allowZero);
        var value = checked(contracts * (decimal)multiplier * premium);
        if (value > MaxCash) throw new ArgumentOutOfRangeException(nameof(premium), "Cash precision exceeded.");
        return value;
    }
    public static decimal ReservedCash(OptionTerms t, OptionReservation r) =>
        r.Side == OptionSide.Buy && r.Remaining > 0 ? Notional(r.Remaining, t.Multiplier, r.LimitPremium) : 0m;
    public static decimal PayoffPerUnit(OptionTerms t, decimal underlyingSettlement)
    {
        ValidateTerms(t); ValidatePrice(underlyingSettlement, true);
        return t.Kind == OptionKind.Call ? Math.Max(0m, underlyingSettlement - t.Strike) : Math.Max(0m, t.Strike - underlyingSettlement);
    }
    private static void ValidateHolding(OptionHolding h)
    {
        if (h.Quantity < 0 || h.CostBasis < 0 || h.CostBasis > MaxBasis || Math.Abs(h.RealizedPnl) > MaxBasis ||
            decimal.Round(h.CostBasis, 8) != h.CostBasis || decimal.Round(h.RealizedPnl, 8) != h.RealizedPnl ||
            (h.Quantity == 0 && h.CostBasis != 0) || (h.Expired && h.Quantity != 0))
            throw new InvalidOperationException("Invalid option holding.");
    }
    private static void ValidateReservation(OptionReservation r)
    {
        if (r.OrderId == Guid.Empty || !Enum.IsDefined(r.Side) || !Enum.IsDefined(r.Status) ||
            r.OriginalQuantity <= 0 || r.FilledQuantity < 0 || r.FilledQuantity > r.OriginalQuantity ||
            ((r.Status == OptionOrderStatus.Filled) != (r.FilledQuantity == r.OriginalQuantity)))
            throw new InvalidOperationException("Invalid option reservation.");
        ValidatePrice(r.LimitPremium, false);
    }
    /// <summary>Pure transition. Cash is the settled virtual balance; reservedCash includes all
    /// stock and option BUY holds; reservedContracts and activeOrders are for this contract.
    /// The repository must obtain these under the common account lock.</summary>
    public static OptionTransition Apply(OptionTerms t, OptionHolding h, OptionReservation? r,
        OptionInstruction e, decimal cash, decimal reservedCash, long reservedContracts, int activeOrders)
    {
        ValidateTerms(t); ValidateHolding(h);
        if (r is not null) ValidateReservation(r);
        if (e.EventId == Guid.Empty || e.ScopeId != t.ScopeId || e.InstrumentId != t.InstrumentId ||
            e.MarketTimeUtc.Kind != DateTimeKind.Utc || !Enum.IsDefined(e.Kind))
            throw new ArgumentException("Invalid or mismatched instruction.");
        if (cash < 0 || cash > MaxCash || reservedCash < 0 || reservedCash > cash || reservedContracts < 0 ||
            reservedContracts > h.Quantity || activeOrders < 0)
            throw new InvalidOperationException("Inconsistent financial availability.");
        if (r is not null && r.Status == OptionOrderStatus.Active &&
            (activeOrders == 0 || (r.Side == OptionSide.Buy && ReservedCash(t, r) > reservedCash) ||
             (r.Side == OptionSide.Sell && r.Remaining > reservedContracts)))
            throw new InvalidOperationException("Reservation is absent from aggregate holds.");
        if (h.Expired) throw new InvalidOperationException("Contract already expired for this account.");
        if ((e.Kind is OptionEventKind.ReserveBuy or OptionEventKind.ReserveSell or OptionEventKind.Fill) &&
            e.MarketTimeUtc >= t.ExpiresAtMarketUtc) throw new InvalidOperationException("Contract has reached expiration.");
        OptionTransition result;
        switch (e.Kind)
        {
            case OptionEventKind.ReserveBuy:
            case OptionEventKind.ReserveSell:
                if (r is not null || e.OrderId is null || e.OrderId == Guid.Empty) throw new InvalidOperationException("Order already exists or missing ID.");
                var required = Notional(e.Quantity, t.Multiplier, e.Price);
                var side = e.Kind == OptionEventKind.ReserveBuy ? OptionSide.Buy : OptionSide.Sell;
                if (side == OptionSide.Buy ? required > cash - reservedCash : e.Quantity > h.Quantity - reservedContracts)
                    throw new InvalidOperationException("Insufficient available cash or contracts.");
                result = new(h, new(e.OrderId.Value, side, e.Quantity, 0, e.Price, OptionOrderStatus.Active), 0m);
                break;
            case OptionEventKind.Fill:
                var fillOrder = RequireActive(r, e);
                var gross = Notional(e.Quantity, t.Multiplier, e.Price);
                if (e.Quantity > fillOrder.Remaining || (fillOrder.Side == OptionSide.Buy ? e.Price > fillOrder.LimitPremium : e.Price < fillOrder.LimitPremium))
                    throw new InvalidOperationException("Execution exceeds reservation or limit.");
                var filled = checked(fillOrder.FilledQuantity + e.Quantity);
                var next = fillOrder with { FilledQuantity = filled, Status = filled == fillOrder.OriginalQuantity ? OptionOrderStatus.Filled : OptionOrderStatus.Active };
                if (fillOrder.Side == OptionSide.Buy)
                {
                    if (gross > ReservedCash(t, fillOrder) || cash - gross < reservedCash - ReservedCash(t, fillOrder) + ReservedCash(t, next))
                        throw new InvalidOperationException("Execution violates buying power.");
                    result = new(h with { Quantity = checked(h.Quantity + e.Quantity), CostBasis = checked(h.CostBasis + gross) }, next, -gross);
                }
                else result = new(Close(h, e.Quantity, gross), next, gross);
                break;
            case OptionEventKind.Release:
                var releaseOrder = RequireActive(r, e);
                if (e.Quantity != 0 || e.Price != 0m) throw new ArgumentException("Release has no quantity or price.");
                result = new(h, releaseOrder with { Status = OptionOrderStatus.Released }, 0m);
                break;
            case OptionEventKind.Expire:
                if (e.OrderId is not null || e.Quantity != 0 || e.MarketTimeUtc != t.ExpiresAtMarketUtc || activeOrders != 0)
                    throw new InvalidOperationException("Expiration needs the official expiration instant and drained orders.");
                var payoff = PayoffPerUnit(t, e.Price);
                var proceeds = h.Quantity == 0 ? 0m : Notional(h.Quantity, t.Multiplier, payoff, true);
                var closed = h.Quantity == 0 ? h : Close(h, h.Quantity, proceeds);
                result = new(closed with { Expired = true }, null, proceeds);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(e));
        }
        ValidateHolding(result.Holding);
        if (checked(cash + result.CashDelta) > MaxCash || cash + result.CashDelta < 0)
            throw new InvalidOperationException("Cash precision or balance exceeded.");
        return result;
    }
    private static OptionReservation RequireActive(OptionReservation? r, OptionInstruction e)
    {
        if (r is null || r.OrderId != e.OrderId || r.Status != OptionOrderStatus.Active)
            throw new InvalidOperationException("Active matching reservation required.");
        return r;
    }
    private static OptionHolding Close(OptionHolding h, long quantity, decimal proceeds)
    {
        if (quantity <= 0 || quantity > h.Quantity) throw new InvalidOperationException("Cannot sell unowned contracts.");
        var released = quantity == h.Quantity ? h.CostBasis : decimal.Round(h.CostBasis / h.Quantity * quantity, 8, MidpointRounding.ToEven);
        return h with { Quantity = h.Quantity - quantity, CostBasis = h.CostBasis - released,
            RealizedPnl = checked(h.RealizedPnl + proceeds - released) };
    }
}
