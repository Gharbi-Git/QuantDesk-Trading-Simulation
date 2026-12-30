using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantDesk.Api.Auth;
using QuantDesk.Api.ExchangeIntegration;
using Npgsql;

// Isolated local web host exercises the SAME composition functions called by main Program.cs.
// The fake header authentication is compiled only into this smoke project, never the main API.
internal static class ApiCompositionSmoke
{
    private static WebApplicationBuilder Builder(string environment, Dictionary<string,string?> values)
    {
        var b = WebApplication.CreateBuilder(new WebApplicationOptions {
            Args = Array.Empty<string>(), EnvironmentName = environment,
            ApplicationName = typeof(ApiCompositionSmoke).Assembly.GetName().Name
        });
        b.Configuration.Sources.Clear();
        b.Configuration.AddInMemoryCollection(values);
        b.WebHost.UseUrls("http://127.0.0.1:0");
        return b;
    }
    private static Dictionary<string,string?> Config(string raw, int port, Guid epoch, bool enabled) => new()
    {
        ["ConnectionStrings:QuantDesk"] = raw,
        ["ExchangeOperational:Enabled"] = enabled ? "true" : "false",
        ["ExchangeOperational:Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["ExchangeOperational:JournalEpoch"] = epoch.ToString("D"),
        ["ExchangeOperational:TlsDirectory"] = Environment.GetEnvironmentVariable("QD_TEST_MTLS_DIRECTORY"),
        ["ExchangeDevelopment:Enabled"] = "false"
    };
    public static void CheckGuards(string raw)
    {
        void Denied(string env, Action<Dictionary<string,string?>> mutate)
        {
            var values = Config(raw, 12345, Guid.NewGuid(), true);
            mutate(values);
            var b = Builder(env, values);
            try { OperationalExchangeApi.Add(b); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Expected API configuration refusal");
        }
        Denied("Production", _ => { });
        Denied("Development", v => v["ConnectionStrings:QuantDesk"] = new NpgsqlConnectionStringBuilder(raw) { Database = "quantdesk" }.ConnectionString);
        Denied("Development", v => v["ConnectionStrings:QuantDesk"] = new NpgsqlConnectionStringBuilder(raw) { Host = "example.invalid" }.ConnectionString);
        Denied("Development", v => v["ExchangeDevelopment:Enabled"] = "true");
        Denied("Development", v => v["ExchangeOperational:JournalEpoch"] = null);
        Denied("Development", v => v["ExchangeOperational:Port"] = "0");
        Denied("Development", v => v["ExchangeOperational:TlsDirectory"] = null);
        Console.WriteLine("PASS: API configuration guards reject production, wrong database, legacy coexistence and incomplete TLS configuration");
    }
    public static IHost Create(string raw, int port, Guid epoch, bool enabled)
    {
        var b = Builder("Development", Config(raw, port, epoch, enabled));
        b.Services.AddAuthentication("IsolatedTest").AddScheme<AuthenticationSchemeOptions, ApiSmokeAuthentication>("IsolatedTest", _ => { });
        b.Services.AddAuthorization(o => o.AddPolicy("AdminOnly", p => p.RequireAuthenticatedUser().RequireAssertion(c => QuantDeskRoles.CanAdminister(c.User))));
        OperationalExchangeApi.Add(b);
        var app = b.Build();
        app.UseAuthentication(); app.UseAuthorization();
        OperationalExchangeApi.Map(app);
        return app;
    }
    public static async Task VerifyHttpAsync(IHost host, bool enabled)
    {
        var app = (WebApplication)host;
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(10) };
        async Task Expect(string? role, HttpStatusCode status)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, OperationalExchangeApi.HealthPath);
            if (role is not null) request.Headers.Add("X-Isolated-Test-Role", role);
            using var result = await http.SendAsync(request);
            if (result.StatusCode != status) throw new Exception($"Unexpected API health status: {result.StatusCode}; expected {status}");
            if (status == HttpStatusCode.OK && !(await result.Content.ReadAsStringAsync()).Contains("\"ready\"")) throw new Exception("Expected ready response");
        }
        if (!enabled) { await Expect("ADMIN", HttpStatusCode.NotFound); Console.WriteLine("PASS: disabled API recovery route absent"); return; }
        await Expect(null, HttpStatusCode.Unauthorized);
        await Expect("PLAYER", HttpStatusCode.Forbidden);
        await Expect("ADMIN", HttpStatusCode.OK);
        await Expect("SUPERUSER", HttpStatusCode.OK);
        Console.WriteLine("PASS: real mTLS hosted recovery health endpoint, anonymous 401, player 403, admin/superuser 200");
    }
}
internal sealed class ApiSmokeAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Isolated-Test-Role", out var role)) return Task.FromResult(AuthenticateResult.NoResult());
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name,"isolated-test"), new Claim(ClaimTypes.Role,role.ToString()) }, Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}
