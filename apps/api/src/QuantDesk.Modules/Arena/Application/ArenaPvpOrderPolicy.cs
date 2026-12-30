using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Application;

/// <summary>Necessary PvP membership and time policy; not exchange admission.</summary>
public static class ArenaPvpOrderPolicy
{
    public static Guid ResolveAccount(ArenaMatch match, Guid userId, Guid sessionId)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (userId == Guid.Empty || sessionId == Guid.Empty || sessionId != match.SessionId ||
            match.Mode != ArenaMode.PvP || match.Participants.Count != 2 ||
            match.Participants.Any(p => p.Competitor.Kind != ArenaCompetitorKind.Human || !p.IsReady || p.TradingAccountId is null))
            throw new InvalidOperationException("Funded human PvP session required.");
        var participant = match.Participants.SingleOrDefault(p => p.Competitor.Id == userId)
            ?? throw new InvalidOperationException("Caller is not an Arena participant.");
        return participant.TradingAccountId!.Value;
    }

    public static void RequireOpen(ArenaMatch match, DateTimeOffset now)
    {
        if (now.Offset != TimeSpan.Zero || now < match.LastChangedAtUtc || !match.IsTradingWindowOpen(now))
            throw new InvalidOperationException("Arena trading window is closed.");
    }
}
