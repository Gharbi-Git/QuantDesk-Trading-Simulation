using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using QuantDesk.Exchange.Operational.Hosting;
using QuantDesk.Exchange.Operational;
using QuantDesk.Contracts.V1.Exchange;

internal static class ProvisioningSmoke
{
    public static async Task RunAsync(string raw, string exe, string v1, string v2, string directory)
    {
        var tls = Environment.GetEnvironmentVariable("QD_TEST_MTLS_DIRECTORY") ?? throw new InvalidOperationException("mTLS fixture required.");
        var epoch = Guid.NewGuid(); var otherEpoch = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(raw) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        async Task<object?> Scalar(string sql) { await using var q = new NpgsqlCommand(sql,conn); return await q.ExecuteScalarAsync(); }
        async Task Reject(Func<Task> action, string message)
        {
            try { await action(); } catch (InvalidOperationException e) when (e.Message == message) { return; }
            throw new InvalidOperationException("Expected refusal: " + message);
        }
        void Check(bool ok, string label) { if (!ok) throw new InvalidOperationException("FAIL: " + label); }
        Check(await Scalar("SELECT to_regnamespace('qd_exchange_v4') IS NULL") is true,"existing schema must not be adopted");
        await using var server = await DevServer.Start(exe,"--create-dev-journal",Path.Combine(directory,"provision"),epoch);
        await using var other = await DevServer.Start(exe,"--create-dev-journal",Path.Combine(directory,"provision-other"),otherEpoch);
        Task<bool> Init(int port, Guid id) => OperationalDatabaseProvisioning.InitializeAsync(raw,tls,port,id,v1,v2);
        bool created = false;
        try
        {
            await Scalar("SELECT pg_advisory_lock(6061204::bigint)");
            try { await Reject(()=>Init(server.Port,epoch),"Maintenance lease unavailable."); }
            finally { await Scalar("SELECT pg_advisory_unlock(6061204::bigint)"); }
            Check(await Scalar("SELECT to_regnamespace('qd_exchange_v4') IS NULL") is true,"lease refusal leaves no schema");
            created = await Init(server.Port,epoch);
            Check(created,"first initialization committed");
            Check(!await Init(server.Port,epoch),"idempotent empty retry");
            await Reject(()=>Init(other.Port,otherEpoch),"Existing provisioning manifest differs.");
            using (var host = ApiCompositionSmoke.Create(raw,server.Port,epoch,true))
            {
                await host.StartAsync();
                try
                {
                    var recovery = host.Services.GetRequiredService<OperationalHostedRecovery>();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    while (recovery.Health.State != "Running")
                    {
                        Check(recovery.Health.State != "Faulted", "provisioned host recovery");
                        await Task.Delay(50,timeout.Token);
                    }
                    await ApiCompositionSmoke.VerifyHttpAsync(host,true);
                }
                finally { await host.StopAsync(); }
            }
            await other.Client.RegisterBookAsync(Guid.NewGuid(),new BookKey { SessionId = Guid.NewGuid().ToString("D"), InstrumentId = "PROVISION-TEST" });
            await Reject(()=>Init(other.Port,otherEpoch),"Provisioning requires empty engine.");
            Check(!await Init(server.Port,epoch),"refusals preserve binding");
            Console.WriteLine("PASS: explicit committed schema and initial mTLS binding, repeat, lease, wrong epoch, nonempty successor and hosted readiness");
        }
        finally
        {
            if (created) await Scalar("DROP SCHEMA qd_exchange_v4 CASCADE"); // Only fixture schema created here.
        }
        Check(await Scalar("SELECT to_regnamespace('qd_exchange_v4') IS NULL") is true,"fixture cleanup");
    }
}
