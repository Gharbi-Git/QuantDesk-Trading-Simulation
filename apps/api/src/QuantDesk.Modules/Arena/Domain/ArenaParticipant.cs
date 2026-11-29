namespace QuantDesk.Modules.Arena.Domain;

/// <summary>Human identity is a P00 user ID; bot identity is a distinct runtime
/// instance ID, not its strategy ID. These references are not authorization.</summary>
public sealed class ArenaCompetitor
{
    public Guid Id { get; }
    public ArenaCompetitorKind Kind { get; }
    public Guid? StrategyId { get; }

    private ArenaCompetitor(Guid id, ArenaCompetitorKind kind, Guid? strategyId)
    {
        if (id == Guid.Empty) throw new ArgumentException("Competitor ID is required.", nameof(id));
        if (kind == ArenaCompetitorKind.Bot && (!strategyId.HasValue || strategyId.Value == Guid.Empty))
            throw new ArgumentException("Bot strategy ID is required.", nameof(strategyId));
        Id = id;
        Kind = kind;
        StrategyId = strategyId;
    }

    public static ArenaCompetitor Human(Guid userId) => new(userId, ArenaCompetitorKind.Human, null);
    public static ArenaCompetitor Bot(Guid instanceId, Guid strategyId) => new(instanceId, ArenaCompetitorKind.Bot, strategyId);
}

/// <summary>Immutable participant snapshot; only the aggregate changes membership.</summary>
public sealed class ArenaParticipant
{
    public int Slot { get; }
    public ArenaCompetitor Competitor { get; }
    public Guid? TradingAccountId { get; }
    public bool IsReady { get; }

    internal ArenaParticipant(int slot, ArenaCompetitor competitor, Guid? tradingAccountId = null, bool isReady = false)
    {
        Slot = slot;
        Competitor = competitor;
        TradingAccountId = tradingAccountId;
        IsReady = isReady;
    }

    internal ArenaParticipant WithAccount(Guid accountId) => new(Slot, Competitor, accountId);
    internal ArenaParticipant Ready() => new(Slot, Competitor, TradingAccountId, true);
}
