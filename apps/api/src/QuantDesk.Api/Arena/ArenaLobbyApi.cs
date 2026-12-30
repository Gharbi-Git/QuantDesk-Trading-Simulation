using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.SignalR;
using QuantDesk.Api.Realtime;
using Npgsql;
using QuantDesk.Exchange.Outcomes.Settlement;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;

namespace QuantDesk.Api.Arena;

// Development shared Arena plus isolated HTTP review path.
public static class ArenaLobbyApi
{
    public const string RulesVersion = ArenaPrivateRules.DefaultVersion;
    internal static ArenaRules Rules() => ArenaPrivateRules.Default();

    public static void Add(IServiceCollection services)
    {
        services.AddScoped<IArenaLobbyBackend>(sp =>
            new ArenaLobbyBackend(sp.GetRequiredService<IConfiguration>().GetConnectionString("QuantDesk")
                ?? throw new InvalidOperationException("Arena database configuration required."),
                SharedEnabled(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IHostEnvironment>())));
        services.AddScoped(sp => new ArenaRoomService(new ArenaMatchRepository(
            sp.GetRequiredService<IConfiguration>().GetConnectionString("QuantDesk")
                ?? throw new InvalidOperationException("Arena database configuration required."), allowSharedLobby:true)));
        services.AddSingleton<ArenaSharedRuntime>();
        services.AddHostedService<ArenaSharedRuntime>(sp => sp.GetRequiredService<ArenaSharedRuntime>());
        services.AddHttpContextAccessor();
        ArenaLiveTradingApi.Add(services);
    }

    private static bool SharedEnabled(IConfiguration cfg, IHostEnvironment env) =>
        env.IsDevelopment() && cfg.GetValue("ArenaShared:Enabled", true) &&
        cfg.GetConnectionString("QuantDesk") is string cs && ArenaSharedSchema.IsSharedDatabase(new NpgsqlConnectionStringBuilder(cs));

