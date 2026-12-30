using Npgsql;

namespace QuantDesk.Api.Simulation;

// Server-owned clock, independent of browser tabs. Every tick uses the same transactional command path.
public sealed class SimulationClockWorker(IConfiguration config,IWebHostEnvironment environment,ILogger<SimulationClockWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!environment.IsDevelopment() || !config.GetValue<bool>("Simulation:Enabled")) return;
        var connection=config.GetConnectionString("QuantDesk");
        if(string.IsNullOrWhiteSpace(connection)) return;
        var cs=new NpgsqlConnectionStringBuilder(connection);
        if(cs.Host is not ("127.0.0.1" or "localhost" or "::1") || cs.Database!="quantdesk") return;
        var matcher=new NativeSimulationMatcher(config["Simulation:NativeExecutable"]??"");
        var store=new SimulationStore(connection,matcher);
        var retryAfter=new Dictionary<Guid,DateTimeOffset>();
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(1));
        while(await timer.WaitForNextTickAsync(stoppingToken))
        {
            if(!matcher.Available) continue;
            try
            {
                var now=DateTimeOffset.UtcNow;
                foreach(var id in retryAfter.Where(x=>x.Value<=now).Select(x=>x.Key).ToArray()) retryAfter.Remove(id);
                foreach(var row in await store.Due(stoppingToken))
                {
                    if(retryAfter.ContainsKey(row.Id)) continue;
                    try { await store.AdvanceDue(row.Id,row.Host,row.Version,stoppingToken); }
                    catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { return; }
                    catch(Exception ex)
                    {
                        retryAfter[row.Id]=DateTimeOffset.UtcNow.AddSeconds(15);
                        logger.LogWarning("Simulation clock tick failed for {SessionId} ({Type}); no partial command committed.",row.Id,ex.GetType().Name);
                    }
                }
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { return; }
            catch(Exception ex)
            {
                logger.LogWarning("Simulation clock scan failed ({Type}); check migration and database.",ex.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(15),stoppingToken);
            }
        }
    }
}
