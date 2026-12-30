using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantDesk.Exchange.Outcomes.Settlement;
using QuantDesk.Modules.Portfolio.Application.Contracts;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class ArenaLiveTradingHttpTests
{
    private static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Match = Guid.NewGuid();
    private static string Url => $"/api/arena/matches/{Match}";
    private static WebApplicationFactory<Program> Factory(AuthorizationTestFactory root, Fake backend, bool enabled) =>
        root.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["ArenaLocal:Enabled"] = "true", ["ArenaLocal:TradingEnabled"] = enabled.ToString(),
                ["ArenaLocal:TradingMatchId"] = Match.ToString(), ["ArenaLocal:TradingPort"] = "50099",
                ["ArenaLocal:TradingTlsDirectory"] = Path.GetFullPath("test-tls"),
                ["ExchangeDevelopment:Enabled"] = "false", ["ExchangeOperational:Enabled"] = "false",
                ["ConnectionStrings:QuantDesk"] = "Host=127.0.0.1;Database=quantdesk_test;Username=test;Password=test"
            }));
            b.ConfigureTestServices(s => { s.RemoveAll<IArenaLiveTradingBackend>(); s.AddSingleton<IArenaLiveTradingBackend>(backend); });
        });
    private static async Task Csrf(HttpClient c)
    {
        using var doc = JsonDocument.Parse(await c.GetStringAsync("/api/auth/csrf"));
        c.DefaultRequestHeaders.Add("X-CSRF-TOKEN", doc.RootElement.GetProperty("csrfToken").GetString()!);
    }
    [Fact]
    public async Task Trading_disabled_by_default()
    {
        using var root = new AuthorizationTestFactory(); using var factory = Factory(root, new(), false);
        using var c = factory.CreateClient(); c.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER");
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(Url+"/orders")).StatusCode);
    }
    [Theory]
    [InlineData(null, 401)] [InlineData("ADMIN",403)] [InlineData("SUPERUSER",403)] [InlineData("PLAYER",200)]
    public async Task Trading_requires_player(string? role, int expected)
    {
        using var root = new AuthorizationTestFactory(); using var factory = Factory(root, new(), true);
        using var c = factory.CreateClient(); if (role is not null) c.DefaultRequestHeaders.Add("X-Test-Role", role);
        Assert.Equal((HttpStatusCode)expected, (await c.GetAsync(Url+"/orders")).StatusCode);
    }
    [Fact]
    public async Task Order_checks_csrf_payload_and_authenticated_owner()
    {
        var fake = new Fake(); using var root = new AuthorizationTestFactory(); using var factory = Factory(root, fake, true);
        using var c = factory.CreateClient(); c.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER");
        var id = Guid.NewGuid(); var body = new { orderId=id, side="Buy", quantity=2, limitPrice=100m, ownerId=Guid.NewGuid(), accountId=Guid.NewGuid(), instrumentId="OTHER" };
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(Url+"/orders",body)).StatusCode);
        await Csrf(c);
        Assert.Equal(HttpStatusCode.BadRequest,(await c.PostAsJsonAsync(Url+"/orders",new { orderId=id, side="Market", quantity=2, limitPrice=100m })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await c.PostAsJsonAsync(Url+"/orders",new { orderId=id, side="Buy", quantity=2, limitPrice=100.00001m })).StatusCode);
        Assert.Equal(0,fake.Writes);
        using var response = await c.PostAsJsonAsync(Url+"/orders",body);
        Assert.Equal(HttpStatusCode.OK,response.StatusCode); Assert.Equal(Owner,fake.LastOwner); Assert.Equal(id,fake.LastCommand);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Accepted",doc.RootElement.GetProperty("decision").GetString());
        Assert.False(doc.RootElement.GetProperty("reconciled").GetBoolean());
        Assert.False(doc.RootElement.TryGetProperty("accountId",out _));
        fake.Uncertain = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable,(await c.PostAsJsonAsync(Url+"/orders",body)).StatusCode);
        Assert.Equal(id,fake.LastCommand);
    }
    [Fact]
    public async Task Cancellation_requires_distinct_id_and_reads_are_match_scoped()
    {
        var fake = new Fake(); using var root = new AuthorizationTestFactory(); using var factory = Factory(root, fake, true);
        using var c = factory.CreateClient(); c.DefaultRequestHeaders.Add("X-Test-Role", "PLAYER"); await Csrf(c);
        var id=Guid.NewGuid(); var cmd=Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound,(await c.GetAsync($"/api/arena/matches/{Guid.NewGuid()}/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,(await c.PostAsJsonAsync(Url+$"/orders/{id}/cancel",new { commandId=id })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await c.PostAsJsonAsync(Url+$"/orders/{id}/cancel",new { commandId=cmd })).StatusCode);
        Assert.Equal(cmd,fake.LastCommand); Assert.Equal(Owner,fake.LastOwner);
        Assert.Equal(HttpStatusCode.OK,(await c.GetAsync(Url+"/market")).StatusCode);
    }
    private sealed class Fake : IArenaLiveTradingBackend
    {
        public int Writes; public Guid LastOwner; public Guid LastCommand; public bool Uncertain;
        private static void Check(Guid owner, Guid match) { if (owner!=Owner || match!=Match) throw new KeyNotFoundException(); }
        public Task<PortfolioAccountSnapshot> PortfolioAsync(Guid owner,Guid match,CancellationToken ct) => throw new KeyNotFoundException();
        public Task<IReadOnlyList<ArenaPlayerOrder>> OrdersAsync(Guid owner,Guid match,CancellationToken ct)
        { Check(owner,match); return Task.FromResult<IReadOnlyList<ArenaPlayerOrder>>([]); }
        public Task<ArenaPlayerMarket?> MarketAsync(Guid owner,Guid match,CancellationToken ct)
        { Check(owner,match); return Task.FromResult<ArenaPlayerMarket?>(new("AAPL",0,100m,DateTimeOffset.UnixEpoch)); }
        public Task<ArenaPlayerDecision> SubmitAsync(Guid owner,Guid match,Guid order,string side,long qty,decimal price,CancellationToken ct)
            => Write(owner,match,order,order);
        public Task<ArenaPlayerDecision> CancelAsync(Guid owner,Guid match,Guid order,Guid command,CancellationToken ct)
            => Write(owner,match,order,command);
        private Task<ArenaPlayerDecision> Write(Guid owner,Guid match,Guid order,Guid command)
        { Check(owner,match); Writes++; LastOwner=owner; LastCommand=command; if(Uncertain) throw new TimeoutException(); return Task.FromResult(new ArenaPlayerDecision(order,command,"Accepted",false)); }
    }
}
