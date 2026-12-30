using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Operational.Hosting;
using QuantDesk.Exchange.Outcomes.Client;

namespace QuantDesk.Api.ExchangeIntegration;

// Disabled by default. Local DEVELOPMENT composition only, not production order admission.
public static class OperationalExchangeApi
{
    private sealed class EnabledMarker { }
    public const string HealthPath = "/api/admin/exchange/recovery-health";
    public static void Add(WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        if (!config.GetValue<bool>("ExchangeOperational:Enabled")) return;
        if (!builder.Environment.IsDevelopment())
            throw new InvalidOperationException("Operational exchange requires Development.");
        if (config.GetValue<bool>("ExchangeDevelopment:Enabled"))
            throw new InvalidOperationException("Legacy exchange and operational recovery cannot both be enabled.");
        var raw = config.GetConnectionString("QuantDesk");
        if (string.IsNullOrWhiteSpace(raw)) throw new InvalidOperationException("Explicit local test database required.");
        var db = new NpgsqlConnectionStringBuilder(raw);
        if (db.Database != "quantdesk_test" || db.Host is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException("Operational exchange requires local quantdesk_test as the API database.");
        if (!Guid.TryParseExact(config["ExchangeOperational:JournalEpoch"], "D", out var epoch))
            throw new InvalidOperationException("Explicit journal epoch required.");
        ExchangeWire.ValidateEpoch(epoch);
        var port = config.GetValue<int>("ExchangeOperational:Port");
        if (port is < 1 or > 65535) throw new InvalidOperationException("Explicit loopback engine port required.");
        var directory = config["ExchangeOperational:TlsDirectory"];
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            throw new InvalidOperationException("Explicit absolute TLS directory required.");
        var tls = OutcomeTlsOptions.FromDirectory(directory);
        if (!File.Exists(tls.ServerCaFile) || !File.Exists(tls.ClientCertificateFile) || !File.Exists(tls.ClientKeyFile))
            throw new InvalidOperationException("Required mTLS files missing.");
        // Deferred DI construction gives ownership to the host. Always use the secure constructor.
        builder.Services.AddOwnedOperationalRecoveryCandidate(() => new OutcomeExchangeClient(tls, port, epoch), raw);
        builder.Services.AddSingleton(new EnabledMarker());
    }

    public static void Map(WebApplication app)
    {
        if (app.Services.GetService<EnabledMarker>() is null) return;
        app.MapGet(HealthPath, async (HealthCheckService health, CancellationToken ct) =>
        {
            var report = await health.CheckHealthAsync(r => r.Name == "exchange-operational-recovery", ct);
            var ready = report.Entries.TryGetValue("exchange-operational-recovery", out var entry) && entry.Status == HealthStatus.Healthy;
            // Do not expose journal identities, SQL failures, account information or credentials.
            return Results.Json(new { status = ready ? "ready" : "unavailable" }, statusCode: ready ? 200 : 503);
        }).RequireAuthorization("AdminOnly");
    }
}
