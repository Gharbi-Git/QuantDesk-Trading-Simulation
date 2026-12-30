using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Application;

/// <summary>Local review policy only; the production readiness timeout is not approved.</summary>
public static class ArenaPvpReadinessPolicy
{
    public static readonly TimeSpan ConfirmationWindow = TimeSpan.FromMinutes(5);

    public static bool IsExpired(ArenaMatch match, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (now.Offset != TimeSpan.Zero || now < match.LastChangedAtUtc)
            throw new InvalidOperationException("A non-regressing UTC clock is required.");
        return match.State == ArenaMatchState.Waiting && now - match.CreatedAtUtc >= ConfirmationWindow;
    }
}