    public static async Task MapAsync(WebApplication app)
    {
        var shared = SharedEnabled(app.Configuration, app.Environment);
        if (!shared && !app.Configuration.GetValue<bool>("ArenaLocal:Enabled")) return;
        if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Arena review requires Development.");
        var cs = app.Configuration.GetConnectionString("QuantDesk")
            ?? throw new InvalidOperationException("Arena database configuration required.");
        _ = new ArenaMatchRepository(cs, shared);
        if (!shared && (app.Configuration.GetValue<bool>("ExchangeDevelopment:Enabled") || app.Configuration.GetValue<bool>("ExchangeOperational:Enabled")))
            throw new InvalidOperationException("Arena local review requires competing exchange workers disabled.");

        // Shared mode deliberately cannot inherit the isolated trading/funding flags.
        var readinessEnabled = !shared && app.Configuration.GetValue<bool>("ArenaLocal:ReadinessEnabled");
        var tradingEnabled = !shared && app.Configuration.GetValue<bool>("ArenaLocal:TradingEnabled");
        var runtime = app.Services.GetRequiredService<ArenaSharedRuntime>();
        var schemaReady = true;
        if (shared)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await ArenaSharedSchema.EnsureAsync(cs, timeout.Token);
                app.Logger.LogInformation("Shared Arena schema v1 ready; lobby and room extension enabled.");
                using var nativeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await runtime.ConfigureAsync(cs, app.Configuration, nativeTimeout.Token);
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or TimeoutException or OperationCanceledException)
            {
                schemaReady = false;
                // No connection strings, credentials or database exception detail in logs.
                app.Logger.LogError("Shared Arena schema initialization failed ({ErrorType}); Arena returns 503 until restart after repair.", ex.GetType().Name);
            }
        }
        var group = app.MapGroup("/api/arena").RequireAuthorization("PlayerOnly");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (Owner(http.User) is null) return Results.Unauthorized();
            if (HttpMethods.IsPost(http.Request.Method) &&
                !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
                return Results.BadRequest(new { error = "Invalid or missing CSRF token." });
            if (!schemaReady) return Unavailable();
            try { return await next(context); }
            catch (PostgresException ex) when (ex.SqlState is "42P01" or "3F000")
            { return Unavailable(); }
            catch (NpgsqlException ex) when (ex.IsTransient)
            { return Unavailable(); }
        });

        if (tradingEnabled || (shared && runtime.Enabled)) ArenaLiveTradingApi.Map(group, app.Configuration, shared);

        group.MapGet("/rules", () =>
        {
            var r = Rules();
            return Results.Ok(new { mode = "PvP", rulesVersion = r.Version, startingCash = r.StartingCash,
                currency = r.Currency, warmupSeconds = r.WarmupDuration.TotalSeconds,
                countdownSeconds = r.CountdownDuration.TotalSeconds, tradingSeconds = r.TradingDuration.TotalSeconds,
                funding = "IndependentVirtualCapital", readinessEnabled, tradingEnabled = tradingEnabled || (shared && runtime.Enabled), canLeaveUnfundedMatch = shared, roomEnabled = shared, privateRoomsEnabled = shared, rematchEnabled = shared, opponentProfilesEnabled = shared, maxActiveMatches = shared ? ArenaSharedRuntime.MaxActiveMatches : 1,
                privatePresets = ArenaPrivateRules.Catalog().Where(_ => shared).Select(p => new { rulesVersion = p.Version, startingCash = p.StartingCash, tradingSeconds = (int)p.TradingDuration.TotalSeconds }).ToArray(),
                searchTimeoutSeconds = (int)ArenaMatchmakingService.SearchWindow.TotalSeconds, roomTimeoutSeconds = (int)ArenaPvpReadinessPolicy.ConfirmationWindow.TotalSeconds });
        });
        group.MapPost("/queue", async Task<IResult> (ArenaQueueRequest request, ClaimsPrincipal user, IArenaLobbyBackend backend, IHubContext<PlayerHub> hub, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (request.RequestId == Guid.Empty || request.RulesVersion != RulesVersion) return BadRequest();
            try
            {
                var ticket = await backend.EnqueueAsync(Owner(user)!.Value, request.RequestId, ct);
                if (shared && ticket.MatchId is Guid paired) await NotifyRoomAsync(backend, hub, logs, paired);
                return Results.Ok(Ticket(ticket));
            }
            catch (InvalidOperationException) { return Conflict(); }
        });
        group.MapGet("/queue/{requestId:guid}", async Task<IResult> (Guid requestId, ClaimsPrincipal user, IArenaLobbyBackend backend, CancellationToken ct) =>
        {
            if (requestId == Guid.Empty) return Results.NotFound();
            var ticket = await backend.ReadTicketAsync(Owner(user)!.Value, requestId, ct);
            return ticket is null ? Results.NotFound() : Results.Ok(Ticket(ticket));
        });
        group.MapPost("/queue/{requestId:guid}/cancel", async Task<IResult> (Guid requestId, ClaimsPrincipal user, IArenaLobbyBackend backend, IHubContext<PlayerHub> hub, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (requestId == Guid.Empty) return Results.NotFound();
            try
            {
                var ticket = await backend.CancelAsync(Owner(user)!.Value, requestId, ct);
                if (shared && ticket.MatchId is Guid match) await NotifyRoomAsync(backend, hub, logs, match);
                return Results.Ok(Ticket(ticket));
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException) { return Conflict(); }
        });
        group.MapGet("/matches/{matchId:guid}", async Task<IResult> (Guid matchId, bool? contact, ClaimsPrincipal user, IArenaLobbyBackend backend, CancellationToken ct) =>
        {
            if (matchId == Guid.Empty) return Results.NotFound();
            var owner = Owner(user)!.Value;
            var snapshot = await backend.ReadMatchAsync(matchId, ct);
            if (snapshot is null || snapshot.Match.Mode != ArenaMode.PvP) return Results.NotFound();
            var m = snapshot.Match;
            var mine = m.Participants.SingleOrDefault(p => p.Competitor.Kind == ArenaCompetitorKind.Human && p.Competitor.Id == owner);
            if (mine is null) return Results.NotFound();
            var now = TimeProvider.System.GetUtcNow();
            var opponentContact = shared && contact != false && m.State is (ArenaMatchState.Waiting or ArenaMatchState.Warmup or ArenaMatchState.Countdown or ArenaMatchState.Running)
                ? runtime.ObserveLobby(m.Id, mine.Slot, now) : null;
            var forfeit = shared && m.State is (ArenaMatchState.Running or ArenaMatchState.Finalizing or ArenaMatchState.Completed) ? await new ArenaForfeitStore(cs,TimeProvider.System).ReadAsync(m.Id,ct) : null;
            return Results.Ok(new { matchId = m.Id, mode = m.Mode.ToString(), state = m.State.ToString(),
                forfeiture = forfeit is null ? null : new { forfeit.Reason, youForfeited = forfeit.ForfeiterId==owner, decidedAtUtc = Utc(forfeit.DecidedTicks) },
                version = snapshot.Version.ToString(CultureInfo.InvariantCulture), rulesVersion = m.Rules.Version,
                startingCash = m.Rules.StartingCash, currency = m.Rules.Currency, tradingSeconds = (int)m.Rules.TradingDuration.TotalSeconds,
                serverNowUtc = now, opponentLastContactUtc = opponentContact?.LastContactUtc, opponentContact, m.CreatedAtUtc, m.WarmupEndsAtUtc, m.CountdownEndsAtUtc, m.StartedAtUtc, m.TradingEndsAtUtc, m.CompletedAtUtc,
                yourSlot = mine.Slot, yourAccountId = mine.TradingAccountId,
                participants = m.Participants.Select(p => new { p.Slot, p.IsReady, isYou = p.Slot == mine.Slot }) });
        });
        if (shared)
        {
            ArenaSocialApi.Map(group, cs);
            ArenaMatchmakingService Queue() => new(new ArenaMatchRepository(cs,true),TimeProvider.System,ArenaPrivateRules.Catalog());
            ArenaOpponentProfileStore Profiles() => new(new ArenaMatchRepository(cs,true));
            group.MapGet("/matches/{matchId:guid}/rematch", async Task<IResult> (Guid matchId,ClaimsPrincipal user,CancellationToken ct) =>
            {
                try { return Results.Ok(Rematch(await Queue().RematchAsync(matchId,Owner(user)!.Value,null,ct))); }
                catch(KeyNotFoundException) { return Results.NotFound(); }
                catch(InvalidOperationException) { return Conflict(); }
            });
            group.MapPost("/matches/{matchId:guid}/rematch", async Task<IResult> (Guid matchId,ArenaRematchRequest request,ClaimsPrincipal user,IArenaLobbyBackend backend,IHubContext<PlayerHub> hub,ILoggerFactory logs,CancellationToken ct) =>
            {
                if(request.Accept is not bool accept)return BadRequest();
                try
                {
                    var result=await Queue().RematchAsync(matchId,Owner(user)!.Value,accept,ct);
                    await NotifyRoomAsync(backend,hub,logs,matchId);
                    if(result.NextMatchId is Guid next)await NotifyRoomAsync(backend,hub,logs,next);
                    return Results.Ok(Rematch(result));
                }
                catch(KeyNotFoundException) { return Results.NotFound(); }
                catch(ArgumentException) { return BadRequest(); }
                catch(InvalidOperationException) { return Results.Conflict(new { error="Rematch unavailable. A player may already be queued or in another competition." }); }
            });
            group.MapGet("/profile-visibility", async Task<IResult> (ClaimsPrincipal user,CancellationToken ct) => Results.Ok(await Profiles().VisibilityAsync(Owner(user)!.Value,null,ct)));
            group.MapPost("/profile-visibility", async Task<IResult> (ArenaVisibilityRequest request,ClaimsPrincipal user,CancellationToken ct) =>
            {
                if(request.ShareAvatar is not bool avatar || request.ShareCareer is not bool career)return BadRequest();
                return Results.Ok(await Profiles().VisibilityAsync(Owner(user)!.Value,new(avatar,career),ct));
            });
            group.MapGet("/matches/{matchId:guid}/opponent", async Task<IResult> (Guid matchId,ClaimsPrincipal user,CancellationToken ct) =>
            {
                var result=await Profiles().ReadAsync(matchId,Owner(user)!.Value,ct);
                return result is null?Results.NotFound():Results.Ok(result);
            });
            group.MapGet("/matches/{matchId:guid}/opponent/avatar", async Task<IResult> (Guid matchId,ClaimsPrincipal user,HttpContext http,CancellationToken ct) =>
            {
                var png=await Profiles().AvatarAsync(matchId,Owner(user)!.Value,ct);
                if(png is null)return Results.NotFound();
                http.Response.Headers.CacheControl="private, no-store";
                http.Response.Headers["X-Content-Type-Options"]="nosniff";
                http.Response.Headers["Content-Security-Policy"]="default-src 'none'; sandbox";
                return Results.File(png,"image/png");
            });
            group.MapPost("/matches/{matchId:guid}/surrender", async Task<IResult> (Guid matchId, ClaimsPrincipal user, CancellationToken ct) =>
            {
                try
                {
                    var owner=Owner(user)!.Value;
                    var result=await new ArenaForfeitStore(cs,TimeProvider.System).SurrenderAsync(matchId,owner,ct);
                    return Results.Ok(new { result.Reason, youForfeited=result.ForfeiterId==owner, decidedAtUtc=Utc(result.DecidedTicks) });
                }
                catch(KeyNotFoundException) { return Results.NotFound(); }
                catch(InvalidOperationException) { return Conflict(); }
                catch(PostgresException ex) when(ex.SqlState=="55P03") { return Results.Conflict(new {error="Market busy. Retry surrender for the same match."}); }
            });
            group.MapPost("/private-rooms", async Task<IResult> (ArenaPrivateRoomRequest request, ClaimsPrincipal user, IArenaLobbyBackend backend, IHubContext<PlayerHub> hub, ILoggerFactory logs, CancellationToken ct) =>
            {
                if (request.RequestId == Guid.Empty || !ArenaPrivateRules.Contains(request.RulesVersion) || request.Code == Guid.Empty || request.Code == request.RequestId) return BadRequest();
                try
                {
                    var queue = new ArenaMatchmakingService(new ArenaMatchRepository(cs,true),TimeProvider.System,ArenaPrivateRules.Catalog());
                    var owner=Owner(user)!.Value;
                    var ticket=request.Code is Guid code ? await queue.JoinPrivateAsync(request.RequestId,owner,request.RulesVersion,code,ct)
                        : await queue.CreatePrivateAsync(request.RequestId,owner,request.RulesVersion,ct);
                    if(ticket.MatchId is Guid match) await NotifyRoomAsync(backend,hub,logs,match);
                    return Results.Ok(Ticket(ticket));
                }
                catch(KeyNotFoundException) { return Results.NotFound(new { error="Private room unavailable or expired.", code="private_room_unavailable" }); }
                catch(InvalidOperationException) { return Conflict(); }
            });
            group.MapGet("/queue/active", async Task<IResult> (ClaimsPrincipal user, ArenaRoomService room, CancellationToken ct) =>
            {
                var ticket = await room.ActiveTicketAsync(Owner(user)!.Value, ct);
                return ticket is null ? Results.NoContent() : Results.Ok(Ticket(ticket));
            });
            group.MapGet("/matches/{matchId:guid}/room", async Task<IResult> (Guid matchId, ClaimsPrincipal user, ArenaRoomService room, CancellationToken ct) =>
            {
                var view = await room.ReadAsync(matchId, Owner(user)!.Value, ct);
                return view is null ? Results.NotFound() : Results.Ok(Room(view, runtime.Enabled));
            });
            group.MapPost("/matches/{matchId:guid}/start", async Task<IResult> (Guid matchId, ArenaStartRequest request,
                ClaimsPrincipal user, IArenaLobbyBackend backend, IHubContext<PlayerHub> hub, ILoggerFactory logs, CancellationToken ct) =>
            {
                if (!runtime.Enabled) return Unavailable();
                if (!long.TryParse(request.MatchVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
                    !long.TryParse(request.FirstVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
                    !long.TryParse(request.SecondVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var second)) return BadRequest();
                try
                {
                    var started = await runtime.StartAsync(matchId, Owner(user)!.Value, version, first, second, ct);
                    await NotifyRoomAsync(backend, hub, logs, matchId);
                    return Results.Ok(new { matchId, state = started.Snapshot.Match.State.ToString() });
                }
                catch (KeyNotFoundException) { return Results.NotFound(); }
                catch (ArenaCapacityException) { return Results.Conflict(new { error = "All trading slots are occupied. Stay ready and try again shortly.", code = "capacity" }); }
                catch (ArgumentException) { return BadRequest(); }
                catch (InvalidOperationException) { return Conflict(); }
                catch (IOException) { return Unavailable(); }
            });
            group.MapPost("/matches/{matchId:guid}/room/ready", async Task<IResult> (Guid matchId, ArenaRoomReadyRequest request,
                ClaimsPrincipal user, ArenaRoomService room, IArenaLobbyBackend backend, IHubContext<PlayerHub> hub, ILoggerFactory logs, CancellationToken ct) =>
            {
                if (request.Ready is not bool desired || !long.TryParse(request.ExpectedVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 0)
                    return BadRequest();
                try
                {
                    var view = await room.SetAsync(matchId, Owner(user)!.Value, desired, version, ct);
                    if (view is null) return Results.NotFound();
                    await NotifyRoomAsync(backend, hub, logs, matchId);
                    return Results.Ok(Room(view, runtime.Enabled));
                }
                catch (InvalidOperationException) { return Conflict(); }
            });
        }
        if (readinessEnabled)
        {
            group.MapGet("/matches/{matchId:guid}/readiness", async Task<IResult> (Guid matchId, ClaimsPrincipal user, IArenaLobbyBackend backend, CancellationToken ct) =>
            {
                var owner = Owner(user)!.Value;
                try
                {
                    var ready = await backend.ReadReadinessAsync(owner, matchId, ct);
                    return ready is null ? Results.NotFound() : Results.Ok(Readiness(ready, owner));
                }
                catch (InvalidOperationException) { return Conflict(); }
            });
            group.MapPost("/matches/{matchId:guid}/ready", async Task<IResult> (Guid matchId, ArenaReadyRequest request, ClaimsPrincipal user, IArenaLobbyBackend backend, CancellationToken ct) =>
            {
                if (!long.TryParse(request.ExpectedVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 0)
                    return BadRequest();
                var owner = Owner(user)!.Value;
                try
                {
                    // Authorization before any funding; ConfirmAsync checks ownership again under lock.
                    if (await backend.ReadReadinessAsync(owner, matchId, ct) is null) return Results.NotFound();
                    return Results.Ok(Readiness(await backend.ConfirmReadinessAsync(owner, matchId, version, ct), owner));
                }
                catch (KeyNotFoundException) { return Results.NotFound(); }
                catch (InvalidOperationException) { return Conflict(); }
            });
        }
        group.MapGet("/matches/{matchId:guid}/result", async Task<IResult> (Guid matchId, ClaimsPrincipal user, IArenaLobbyBackend backend, CancellationToken ct) =>
        {
            if (matchId == Guid.Empty) return Results.NotFound();
            var owner = Owner(user)!.Value;
            var completed = await backend.ResultAsync(owner, matchId, ct);
            if (completed is null) return Results.NotFound();
            var f = completed.Final;
            var mine = f.First.CompetitorId == owner ? f.First : f.Second;
            if (mine.CompetitorId != owner) return Results.NotFound();
            var other = f.First.CompetitorId == owner ? f.Second : f.First;
            var risk = completed.Risk.Players.Single(p => p.CompetitorId == owner);
            return Results.Ok(new { matchId = f.MatchId, completedAtUtc = Utc(completed.CompletedTicks), f.InstrumentId,
                outcome = Outcome(completed.CompetitiveWinner, owner), finalMark = mine.MarkPrice,
                forfeiture = completed.Forfeit is null ? null : new { completed.Forfeit.Reason, youForfeited=completed.Forfeit.ForfeiterId==owner, decidedAtUtc=Utc(completed.Forfeit.DecidedTicks) },
                score = new { mine.StartingCash, mine.Cash, mine.Shares, mine.CostBasis, mine.RealizedPnl, mine.MarketValue,
                    mine.UnrealizedPnl, mine.FinalEquity, mine.TotalPnl, mine.ReturnFraction },
                opponent = new { other.FinalEquity, other.ReturnFraction }, metrics = risk.Metrics,
                intervalSeconds = completed.Risk.IntervalSeconds,
                equity = risk.Points.Select(p => new { atUtc = Utc(p.UtcTicks), markPrice = p.MarkUnits / 10000m, p.Cash, p.Shares, p.Equity }) });
        });
        if (shared)
            group.MapGet("/matches/{matchId:guid}/activity", async Task<IResult> (Guid matchId, ClaimsPrincipal user, CancellationToken ct) =>
            {
                try
                {
                    var activity = await new ArenaActivityReader(cs).ReadAsync(Owner(user)!.Value, matchId, ct);
                    return activity is null ? Results.NotFound() : Results.Ok(activity);
                }
                catch (InvalidDataException) { return Unavailable(); }
            });
        group.MapGet("/history", async Task<IResult> (int? limit, string? afterTicks, Guid? afterMatchId,
            ClaimsPrincipal user, IArenaLobbyBackend backend, CancellationToken ct) =>
        {
            var size = limit ?? 20;
            if (size is < 1 or > 50 || (afterTicks is null) != (afterMatchId is null)) return BadRequest();
            ArenaHistoryCursor? cursor = null;
            if (afterTicks is not null)
            {
                if (!long.TryParse(afterTicks, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
                    ticks < 0 || ticks > DateTimeOffset.MaxValue.UtcTicks || afterMatchId == Guid.Empty) return BadRequest();
                cursor = new(ticks, afterMatchId!.Value);
            }
            var owner = Owner(user)!.Value;
            var page = await backend.HistoryAsync(owner, size, cursor, ct);
            return Results.Ok(new { entries = page.Entries.Select(e => new { e.MatchId, completedAtUtc = Utc(e.CompletedTicks),
                outcome = Outcome(e.WinnerId, owner), e.ForfeitureReason, e.FinalEquity, e.ReturnFraction, metrics = e.Risk }),
                next = page.Next is null ? null : new { afterTicks = page.Next.CompletedTicks.ToString(CultureInfo.InvariantCulture), afterMatchId = page.Next.MatchId } });
        });
    }

    private static object Room(ArenaRoomView room, bool enabled) => new { room.MatchId,
        version = room.Version.ToString(CultureInfo.InvariantCulture), room.Participants,
        matchVersion = room.MatchVersion.ToString(CultureInfo.InvariantCulture),
        firstVersion = room.FirstVersion.ToString(CultureInfo.InvariantCulture),
        secondVersion = room.SecondVersion.ToString(CultureInfo.InvariantCulture),
        startEnabled = enabled };

    // Invalidation only; private per-user delivery after commit. Polling repairs missed notifications.
    private static async Task NotifyRoomAsync(IArenaLobbyBackend backend, IHubContext<PlayerHub> hub, ILoggerFactory logs, Guid matchId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var snapshot = await backend.ReadMatchAsync(matchId, timeout.Token);
            if (snapshot is null) return;
            var ids = snapshot.Match.Participants.Where(p => p.Competitor.Kind == ArenaCompetitorKind.Human)
                .Select(p => p.Competitor.Id.ToString("D")).ToArray();
            await hub.Clients.Users(ids).SendAsync("ArenaChanged", cancellationToken: timeout.Token);
        }
        catch (Exception ex)
        {
            logs.CreateLogger("ArenaRoom").LogWarning("Arena notification failed ({ErrorType}); polling will reconcile.", ex.GetType().Name);
        }
    }

    private static object Readiness(ArenaReadinessSnapshot ready, Guid owner)
    {
        var match = ready.Snapshot.Match;
        return new { matchId = match.Id, state = match.State.ToString(),
            version = ready.Snapshot.Version.ToString(CultureInfo.InvariantCulture),
            confirmationDeadlineUtc = match.CreatedAtUtc + ArenaPvpReadinessPolicy.ConfirmationWindow,
            yourConfirmed = ready.ConfirmedUserIds.Contains(owner),
            participants = match.Participants.Select(p => new { p.Slot, isYou = p.Competitor.Id == owner,
                confirmed = ready.ConfirmedUserIds.Contains(p.Competitor.Id), p.IsReady }),
            match.WarmupEndsAtUtc, tradingEnabled = false };
    }
    private static Guid? Owner(ClaimsPrincipal user) => Guid.TryParse(user.FindFirst("quantdesk_user_id")?.Value, out var id) && id != Guid.Empty ? id : null;
    private static object Rematch(ArenaRematchView r) => new { r.State,r.YourAccepted,r.OpponentAccepted,r.ExpiresAtUtc,r.NextMatchId,nextTicket=r.NextTicket is ArenaQueueTicket ticket?Ticket(ticket):null };
    private static object Ticket(ArenaQueueTicket t) => new { t.RequestId, t.RulesVersion, state = t.State.ToString(), t.MatchId, t.EnqueuedAtUtc, t.PrivateRoomCode };
    private static DateTimeOffset Utc(long ticks) => new(ticks, TimeSpan.Zero);
    private static string Outcome(Guid? winner, Guid owner) => winner is null ? "Draw" : winner == owner ? "Win" : "Loss";
    private static IResult BadRequest() => Results.BadRequest(new { error = "Invalid Arena request." });
    private static IResult Conflict() => Results.Conflict(new { error = "Arena request conflicts with current state. Reload before retrying." });
    private static IResult Unavailable() => Results.Json(new { error = "Arena local database unavailable." }, statusCode: 503);
}

public sealed record ArenaPrivateRoomRequest(Guid RequestId, string RulesVersion, Guid? Code);
public sealed record ArenaStartRequest(string? MatchVersion, string? FirstVersion, string? SecondVersion);
public sealed record ArenaReadyRequest(string ExpectedVersion);
public sealed record ArenaRoomReadyRequest(bool? Ready, string? ExpectedVersion);

public sealed record ArenaQueueRequest(Guid RequestId, string RulesVersion);

// Explicit boundary for HTTP contract tests. Production composition is always the local repository.
public interface IArenaLobbyBackend
{
    Task<ArenaQueueTicket> EnqueueAsync(Guid owner, Guid request, CancellationToken ct);
    Task<ArenaQueueTicket?> ReadTicketAsync(Guid owner, Guid request, CancellationToken ct);
    Task<ArenaQueueTicket> CancelAsync(Guid owner, Guid request, CancellationToken ct);
    Task<ArenaReadinessSnapshot?> ReadReadinessAsync(Guid owner, Guid match, CancellationToken ct);
    Task<ArenaReadinessSnapshot> ConfirmReadinessAsync(Guid owner, Guid match, long version, CancellationToken ct);
    Task<ArenaMatchSnapshot?> ReadMatchAsync(Guid match, CancellationToken ct);
    Task<ArenaCompletedResult?> ResultAsync(Guid owner, Guid match, CancellationToken ct);
    Task<ArenaHistoryPage> HistoryAsync(Guid owner, int limit, ArenaHistoryCursor? cursor, CancellationToken ct);
}

internal sealed class ArenaLobbyBackend : IArenaLobbyBackend
{
    private readonly ArenaMatchRepository repo;
    private readonly ArenaMatchmakingService queue;
    private readonly ArenaCompletedHistory history;
    private readonly ArenaPvpActivationService activation;
    private readonly bool shared;
    public ArenaLobbyBackend(string cs, bool shared = false)
    {
        this.shared = shared;
        repo = new(cs, shared);
        queue = new(repo, TimeProvider.System, shared ? ArenaPrivateRules.Catalog() : new[] { ArenaLobbyApi.Rules() });
        history = new(cs, shared);
        activation = new(repo, TimeProvider.System, new("arena-maker-local-v1", "AAPL", 100_000m, 500, 100m));
    }
    public async Task<ArenaQueueTicket> EnqueueAsync(Guid owner, Guid request, CancellationToken ct)
    {
        var ticket = await queue.EnqueueAsync(request, owner, ArenaLobbyApi.RulesVersion, ct);
        if (ticket.State != ArenaQueueState.Waiting) return ticket;
        // Pair at most one FIFO pair. Never return another pair's match ID.
        await queue.TryPairAsync(ArenaLobbyApi.RulesVersion, ct);
        return await queue.ReadAsync(request, owner, ct) ?? throw new InvalidOperationException("Queue ticket disappeared.");
    }
    public Task<ArenaQueueTicket?> ReadTicketAsync(Guid owner, Guid request, CancellationToken ct) => queue.ReadAsync(request, owner, ct);
    public Task<ArenaQueueTicket> CancelAsync(Guid owner, Guid request, CancellationToken ct) => queue.CancelAsync(request, owner, ct, allowUnfundedMatchCancellation: shared);
    public Task<ArenaReadinessSnapshot?> ReadReadinessAsync(Guid owner, Guid match, CancellationToken ct) => activation.ReadAsync(match, owner, ct);
    public Task<ArenaReadinessSnapshot> ConfirmReadinessAsync(Guid owner, Guid match, long version, CancellationToken ct) => activation.ConfirmAsync(match, owner, version, ct);
    public Task<ArenaMatchSnapshot?> ReadMatchAsync(Guid match, CancellationToken ct) => repo.ReadAsync(match, ct);
    public Task<ArenaCompletedResult?> ResultAsync(Guid owner, Guid match, CancellationToken ct) => history.GetAsync(owner, match, ct);
    public Task<ArenaHistoryPage> HistoryAsync(Guid owner, int limit, ArenaHistoryCursor? cursor, CancellationToken ct) => history.ListAsync(owner, limit, cursor, ct);
}

public sealed record ArenaRematchRequest(bool? Accept);
public sealed record ArenaVisibilityRequest(bool? ShareAvatar,bool? ShareCareer);
