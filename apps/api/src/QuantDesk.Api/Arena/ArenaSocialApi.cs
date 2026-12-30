using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using QuantDesk.Api.Realtime;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;

namespace QuantDesk.Api.Arena;

// Mapped only by the shared Arena group: PlayerOnly, internal owner claim,
// antiforgery for POST, no-store and database readiness filters are inherited.
internal static class ArenaSocialApi
{
    private static Guid Owner(ClaimsPrincipal user) => Guid.Parse(user.FindFirst("quantdesk_user_id")!.Value);
    public static void Map(RouteGroupBuilder group, string cs)
    {
        ArenaMatchmakingService Service() => new(new ArenaMatchRepository(cs,true),TimeProvider.System,ArenaPrivateRules.Catalog());
        var social=group.MapGroup("/social");
        social.MapGet("/players",async Task<IResult> (string? nickname,ClaimsPrincipal user,CancellationToken ct) =>
        {
            try { return Results.Ok(await Service().SearchPlayersAsync(Owner(user),nickname?.Trim()??"",ct)); }
            catch(ArgumentException) { return Results.BadRequest(new { error="Enter 3–32 nickname characters (letters, digits, dot, underscore or hyphen)." }); }
        });
        social.MapGet("/inbox",async (ClaimsPrincipal user,CancellationToken ct) =>
        {
            var data=await Service().SocialInboxAsync(Owner(user),ct);
            return Results.Ok(new {
                serverNowUtc=TimeProvider.System.GetUtcNow(),
                contacts=data.Contacts.Select(c=>new {c.Id,c.UserId,c.Nickname,c.Incoming,c.State,
                    presence=c.State!="Accepted"?"Hidden":c.Busy?"Competing or queued":PlayerPresence.IsOnline(c.UserId)?"Available":"Offline"}),
                invitations=data.Invitations
            });
        });
        social.MapPost("/contacts",async Task<IResult> (SocialRequest body,ClaimsPrincipal user,IHubContext<PlayerHub> hub,ILoggerFactory logs,CancellationToken ct) =>
            await ChangeAsync(Owner(user),()=>Service().RequestContactAsync(Owner(user),body.RequestId,body.RecipientId,ct),hub,logs));
        social.MapPost("/contacts/{id:guid}/decision",async Task<IResult> (Guid id,SocialDecision body,ClaimsPrincipal user,IHubContext<PlayerHub> hub,ILoggerFactory logs,CancellationToken ct) =>
            await ChangeAsync(Owner(user),()=>Service().ChangeContactAsync(Owner(user),id,body.Action??"",ct),hub,logs));
        social.MapPost("/challenges",async Task<IResult> (SocialRequest body,ClaimsPrincipal user,IHubContext<PlayerHub> hub,ILoggerFactory logs,CancellationToken ct) =>
            await ChangeAsync(Owner(user),()=>Service().RequestChallengeAsync(Owner(user),body.RequestId,body.RecipientId,body.RulesVersion??"",ct),hub,logs));
        social.MapPost("/challenges/{id:guid}/decision",async Task<IResult> (Guid id,SocialDecision body,ClaimsPrincipal user,IHubContext<PlayerHub> hub,ILoggerFactory logs,CancellationToken ct) =>
            await ChangeAsync(Owner(user),()=>Service().ChangeChallengeAsync(Owner(user),id,body.Action??"",ct),hub,logs));
    }
    private static async Task<IResult> ChangeAsync(Guid owner,Func<Task<ArenaSocialChange>> change,IHubContext<PlayerHub> hub,ILoggerFactory logs)
    {
        ArenaSocialChange result;
        try {result=await change();}
        catch(KeyNotFoundException) {return Results.NotFound();}
        catch(ArgumentException) {return Results.BadRequest(new {error="Invalid social request."});}
        catch(InvalidOperationException) {return Results.Conflict(new {error="Request unavailable. The invitation, contact or competition state may have changed. Refresh and retry."});}
        // No client-supplied notification recipients. A successful committed change
        // determines the two users; the signal is just an invalidation, not state.
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await hub.Clients.Users(new[]{owner.ToString("D"),result.OtherId.ToString("D")}).SendAsync("ArenaChanged",cancellationToken:timeout.Token);
        }
        catch(Exception ex) {logs.CreateLogger("ArenaSocial").LogWarning("Social notification failed ({ErrorType}); polling will reconcile.",ex.GetType().Name);}
        return Results.Ok(new {result.State,result.MatchId});
    }
}
public sealed record SocialRequest(Guid RequestId,Guid RecipientId,string? RulesVersion);
public sealed record SocialDecision(string? Action);
