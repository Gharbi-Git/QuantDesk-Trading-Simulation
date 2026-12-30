using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace QuantDesk.Api.Realtime;

// Only authenticated PLAYER users can connect.
[Authorize(Policy = "PlayerOnly")]
public sealed class PlayerHub : Hub
{
    public override Task OnConnectedAsync()
    {
        // Every connection must belong to a real QuantDesk user.
        var userId = Context.User?
            .FindFirst("quantdesk_user_id")?.Value;

        if (!Guid.TryParse(userId, out var id) || id == Guid.Empty)
        {
            Context.Abort();
            return Task.CompletedTask;
        }

        PlayerPresence.Connected(Context.ConnectionId, id);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        PlayerPresence.Disconnected(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    // Simple server round-trip to verify the connection.
    public string Ping() => "pong";
}

// Map SignalR's user identity to our INTERNAL QuantDesk user ID,
// not a username supplied by the browser.
public sealed class QuantDeskUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection)
    {
        return connection.User?
            .FindFirst("quantdesk_user_id")?.Value;
    }
}

// Other backend services will use this to send private notifications.
// No public endpoint allows clients to choose another player's ID.
public sealed class PlayerNotificationPublisher(
    IHubContext<PlayerHub> hub)
{
    public Task NotifyAsync(
        Guid playerId,
        string message,
        CancellationToken cancellationToken = default)
    {
        return hub.Clients
            .User(playerId.ToString("D"))
            .SendAsync(
                "PlayerNotification",
                message,
                cancellationToken);
    }
}

// Single local API instance; count distinct connections so closing one browser tab
// never marks another live tab offline. Not an Arena abandonment heartbeat.
internal static class PlayerPresence
{
    private static readonly ConcurrentDictionary<string,Guid> Connections = new();
    public static void Connected(string connection, Guid user) => Connections[connection] = user;
    public static void Disconnected(string connection) => Connections.TryRemove(connection,out _);
    public static bool IsOnline(Guid user) => Connections.Values.Contains(user);
}
