namespace QuantDesk.Modules.Arena.Domain;

/// <summary>In-memory aggregate, not a persistent service or an authorization boundary.
/// All mutation must eventually be serialized by the application/persistence layer.
/// Times are explicit UTC values supplied by a trusted clock, not a player's request.</summary>
public sealed class ArenaMatch
{
    private readonly List<ArenaParticipant> _participants = new(2);
    public Guid Id { get; }
    public Guid SessionId { get; }
    public ArenaMode Mode { get; }
    public ArenaRules Rules { get; }
    public ArenaMatchState State { get; private set; } = ArenaMatchState.Waiting;
    public IReadOnlyList<ArenaParticipant> Participants => _participants.AsReadOnly();
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset LastChangedAtUtc { get; private set; }
    public DateTimeOffset? WarmupEndsAtUtc { get; private set; }
    public DateTimeOffset? CountdownEndsAtUtc { get; private set; }
    public DateTimeOffset? StartedAtUtc { get; private set; }
    public DateTimeOffset? TradingEndsAtUtc { get; private set; }
    public DateTimeOffset? FinalizingAtUtc { get; private set; }
    public DateTimeOffset? EffectiveTradingEndsAtUtc => FinalizingAtUtc is DateTimeOffset f && TradingEndsAtUtc is DateTimeOffset e && f < e ? f : TradingEndsAtUtc;
    public DateTimeOffset? CompletedAtUtc { get; private set; }
    public DateTimeOffset? CancelledAtUtc { get; private set; }

    public ArenaMatch(Guid id, Guid sessionId, ArenaMode mode, ArenaRules rules, DateTimeOffset now)
    {
        if (id == Guid.Empty) throw new ArgumentException("Match ID is required.", nameof(id));
        if (sessionId == Guid.Empty) throw new ArgumentException("Session ID is required.", nameof(sessionId));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        ArgumentNullException.ThrowIfNull(rules);
        RequireUtc(now);
        Id = id;
        SessionId = sessionId;
        Mode = mode;
        Rules = rules;
        CreatedAtUtc = LastChangedAtUtc = now;
    }

    public void Join(ArenaCompetitor competitor, DateTimeOffset now)
    {
        Require(ArenaMatchState.Waiting, now);
        ArgumentNullException.ThrowIfNull(competitor);
        if (_participants.Count == 2) throw new InvalidOperationException("Match is full.");
        if (_participants.Any(p => p.Competitor.Id == competitor.Id))
            throw new InvalidOperationException("Competitor already joined.");
        int humans = Mode switch { ArenaMode.PvP => 2, ArenaMode.PvBot => 1, ArenaMode.BotBot => 0, _ => throw new InvalidOperationException() };
        int capacity = competitor.Kind == ArenaCompetitorKind.Human ? humans : 2 - humans;
        if (_participants.Count(p => p.Competitor.Kind == competitor.Kind) >= capacity)
            throw new InvalidOperationException("Competitor kind is not available in this mode.");
        _participants.Add(new ArenaParticipant(_participants.Count + 1, competitor));
        LastChangedAtUtc = now;
    }

    // Caller must first verify M07 account ownership, Arena type, equal funding and
    // global exclusivity. This method only enforces local references and distinctness.
    public void AttachTradingAccount(Guid competitorId, Guid accountId, DateTimeOffset now)
    {
        Require(ArenaMatchState.Waiting, now);
        if (accountId == Guid.Empty) throw new ArgumentException("Account ID is required.", nameof(accountId));
        var index = Find(competitorId);
        if (_participants[index].TradingAccountId.HasValue)
            throw new InvalidOperationException("Participant account already attached.");
        if (_participants.Any(p => p.TradingAccountId == accountId))
            throw new InvalidOperationException("Trading accounts must be distinct.");
        _participants[index] = _participants[index].WithAccount(accountId);
        LastChangedAtUtc = now;
    }

    public void MarkReady(Guid competitorId, DateTimeOffset now)
    {
        Require(ArenaMatchState.Waiting, now);
        var index = Find(competitorId);
        var participant = _participants[index];
        if (!participant.TradingAccountId.HasValue || participant.IsReady)
            throw new InvalidOperationException("Participant must have an account and not already be ready.");
        _participants[index] = participant.Ready();
        if (_participants.Count == 2 && _participants.All(p => p.IsReady))
            State = ArenaMatchState.Ready;
        LastChangedAtUtc = now;
    }

