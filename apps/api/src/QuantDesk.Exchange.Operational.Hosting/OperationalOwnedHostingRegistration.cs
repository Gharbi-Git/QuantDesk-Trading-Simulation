using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using QuantDesk.Exchange.Outcomes.Client;

namespace QuantDesk.Exchange.Operational.Hosting;

// API composition only. The container owns the client; no public raw-client registration.
public static class OperationalOwnedHostingRegistration
{
    private sealed class OwnedClient(OutcomeExchangeClient client) : IDisposable
    {
        public OutcomeExchangeClient Client { get; } = client;
        public void Dispose() => Client.Dispose();
    }

    public static IServiceCollection AddOwnedOperationalRecoveryCandidate(this IServiceCollection services,
        Func<OutcomeExchangeClient> clientFactory, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(clientFactory);
        if (services.Any(x => x.ServiceType == typeof(OperationalHostedRecovery)))
            throw new InvalidOperationException("Operational recovery already registered.");
        var db = new NpgsqlConnectionStringBuilder(connectionString);
        if (db.Database != "quantdesk_test" || db.Host is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException("Local quantdesk_test required.");
        services.Configure<HostOptions>(o => o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost);
        services.AddSingleton(_ => new OwnedClient(clientFactory()));
        services.AddSingleton(sp => new OperationalHostedRecovery(sp.GetRequiredService<OwnedClient>().Client,
            connectionString, resumePreparedTestCommands: false, schemaVersion: 2));
        services.AddHostedService<OperationalHostedRecovery>(sp => sp.GetRequiredService<OperationalHostedRecovery>());
        services.AddHealthChecks().AddCheck<OperationalRecoveryHealthCheck>("exchange-operational-recovery");
        return services;
    }
}
