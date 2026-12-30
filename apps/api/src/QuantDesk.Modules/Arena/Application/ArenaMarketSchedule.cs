using QuantDesk.Modules.Portfolio.Domain.Entities;

namespace QuantDesk.Modules.Arena.Application;

// Integer-unit mirror of native arena_liquidity v1. One unit = 0.0001 USD.
public sealed record ArenaMarketPolicy(long TickSize, long InitialTicks, long MinTicks, long MaxTicks,
    long MaxMoveTicks, ulong Seed, int IntervalSeconds, long HalfSpreadTicks, long LevelSpacingTicks,
    int Levels, long QuantityPerLevel, long TargetInventory, long MaxInventory,
    long SharesPerSkewTick, long MaxSkewTicks)
{
    public const int MaxSteps = 100_000;
    public const long MaxPriceTicks = 1_000_000_000_000L;
    public const long InventoryLimit = 1_000_000_000L;
    public void Validate()
    {
        if (TickSize is < 1 or > 1_000_000 || MinTicks < 1 || MinTicks > InitialTicks || InitialTicks > MaxTicks ||
            MaxTicks > MaxPriceTicks || MaxMoveTicks < 0 || MaxMoveTicks > MaxPriceTicks || IntervalSeconds is < 1 or > 3600 ||
            HalfSpreadTicks is < 1 or > 1_000_000 || LevelSpacingTicks is < 1 or > 1_000_000 || Levels is < 1 or > 32 ||
            MaxInventory is < 1 or > InventoryLimit || TargetInventory < 0 || TargetInventory > MaxInventory ||
            QuantityPerLevel is < 1 or > InventoryLimit || SharesPerSkewTick is < 1 or > InventoryLimit ||
            MaxSkewTicks < 0 || MaxSkewTicks >= HalfSpreadTicks)
            throw new ArgumentException("Invalid reviewed market policy.");
    }
    public int StepAt(DateTimeOffset start, DateTimeOffset end, DateTimeOffset now)
    {
        Validate();
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero || now.Offset != TimeSpan.Zero ||
            end <= start || now < start || now >= end) throw new InvalidOperationException("Market clock outside trading window.");
        long interval = IntervalSeconds * TimeSpan.TicksPerSecond;
        if ((end.UtcTicks - start.UtcTicks - 1) / interval >= MaxSteps)
            throw new ArgumentException("Market schedule exceeds step ceiling.");
        return checked((int)((now.UtcTicks - start.UtcTicks) / interval));
    }
    public long ReferenceAt(int step)
    {
        Validate();
        if (step < 0 || step >= MaxSteps) throw new ArgumentOutOfRangeException(nameof(step));
        ulong state = Seed;
        long ticks = InitialTicks;
        for (int i = 0; i < step; i++)
        {
            ulong z;
            unchecked
            {
                z = (state += 0x9e3779b97f4a7c15UL);
                z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
                z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
                z ^= z >> 31;
            }
            long move = (long)(z % (ulong)(2 * MaxMoveTicks + 1)) - MaxMoveTicks;
            ticks = Math.Clamp(ticks + move, MinTicks, MaxTicks);
        }
        return checked(ticks * TickSize);
    }
    public ArenaMarketQuote[] Plan(int step, long availableCash, long totalShares, long availableShares)
    {
        var reference = ReferenceAt(step);
        if (availableCash < 0 || totalShares < 0 || totalShares > InventoryLimit || availableShares < 0 || availableShares > totalShares)
            throw new ArgumentException("Invalid settled inventory snapshot.");
        long skew = Math.Clamp((TargetInventory - totalShares) / SharesPerSkewTick, -MaxSkewTicks, MaxSkewTicks);
        long center = reference / TickSize + skew;
        long buyCapacity = Math.Max(0, MaxInventory - totalShares), sellCapacity = availableShares;
        var bids = new List<ArenaMarketQuote>(); var asks = new List<ArenaMarketQuote>();
        for (int i = 0; i < Levels; i++)
        {
            long offset = HalfSpreadTicks + i * LevelSpacingTicks;
            long bid = center - offset, ask = center + offset;
            if (bid > 0 && bid <= MaxPriceTicks)
            {
                long price = bid * TickSize;
                long qty = Math.Min(QuantityPerLevel, Math.Min(buyCapacity, availableCash / price));
                if (qty > 0) { bids.Add(new(EquityReservationSide.Buy,price,qty)); availableCash -= price * qty; buyCapacity -= qty; }
            }
            if (ask > 0 && ask <= MaxPriceTicks)
            {
                long price = ask * TickSize;
                long qty = Math.Min(QuantityPerLevel, Math.Min(sellCapacity,long.MaxValue / price));
                if (qty > 0) { asks.Add(new(EquityReservationSide.Sell,price,qty)); sellCapacity -= qty; }
            }
        }
        return bids.Concat(asks).ToArray();
    }
}
public sealed record ArenaMarketQuote(EquityReservationSide Side, long PriceUnits, long Quantity)
{
    public decimal LimitPrice => PriceUnits / 10000m;
}