    public void BeginWarmup(DateTimeOffset now)
    {
        Require(ArenaMatchState.Ready, now);
        var end = now.Add(Rules.WarmupDuration);
        WarmupEndsAtUtc = end;
        State = ArenaMatchState.Warmup;
        LastChangedAtUtc = now;
    }

    public void BeginCountdown(DateTimeOffset now)
    {
        Require(ArenaMatchState.Warmup, now);
        if (now < WarmupEndsAtUtc!.Value) throw new InvalidOperationException("Warmup has not ended.");
        var end = now.Add(Rules.CountdownDuration);
        CountdownEndsAtUtc = end;
        State = ArenaMatchState.Countdown;
        LastChangedAtUtc = now;
    }

    public void Start(DateTimeOffset now)
    {
        Require(ArenaMatchState.Countdown, now);
        if (now < CountdownEndsAtUtc!.Value) throw new InvalidOperationException("Countdown has not ended.");
        var end = now.Add(Rules.TradingDuration);
        StartedAtUtc = now;
        TradingEndsAtUtc = end;
        State = ArenaMatchState.Running;
        LastChangedAtUtc = now;
    }

    // Necessary time predicate only. M05/M08/M07/session membership, durable
    // admission fencing and authorization are still mandatory before trading.
    public bool IsTradingWindowOpen(DateTimeOffset now)
    {
        RequireUtc(now);
        return State == ArenaMatchState.Running && now >= StartedAtUtc!.Value && now < TradingEndsAtUtc!.Value;
    }

    public void BeginFinalization(DateTimeOffset now)
    {
        Require(ArenaMatchState.Running, now);
        if (now < TradingEndsAtUtc!.Value) throw new InvalidOperationException("Trading has not ended.");
        FinalizingAtUtc = now;
        State = ArenaMatchState.Finalizing;
        LastChangedAtUtc = now;
    }

    // Only after durable forfeiture and authenticated native freeze. Original scope is immutable.
    internal void BeginForfeitFinalization(DateTimeOffset cutoff)
    {
        Require(ArenaMatchState.Running, cutoff);
        if (Mode != ArenaMode.PvP || cutoff <= StartedAtUtc!.Value || cutoff >= TradingEndsAtUtc!.Value)
            throw new InvalidOperationException("Invalid early finalization cutoff.");
        FinalizingAtUtc = LastChangedAtUtc = cutoff;
        State = ArenaMatchState.Finalizing;
    }

    // Only the trusted persistence/settlement boundary may complete a reconciled match.
    internal void Complete(DateTimeOffset now)
    {
        Require(ArenaMatchState.Finalizing, now);
        CompletedAtUtc = now;
        State = ArenaMatchState.Completed;
        LastChangedAtUtc = now;
    }

    // No running cancellation or disconnect policy yet.
    public void CancelBeforeStart(DateTimeOffset now)
    {
        CheckTime(now);
        if (State is not (ArenaMatchState.Waiting or ArenaMatchState.Ready or ArenaMatchState.Warmup or ArenaMatchState.Countdown))
            throw new InvalidOperationException("Only a pre-start match may be cancelled here.");
        CancelledAtUtc = now;
        State = ArenaMatchState.Cancelled;
        LastChangedAtUtc = now;
    }

    // Persistence-only: restore the exact last-change time after validated state replay.
    internal void RestoreLastChangedAtUtc(DateTimeOffset now)
    {
        CheckTime(now);
        LastChangedAtUtc = now;
    }

    private int Find(Guid competitorId)
    {
        var index = _participants.FindIndex(p => p.Competitor.Id == competitorId);
        if (index < 0) throw new InvalidOperationException("Competitor is not in this match.");
        return index;
    }

    private static void RequireUtc(DateTimeOffset now)
    {
        if (now.Offset != TimeSpan.Zero) throw new ArgumentException("UTC timestamp required.", nameof(now));
    }

    private void CheckTime(DateTimeOffset now)
    {
        RequireUtc(now);
        if (now < LastChangedAtUtc) throw new InvalidOperationException("Match time cannot move backwards.");
    }

    private void Require(ArenaMatchState state, DateTimeOffset now)
    {
        CheckTime(now);
        if (State != state) throw new InvalidOperationException($"Expected {state}; found {State}.");
    }
}
