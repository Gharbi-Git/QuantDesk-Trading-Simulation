using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Npgsql;
using Microsoft.AspNetCore.SignalR;
using QuantDesk.Api.Realtime;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Exchange.Outcomes.Settlement;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;

namespace QuantDesk.Api.Arena;

// Development-only bounded native execution. No HTTP-supplied paths or transport addresses.
internal sealed class ArenaSharedRuntime(ILogger<ArenaSharedRuntime> logger, IHubContext<PlayerHub> hub) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, Endpoint> endpoints = new();
    private sealed record Endpoint(int Port, ArenaMarketLaunch Launch, string Tls);
    private string? cs, executable, journalDirectory, lobbyConnection;
    private volatile bool enabled;
    public const int MaxActiveMatches = 3;
    private sealed record Work(Guid Match, Guid Owner);
    private readonly Dictionary<Guid, Task> workers = new();
    private readonly ArenaContactTracker contacts = new();
    internal ArenaContactSnapshot ObserveLobby(Guid match, int slot, DateTimeOffset now) => contacts.Observe(match, slot, now);
    public bool Configured => enabled;
    public bool Enabled => enabled && File.Exists(executable);
    private static readonly ArenaLiquidityFundingPolicy Funding = new("arena-maker-local-v1", "AAPL", 100_000m, 500, 100m);
    private static ArenaMarketPolicy Policy() => new(100, 10000, 8500, 11500, 12,
        BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(sizeof(ulong)), 0), 5, 5, 2, 2, 20, 500, 1000, 25, 2);

    public async Task ConfigureAsync(string connection, IConfiguration cfg, CancellationToken ct)
    {
        lobbyConnection = connection;
        if (!cfg.GetValue("ArenaShared:TradingEnabled", true) || cfg.GetValue<bool>("ExchangeDevelopment:Enabled") || cfg.GetValue<bool>("ExchangeOperational:Enabled"))
        { logger.LogWarning("Arena native lifecycle disabled or competing exchange worker enabled."); return; }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuantDesk", "Arena");
        var exe = cfg["ArenaShared:NativeExecutable"] ?? Path.Combine(home, "QuantDeskBuild", "exchange-arena-transport-build", "Debug", "qd_exchange_arena.exe");
        if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe)) { logger.LogWarning("Arena native executable missing. Run Build-ArenaNative.ps1 once, then restart."); return; }
        try { journalDirectory = Directory.CreateDirectory(Path.Combine(root, "journals")).FullName; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogError("Arena persistent journal directory unavailable ({Type}).", ex.GetType().Name); return; }
        try { await ProbeAsync(exe, ct); }
        catch (Exception ex) { logger.LogError("Arena native preflight failed ({Type}); lobby remains available, starts disabled.", ex.GetType().Name); return; }
        cs = connection; executable = exe; enabled = true;
        logger.LogInformation("Shared Arena native lifecycle enabled; up to {Capacity} active matches.", MaxActiveMatches);
    }

    public async Task<ArenaReadinessSnapshot> StartAsync(Guid match, Guid owner, long version, long first, long second, CancellationToken ct)
    {
        if (!Enabled || cs is null) throw new IOException("Native exchange unavailable.");
        var repo = new ArenaMatchRepository(cs, allowSharedLobby: true);
        var activation = new ArenaPvpActivationService(repo, TimeProvider.System, Funding, allowSharedExecution: true, maxActiveMatches: MaxActiveMatches);
        var snapshot = await repo.ReadAsync(match, ct) ?? throw new KeyNotFoundException();
        if (!snapshot.Match.Participants.Any(p => p.Competitor.Id == owner)) throw new KeyNotFoundException();
        return await activation.StartFromRoomAsync(match, owner, version, first, second, ct);
    }

    public IArenaLiveTradingBackend Trading(Guid match)
    {
        if (cs is null) throw new InvalidOperationException("Arena runtime not configured.");
        return new ArenaLiveTradingService(cs, match, TimeProvider.System, (scope, epoch) =>
        {
            if (!endpoints.TryGetValue(match, out var endpoint) || endpoint.Launch.Scope != scope || endpoint.Launch.JournalEpoch != epoch)
                throw new IOException("Authenticated native exchange is not connected.");
            return new ArenaExchangeClient(OutcomeTlsOptions.FromDirectory(endpoint.Tls), endpoint.Port, epoch, scope, TimeSpan.FromSeconds(3));
        });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextSweep = DateTimeOffset.MinValue;
        Task maintenance = Task.CompletedTask;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    foreach (var entry in workers.Where(x => x.Value.IsCompleted).ToArray())
                    {
                        workers.Remove(entry.Key);
                        await entry.Value; // observe every task before reuse
                    }
                    if (lobbyConnection is string lobby && maintenance.IsCompleted && DateTimeOffset.UtcNow >= nextSweep)
                    {
                        await maintenance;
                        nextSweep = DateTimeOffset.UtcNow.AddSeconds(5);
                        maintenance = SweepAsync(lobby,stoppingToken);
                    }
                    if (cs is string connection && executable is string exe && journalDirectory is string journals && Enabled)
                    {
                        foreach (var item in await ActiveAsync(connection, stoppingToken))
                        {
                            if (workers.Count >= MaxActiveMatches) break;
                            if (workers.ContainsKey(item.Match)) continue;
                            // Certificate generation and process launch cannot block the scheduler or other matches.
                            workers.Add(item.Match, Task.Run(() => RunMatchAsync(item, connection, exe, journals, stoppingToken), stoppingToken));
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { logger.LogError("Arena scheduler failed ({Type}); retrying.", ex.GetType().Name); }
                await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            try { await Task.WhenAll(workers.Values.Append(maintenance)); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            workers.Clear();
        }
    }

    private async Task SweepAsync(string connection, CancellationToken ct)
    {
        contacts.Prune(DateTimeOffset.UtcNow);
        try
        {
            var queue=new ArenaMatchmakingService(new ArenaMatchRepository(connection,true),TimeProvider.System,ArenaPrivateRules.Catalog());
            await queue.ExpireAbandonedAsync(ct);
            // Repair a public pairing interrupted between ticket commit and pairing.
            await queue.TryPairAsync(ArenaLobbyApi.RulesVersion,ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { logger.LogWarning("Arena room maintenance failed ({Type}).", ex.GetType().Name); }
    }

    private async Task NotifyParticipantsAsync(string connection, Guid match, CancellationToken ct)
    {
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var snapshot=await new ArenaMatchRepository(connection,true).ReadAsync(match,timeout.Token);
            if(snapshot is null) return;
            var ids=snapshot.Match.Participants.Where(p=>p.Competitor.Kind==QuantDesk.Modules.Arena.Domain.ArenaCompetitorKind.Human)
                .Select(p=>p.Competitor.Id.ToString("D")).ToArray();
            await hub.Clients.Users(ids).SendAsync("ArenaChanged",cancellationToken:timeout.Token);
        }
        catch(Exception ex) { logger.LogWarning("Arena result notification failed ({Type}); polling will reconcile.",ex.GetType().Name); }
    }

    private async Task RunMatchAsync(Work item, string connection, string exe, string journals, CancellationToken ct)
    {
        string? tls = null;
        try
        {
            tls = Directory.CreateTempSubdirectory("qd-arena-tls-").FullName;
            CreateTls(tls);
            var policy = await ReadPolicyAsync(connection, item.Match, ct);
            var material = tls;
            var supervisor = new ArenaLocalCompetitionSupervisor(connection, policy, Funding, exe, material, journals,
                allowSharedExecution: true,
                onConnected: (port, launch) => endpoints[item.Match] = new(port, launch, material),
                onDisconnected: () => endpoints.TryRemove(item.Match, out _),
                abandonedSlot: contacts.AbandonedSlot);
            await supervisor.RunAsync(item.Match, item.Owner, 0, 0, 0, ct);
            await NotifyParticipantsAsync(connection,item.Match,ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError("Arena match {MatchId} lifecycle failed ({Type}, {Detail}); durable state retained.", item.Match,
                ex.GetType().Name, ex is PostgresException pg ? pg.SqlState : ex is InvalidOperationException ? ex.Message : "See native process output.");
            // One faulty journal does not prevent other matches from running; bound retry pressure.
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
        finally
        {
            endpoints.TryRemove(item.Match, out _);
            if (tls is not null)
                try { Directory.Delete(tls, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Arena temporary TLS directory cleanup failed."); }
        }
    }

    private static async Task<ArenaMarketPolicy> ReadPolicyAsync(string connection, Guid match, CancellationToken ct)
    {
        await using var c=new NpgsqlConnection(connection); await c.OpenAsync(ct);
        await using var q=new NpgsqlCommand("SELECT policy FROM qd_arena.market_launches WHERE match_id=@id",c);
        q.Parameters.AddWithValue("id",match);
        var saved=await q.ExecuteScalarAsync(ct);
        // Existing competitions keep the exact original policy, including their final mark.
        return saved is string json ? System.Text.Json.JsonSerializer.Deserialize<ArenaMarketPolicy>(json) ?? throw new InvalidDataException("Invalid persisted market policy.") : Policy();
    }
    private static async Task<IReadOnlyList<Work>> ActiveAsync(string connection, CancellationToken ct)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync(ct);
        await using var q = new NpgsqlCommand("""
            SELECT m.id,p.competitor_id FROM qd_arena.arena_matches m
            JOIN qd_arena.arena_participants p ON p.match_id=m.id AND p.slot=1 AND p.kind=1
            WHERE m.mode=1 AND m.state IN (3,4,5,6) ORDER BY m.changed_ticks,m.id
            """, c);
        await using var rd = await q.ExecuteReaderAsync(ct);
        var result = new List<Work>();
        while (await rd.ReadAsync(ct)) result.Add(new(rd.GetGuid(0), rd.GetGuid(1)));
        return result;
    }

    // Disposable scope and journal, no PostgreSQL writes. Prove that the actual
    // Arena2 executable accepts a future-window registration over pinned mTLS.
    private static async Task ProbeAsync(string exe, CancellationToken ct)
    {
        var dir = Directory.CreateTempSubdirectory("qd-arena-probe-").FullName;
        try
        {
            CreateTls(dir);
            var start = (DateTimeOffset.UtcNow.AddSeconds(30).UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10;
            var scope = new ArenaTransportScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), start, start + 60_000_000, Guid.NewGuid(), "AAPL");
            var launch = new ArenaMarketLaunch(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), scope);
            var info = new ProcessStartInfo(exe) { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, WorkingDirectory=Path.GetDirectoryName(exe)! };
            foreach (var arg in launch.EngineArguments(true, Path.Combine(dir,"probe.journal"), dir)) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Arena probe did not start.");
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
                var match = Regex.Match(line ?? "", @"^MTLS ARENA ONLY: authenticated exchange at 127\.0\.0\.1:(\d+); journal Arena2$");
                if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
                    throw new InvalidOperationException("Wrong native executable or startup response.");
                using var client = new ArenaExchangeClient(OutcomeTlsOptions.FromDirectory(dir), port, launch.JournalEpoch, scope, TimeSpan.FromSeconds(3));
                var probe = await client.GetStatusAsync(timeout.Token);
                if (probe.HighWatermark != 0 || !probe.SupportsEarlyFreeze) throw new InvalidOperationException("Unexpected probe head or old native binary; rebuild Arena native.");
                var receipt = await client.RegisterBookAsync(launch.RegistrationId, new QuantDesk.Contracts.V1.Exchange.BookKey { SessionId=scope.SessionId.ToString("D"), InstrumentId="AAPL" }, timeout.Token);
                if (receipt.Record.Accepted?.Registered is null || (await client.GetStatusAsync(timeout.Token)).HighWatermark != 1)
                    throw new InvalidOperationException("Arena pre-start registration failed.");
                var id=Guid.NewGuid();
                var order=QuantDesk.Exchange.Client.ExchangeWire.CreateOrder(scope.SessionId,"AAPL",id,scope.LiquidityAccountId!.Value,QuantDesk.Contracts.V1.Exchange.Side.Buy,100m,1);
                var expired=await client.ExpireSubmissionAsync(id,order,timeout.Token);
                var depth=await client.GetBookDepthAsync(timeout.Token);
                if(expired.Record.Rejected?.RejectedSubmit is null || depth.Sequence!=2 || depth.Bids.Length!=0 || depth.Asks.Length!=0)
                    throw new InvalidOperationException("Native expiry and depth preflight failed.");
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree:true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        finally { Directory.Delete(dir,true); }
    }

    private static void CreateTls(string dir)
    {
        using var serverCa = Root("QuantDesk local Arena server CA");
        using var clientCa = Root("QuantDesk local Arena client CA");
        File.WriteAllText(Path.Combine(dir, "server-ca.pem"), serverCa.ExportCertificatePem());
        File.WriteAllText(Path.Combine(dir, "client-ca.pem"), clientCa.ExportCertificatePem());
        Leaf(dir, "server", serverCa, true); Leaf(dir, "backend", clientCa, false);
    }
    private static X509Certificate2 Root(string name)
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign|X509KeyUsageFlags.CrlSign,true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey,false));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10),DateTimeOffset.UtcNow.AddDays(2));
    }
    private static void Leaf(string dir, string name, X509Certificate2 issuer, bool server)
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest(server?"CN=quantdesk-exchange":"CN=quantdesk-backend",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid(server?"1.3.6.1.5.5.7.3.1":"1.3.6.1.5.5.7.3.2")},true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey,false));
        if(server){var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(System.Net.IPAddress.Loopback);req.CertificateExtensions.Add(san.Build());}
        var serial=RandomNumberGenerator.GetBytes(16);serial[0]&=0x7f;serial[15]|=1;
        using var cert=req.Create(issuer,DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddHours(12),serial);
        File.WriteAllText(Path.Combine(dir,name+".pem"),cert.ExportCertificatePem()+"\n");
        File.WriteAllText(Path.Combine(dir,name+"-key.pem"),key.ExportPkcs8PrivateKeyPem()+"\n");
    }
}
