using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantDesk.Api.Arena;
using QuantDesk.Exchange.Outcomes.Settlement;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

// HTTP boundary tests with the existing fake authentication scheme and an in-memory backend.
// The real queue, persistence and completed history are covered by PostgreSQL smoke tests.
public sealed class ArenaLobbyHttpTests
{
    private static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static WebApplicationFactory<Program> Enabled(AuthorizationTestFactory factory, FakeBackend backend, bool readiness = false) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["ArenaLocal:Enabled"] = "true",
                ["ArenaLocal:ReadinessEnabled"] = readiness.ToString(),
                ["ExchangeDevelopment:Enabled"] = "false",
                ["ExchangeOperational:Enabled"] = "false",
                ["ConnectionStrings:QuantDesk"] = "Host=127.0.0.1;Database=quantdesk_test;Username=test;Password=test"
            }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IArenaLobbyBackend>();
                services.AddSingleton<IArenaLobbyBackend>(backend);
            });
        });

    [Fact]
    public async Task Disabled_by_default()
    {
        using var factory = new AuthorizationTestFactory();
        // Exercise the base factory itself: no per-test override that could hide a startup regression.
        using var client = factory.CreateClient();
        var config = factory.Services.GetRequiredService<IConfiguration>();
        Assert.Equal("false", config["ArenaShared:Enabled"]);
        Assert.Equal("false", config["ArenaLocal:Enabled"]);
        Assert.Equal("false", config["ArenaLocal:ReadinessEnabled"]);
        Assert.Equal("false", config["ArenaLocal:TradingEnabled"]);
        using var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER");
        using var rules = await client.GetAsync("/api/arena/rules");
        Assert.Equal(HttpStatusCode.NotFound, rules.StatusCode);
    }

    [Theory]
    [InlineData(null, 401)]
    [InlineData("ADMIN", 403)]
    [InlineData("SUPERUSER", 403)]
    [InlineData("PLAYER", 200)]
    public async Task Rules_require_player_session(string? role, int status)
    {
        using var factory = new AuthorizationTestFactory();
        using var enabled = Enabled(factory, new());
        using var client = enabled.CreateClient();
        if (role is not null) client.DefaultRequestHeaders.Add("X-Test-Role", role);
        using var response = await client.GetAsync("/api/arena/rules");
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        if (status == 200)
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("tradingEnabled").GetBoolean());
            Assert.Equal(10_000m, json.RootElement.GetProperty("startingCash").GetDecimal());
        }
    }

    [Fact]
    public async Task Queue_requires_csrf_and_ignores_body_owner_and_capital()
    {
        var backend = new FakeBackend();
        using var factory = new AuthorizationTestFactory();
        using var enabled = Enabled(factory, backend);
        using var client = enabled.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER");
        var id = Guid.NewGuid();
        var body = new { requestId = id, rulesVersion = ArenaLobbyApi.RulesVersion, userId = Other, startingCash = 1m };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/arena/queue", body)).StatusCode);
        Assert.Equal(0, backend.Writes);
        using var tokens = JsonDocument.Parse(await client.GetStringAsync("/api/auth/csrf"));
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", tokens.RootElement.GetProperty("csrfToken").GetString()!);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/arena/queue", new { requestId = id, rulesVersion = "unknown" })).StatusCode);
        Assert.Equal(0, backend.Writes);
        using var response = await client.PostAsJsonAsync("/api/arena/queue", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Owner, backend.LastOwner);
        Assert.Equal(1, backend.Writes);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(id, json.RootElement.GetProperty("requestId").GetGuid());
        Assert.False(json.RootElement.TryGetProperty("userId", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/arena/queue/{Guid.NewGuid()}" )).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/arena/queue/{Guid.NewGuid()}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/arena/queue/{id}/cancel", null)).StatusCode);
    }

    [Fact]
    public async Task Match_projection_is_participant_only_and_hides_opponent_account()
    {
        var backend = new FakeBackend();
        var match = new ArenaMatch(Guid.NewGuid(), Guid.NewGuid(), ArenaMode.PvP,
            new ArenaRules(ArenaLobbyApi.RulesVersion, 10000, TimeSpan.Zero, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)), Now);
        match.Join(ArenaCompetitor.Human(Other), Now);
        backend.Match = new(match, 1);
        using var factory = new AuthorizationTestFactory();
        using var enabled = Enabled(factory, backend);
        using var client = enabled.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER");
        var url = $"/api/arena/matches/{match.Id}";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        match.Join(ArenaCompetitor.Human(Owner), Now);
        var otherAccount = Guid.NewGuid();
        match.AttachTradingAccount(Other, otherAccount, Now);
        var mine = Guid.NewGuid();
        match.AttachTradingAccount(Owner, mine, Now);
        var text = await client.GetStringAsync(url);
        Assert.DoesNotContain(otherAccount.ToString(), text);
        Assert.DoesNotContain(Other.ToString(), text);
        Assert.DoesNotContain(match.SessionId.ToString(), text);
        using var json = JsonDocument.Parse(text);
        Assert.Equal(mine, json.RootElement.GetProperty("yourAccountId").GetGuid());
        Assert.Equal("1", json.RootElement.GetProperty("version").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url+"/result")).StatusCode);
        Assert.Equal(Owner, backend.LastOwner);
    }

    [Fact]
    public async Task History_cursor_is_bounded_and_keeps_exact_ticks()
    {
        var backend = new FakeBackend();
        using var factory = new AuthorizationTestFactory();
        using var enabled = Enabled(factory, backend);
        using var client = enabled.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/arena/history?limit=51")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/arena/history?afterTicks=42")).StatusCode);
        var ticks = Now.UtcTicks + 1;
        var id = Guid.NewGuid();
        using var response = await client.GetAsync($"/api/arena/history?limit=2&afterTicks={ticks}&afterMatchId={id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Owner, backend.LastOwner);
        Assert.Equal(new ArenaHistoryCursor(ticks, id), backend.Cursor);
        Assert.Equal(2, backend.Limit);
    }

    [Fact]
    public async Task Readiness_is_separately_disabled_by_default()
    {
        using var factory = new AuthorizationTestFactory();
        using var enabled = Enabled(factory, new());
        using var client = enabled.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/arena/matches/{Guid.NewGuid()}/readiness")).StatusCode);
    }

    [Fact]
    public async Task Readiness_requires_membership_csrf_and_exact_version()
    {
        var backend = new FakeBackend();
        var match = new ArenaMatch(Guid.NewGuid(), Guid.NewGuid(), ArenaMode.PvP,
            new ArenaRules(ArenaLobbyApi.RulesVersion, 10000, TimeSpan.Zero, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)), Now);
        match.Join(ArenaCompetitor.Human(Other), Now);
        backend.Match = new(match, 1);
        using var factory = new AuthorizationTestFactory();
        using var enabled = Enabled(factory, backend, true);
        using var client = enabled.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER");
        var url = $"/api/arena/matches/{match.Id}";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url+"/readiness")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url+"/ready", new { expectedVersion = "1" })).StatusCode);
        using var tokens = JsonDocument.Parse(await client.GetStringAsync("/api/auth/csrf"));
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", tokens.RootElement.GetProperty("csrfToken").GetString()!);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(url+"/ready", new { expectedVersion = "1" })).StatusCode);
        match.Join(ArenaCompetitor.Human(Owner), Now);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url+"/ready", new { expectedVersion = "-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url+"/ready", new { expectedVersion = "0" })).StatusCode);
        Assert.Equal(0, backend.Writes);
        using var response = await client.PostAsJsonAsync(url+"/ready", new { expectedVersion = "1", userId = Other });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Owner, backend.LastOwner);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("yourConfirmed").GetBoolean());
        Assert.False(json.RootElement.GetProperty("tradingEnabled").GetBoolean());
        Assert.Equal("2", json.RootElement.GetProperty("version").GetString());
        Assert.DoesNotContain(Other.ToString(), json.RootElement.GetRawText());
        Assert.Equal(1, backend.Writes);
    }

    private sealed class FakeBackend : IArenaLobbyBackend
    {
        public int Writes;
        public Guid LastOwner;
        public ArenaMatchSnapshot? Match;
        public ArenaHistoryCursor? Cursor;
        public int Limit;
        private ArenaQueueTicket? ticket;
        private readonly List<Guid> confirmed = [];
        public Task<ArenaQueueTicket> EnqueueAsync(Guid owner, Guid request, CancellationToken ct)
        {
            LastOwner = owner; Writes++;
            ticket = new(request, owner, ArenaLobbyApi.RulesVersion, ArenaQueueState.Waiting, null, Now);
            return Task.FromResult(ticket!);
        }
        public Task<ArenaQueueTicket?> ReadTicketAsync(Guid owner, Guid request, CancellationToken ct) =>
            Task.FromResult(ticket?.RequestId == request && ticket.UserId == owner ? ticket : null);
        public async Task<ArenaQueueTicket> CancelAsync(Guid owner, Guid request, CancellationToken ct)
        {
            var found = await ReadTicketAsync(owner, request, ct) ?? throw new KeyNotFoundException();
            Writes++; return ticket = found with { State = ArenaQueueState.Cancelled };
        }
        public Task<ArenaReadinessSnapshot?> ReadReadinessAsync(Guid owner, Guid match, CancellationToken ct)
        {
            var current = Match;
            return Task.FromResult<ArenaReadinessSnapshot?>(current is not null && current.Match.Id == match &&
                current.Match.Participants.Any(p => p.Competitor.Id == owner) ? new(current, confirmed.ToArray()) : null);
        }
        public async Task<ArenaReadinessSnapshot> ConfirmReadinessAsync(Guid owner, Guid match, long version, CancellationToken ct)
        {
            var current = await ReadReadinessAsync(owner, match, ct) ?? throw new KeyNotFoundException();
            if (current.Snapshot.Version != version) throw new ArenaConcurrencyException();
            LastOwner = owner; Writes++; confirmed.Add(owner);
            var updated = new ArenaMatchSnapshot(current.Snapshot.Match, version+1);
            Match = updated;
            return new(updated, confirmed.ToArray());
        }
        public Task<ArenaMatchSnapshot?> ReadMatchAsync(Guid match, CancellationToken ct) => Task.FromResult(Match?.Match.Id == match ? Match : null);
        public Task<ArenaCompletedResult?> ResultAsync(Guid owner, Guid match, CancellationToken ct)
        { LastOwner = owner; return Task.FromResult<ArenaCompletedResult?>(null); }
        public Task<ArenaHistoryPage> HistoryAsync(Guid owner, int limit, ArenaHistoryCursor? cursor, CancellationToken ct)
        { LastOwner = owner; Limit = limit; Cursor = cursor; return Task.FromResult(new ArenaHistoryPage([], null)); }
    }
}
