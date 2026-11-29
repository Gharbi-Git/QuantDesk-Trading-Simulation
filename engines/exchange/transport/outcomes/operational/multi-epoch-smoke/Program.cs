using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using QuantDesk.Exchange.Operational.Hosting;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Exchange.Operational;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Contracts.V1.Exchange;
using QuantDesk.Exchange.Client;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

if (args.Length != 4 || args.Any(p => !File.Exists(p))) throw new ArgumentException("Pass native exchange, v1 SQL, v2 SQL and native verifier.");
var raw = Environment.GetEnvironmentVariable("QD_TEST_CONNECTION_STRING") ?? throw new InvalidOperationException("QD_TEST_CONNECTION_STRING required.");
if (new NpgsqlConnectionStringBuilder(raw).Database != "quantdesk_test") throw new InvalidOperationException("Use quantdesk_test only.");
var apiComposition = Environment.GetEnvironmentVariable("QD_TEST_API_COMPOSITION") == "1";
if (apiComposition) ApiCompositionSmoke.CheckGuards(raw);
var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(raw).Options;
var epoch = Guid.NewGuid();
var directory = Path.Combine(Path.GetTempPath(), "qd-settlement-" + epoch.ToString("N"));
var journal = Path.Combine(directory, "journal");
var buyer = CompteTrading.OpenPersonal(Guid.NewGuid(), 100000m);
var seller = CompteTrading.OpenPersonal(Guid.NewGuid(), 100000m);
var session = Guid.NewGuid();
var instrument = "EQ-" + Guid.NewGuid().ToString("N");
var book = new BookKey { SessionId = session.ToString("D"), InstrumentId = instrument };
var sellOne = Guid.NewGuid(); var sellTwo = Guid.NewGuid(); var buy = Guid.NewGuid();
var sellOneCommand = Guid.NewGuid(); var sellTwoCommand = Guid.NewGuid(); var buyCommand = Guid.NewGuid();
var schemaReady = false;
var cancelCommand = Guid.NewGuid();
var rejectBuy = Guid.NewGuid(); var rejectSell = Guid.NewGuid();
var rejectBuyCommand = Guid.NewGuid(); var rejectSellCommand = Guid.NewGuid();
long releaseVersion = -1;
var provisioned = false;

Directory.CreateDirectory(directory);
try
{
    await using (var db = new QuantDeskDbContext(options))
    {
        await db.Database.MigrateAsync();
        if (Environment.GetEnvironmentVariable("QD_TEST_PROVISIONING") == "1")
            await ProvisioningSmoke.RunAsync(raw, args[0], args[1], args[2], directory);
        // Explicit test provisioning. Refuse to reuse any existing operational schema.
        await using (var schemaTx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(args[1]));
            await db.Database.ExecuteSqlRawAsync("SET LOCAL quantdesk.multi_epoch_review='rollback-test'");
            await db.Database.ExecuteSqlRawAsync((await File.ReadAllTextAsync(args[2])).Replace("{", "{{").Replace("}", "}}"));
            await schemaTx.CommitAsync();
            schemaReady = true;
        }
        await using var tx = await db.Database.BeginTransactionAsync();
        foreach (var account in new[] { buyer, seller })
        {
            var tag = account.OwnerUserId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO utilisateurs (id, keycloak_subject, username, email, created_at_utc) VALUES ({account.OwnerUserId}, {"settlement-" + tag}, {"settle_" + tag}, {"test@example.invalid"}, {DateTime.UtcNow})");
            db.ComptesTrading.Add(account);
        }
        await db.SaveChangesAsync();
        // Synthetic inventory fixture only, not a production asset issuance path.
        db.PositionsAction.Add(PositionAction.OpenWithBuy(seller.Id, instrument, 100, 100m));
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        provisioned = true;
    }
    await using (var server = await DevServer.Start(Path.GetFullPath(args[0]), "--create-dev-journal", journal, epoch))
    {
        var client = server.Client;
        Check((await client.GetStatusAsync()).HighWatermark == 0, "fresh V4 epoch");
        var dispatcher = new OperationalTradingFlow(client, options, schemaVersion: 2);
        using (var disabled = MakeHost(client, server.Port, enabled: false))
        {
            await disabled.StartAsync();
            Check(disabled.Services.GetService<OperationalHostedRecovery>() is null,"default disabled");
            if (apiComposition) await ApiCompositionSmoke.VerifyHttpAsync(disabled, enabled: false);
            await disabled.StopAsync();
        }
        using (var unbound = MakeHost(client, server.Port))
        {
            bool refused = false;
            try { await unbound.StartAsync(); }
            catch (PostgresException) { refused = true; }
            Check(refused && unbound.Services.GetRequiredService<OperationalHostedRecovery>().Health.State=="Faulted","unbound startup blocked");
        }
        await MustReject(() => new OperationalTradingFlow(client,options).BindEmptyAsync(),"Unsupported operational schema.");
        await dispatcher.BindEmptyAsync();
        var consumer = dispatcher;
        var canceller = dispatcher;
        var badBuy = ExchangeWire.CreateOrder(session,instrument,rejectBuy,buyer.Id,Side.Buy,150m,40);
        var badSell = ExchangeWire.CreateOrder(session,instrument,rejectSell,seller.Id,Side.Sell,149m,30);
        await Prepare(dispatcher, buyer.OwnerUserId,rejectBuyCommand,badBuy);
        await Prepare(dispatcher, seller.OwnerUserId,rejectSellCommand,badSell);
        Check((await Hold(rejectBuy)).ReservedCash == 6000m && (await Hold(rejectSell)).ReservedShares == 30,"holds before dispatch");
        Check(await client.GetCommandReceiptAsync(rejectBuyCommand) is null,"unknown decision");
        Check(!(await consumer.ProcessNextAsync()).AppliedCommand && (await Hold(rejectBuy)).ReservedCash == 6000m,"unknown does not release");
        // Deliberately drop the reply to a real submission of the exact prepared intent.
        _ = await client.SubmitOrderAsync(rejectBuyCommand,badBuy);
        await MustReject(() => consumer.ProcessNextAsync(),"Delivery has no recorded operational decision.");
        Check((await Hold(rejectBuy)).ReservedCash == 6000m,"unreconciled rejection preserves hold");
        var decisions = await Task.WhenAll(dispatcher.DispatchAsync(rejectBuyCommand),new OperationalTradingFlow(client,options,2).DispatchAsync(rejectBuyCommand));
        Check(decisions.All(x => x.Record.Rejected?.RejectedSubmit.Equals(badBuy)==true && OutcomeWire.Sequence(x.Record)==1),"lost rejection recovery and concurrent duplicate");
        Check((await Hold(rejectBuy)).ReservedCash == 6000m,"dispatcher does not release directly");
        await MustReject(()=>consumer.TestInterruptAfterEffectsAsync(),"Test interruption after effects.");
        var released = await Hold(rejectBuy); releaseVersion = released.Version;
        Check(released.Status == EquityReservationStatus.Released && released.ReservedCash == 0 && released.FilledQuantity==0,"cash released before cursor commit");
        Check((await consumer.ProcessNextAsync()).LastCommandSequence == 1 && (await Hold(rejectBuy)).Version == releaseVersion,"release replay is idempotent");
        Check((await client.SubmitOrderAsync(rejectSellCommand,badSell)).Record.Rejected?.RejectedSubmit.Equals(badSell)==true,"real rejected sell with lost response");
        var worker=new OperationalRecoveryWorker(dispatcher,maxSteps:1);
        Check(await worker.RunPassAsync()==1 && (await Hold(rejectSell)).ReservedShares==0 && (await Hold(rejectSell)).Status==EquityReservationStatus.Released,"worker reconciles missing receipt and releases shares");
        Check(await worker.RunPassAsync()==0,"idle worker has no effects");
        var register = Guid.NewGuid(); await dispatcher.PrepareRegistrationAsync(register,book);
        Check((await dispatcher.DispatchAsync(register)).Record.Accepted?.Registered is not null,"authorized book registration");
        Check((await dispatcher.DispatchAsync(rejectBuyCommand)).Equals(decisions[0]),"rejection immutable even after registration");
        Console.WriteLine("PASS: definitive buy/sell rejection releases, unknown and unreconciled outcomes retain holds, replay and retry safe");
        await Prepare(dispatcher, seller.OwnerUserId,sellOneCommand,ExchangeWire.CreateOrder(session,instrument,sellOne,seller.Id,Side.Sell,149m,30));
        Check((await dispatcher.DispatchAsync(sellOneCommand)).Record.Accepted?.Submitted is not null,"first sell");
        await Prepare(dispatcher, seller.OwnerUserId,sellTwoCommand,ExchangeWire.CreateOrder(session,instrument,sellTwo,seller.Id,Side.Sell,149m,70));
        Check((await dispatcher.DispatchAsync(sellTwoCommand)).Record.Accepted?.Submitted is not null,"second sell");
        await Prepare(dispatcher, buyer.OwnerUserId,buyCommand,ExchangeWire.CreateOrder(session,instrument,buy,buyer.Id,Side.Buy,150m,40));
        var buyDecision = await dispatcher.DispatchAsync(buyCommand);
        Check(buyDecision.Record.Accepted?.Submitted?.Fills.Count==2,"two real FIFO fills");
        var rejectedCancel = Guid.NewGuid();
        await canceller.PrepareCancellationAsync(seller.OwnerUserId,rejectedCancel,sellOneCommand);
        Check((await canceller.DispatchAsync(rejectedCancel)).Record.Rejected?.RejectedCancel is not null,"fully filled order cancel rejected");
        await canceller.PrepareCancellationAsync(seller.OwnerUserId,cancelCommand,sellTwoCommand);
        for (long seq=3;seq<=7;seq++)
        {
            if(seq==6) await MustReject(()=>consumer.TestInterruptAfterEffectsAsync(),"Test interruption after effects.");
            Check((await consumer.ProcessNextAsync()).LastCommandSequence==seq,"ordered mixed delivery "+seq);
        }
        var dispatchWorker=new OperationalRecoveryWorker(dispatcher,resumePreparedTestCommands:true,maxSteps:1);
        Check(await dispatchWorker.RunPassAsync()==1,"worker dispatches prepared cancel");
        Check((await client.GetCommandReceiptAsync(cancelCommand))?.Record.Accepted?.Cancelled is not null,"remaining sell cancelled");
        Check(await dispatchWorker.RunPassAsync()==1 && await dispatchWorker.RunPassAsync()==0,"worker applies cancellation then idles");
        Check((await Hold(sellOne)).Status==EquityReservationStatus.Filled,"rejected cancellation does not release filled reservation");
        Check((await Hold(sellTwo)).Status==EquityReservationStatus.Released && (await Hold(sellTwo)).FilledQuantity==10,"partial cancellation releases only remainder");
        await CheckAccounting(94040m,105960m,40,60,2,5);
        Check(await Cursor(epoch)==8,"old epoch checkpoint");
        await using (var conn=new NpgsqlConnection(raw))
        {
            await conn.OpenAsync();
            await using var q=new NpgsqlCommand("SELECT qd_exchange_v4.assert_retirement_ready(@epoch,8::bigint)",conn);
            q.Parameters.AddWithValue("epoch",epoch); await q.ExecuteNonQueryAsync();
        }
        using (var host=MakeHost(client, server.Port))
        {
            await host.StartAsync();
            try {
                var hosted=host.Services.GetRequiredService<OperationalHostedRecovery>();
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                while(hosted.Health.State!="Running") {
                    Check(hosted.Health.State!="Faulted","v2 host recovery running");
                    await Task.Delay(50,timeout.Token);
                }
                Check((await host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync()).Status==HealthStatus.Healthy,"v2 host ready");
                if (apiComposition) await ApiCompositionSmoke.VerifyHttpAsync(host, enabled: true);
            } finally { await host.StopAsync(); }
        }
        Console.WriteLine("PASS: schema v2 financial dispatch, recovery, drained terminal reservations and hosted recovery");
    }
    // Offline fixture only: all cooperating writers are stopped. Verify an actual
    // copied journal with the existing native verifier, not fabricated archive metadata.
    var archive=Path.Combine(directory,"retired.v4");
    var tlsDirectory=Environment.GetEnvironmentVariable("QD_TEST_MTLS_DIRECTORY");
    var hash="";
    if(tlsDirectory is null)
    {
    using (var source=new FileStream(journal,FileMode.Open,FileAccess.Read,FileShare.None))
    using (var dest=new FileStream(archive,FileMode.CreateNew,FileAccess.Write,FileShare.None))
    { source.CopyTo(dest); dest.Flush(true); }
    hash=Hash(archive); Check(hash==Hash(journal),"archive equality");
    var psi=new ProcessStartInfo(Path.GetFullPath(args[3])){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
    psi.ArgumentList.Add(archive);psi.ArgumentList.Add(epoch.ToString("D"));psi.ArgumentList.Add("8");
    using(var verifier=Process.Start(psi)??throw new InvalidOperationException("Verifier failed to start"))
    {
        var output=await verifier.StandardOutput.ReadToEndAsync();
        await verifier.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Check(verifier.ExitCode==0 && output.Trim()=="VERIFIED V4 DRAINED 8" && Hash(archive)==hash,"native archive proof");
    }
    }
    var successor=Guid.NewGuid(); var nextJournal=Path.Combine(directory,"successor");
    await using(var server=await DevServer.Start(Path.GetFullPath(args[0]),"--create-dev-journal",nextJournal,successor))
    {
        var client=server.Client; var flow=new OperationalTradingFlow(client,options,2);
        var status=await client.GetStatusAsync();
        Check(status.HighWatermark==0,"empty successor");
        await MustDbReject(()=>flow.ProcessNextAsync()); // not active yet
        if(tlsDirectory is not null)
        {
            Task<RotationResult> Rotate(string source,string destination,Guid newEpoch) => AuthenticatedJournalRotation.RotateTestAsync(raw,source,epoch,8,destination,args[0],args[3],tlsDirectory,server.Port,newEpoch);
            // The coordinator must fail before writing an archive if a cooperating host owns the lease.
            await using(var held=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(raw){Pooling=false}.ConnectionString))
            {
                await held.OpenAsync();
                await using var lockQ=new NpgsqlCommand("SELECT pg_advisory_lock(6061204::bigint)",held);
                await lockQ.ExecuteNonQueryAsync();
                await MustReject(()=>Rotate(journal,archive,successor),"Operational host or flow still owns lease.");
            }
            Check(!File.Exists(archive) && await Cursor(epoch)==8,"busy lease cannot archive or rotate");
            try { await Rotate(journal,archive,Guid.NewGuid()); throw new Exception("Expected successor epoch mismatch"); }
            catch(InvalidDataException) { }
            Check(!File.Exists(archive) && await Cursor(epoch)==8,"wrong authenticated successor cannot rotate");
            // A valid drained journal with the same epoch/head is not enough. Its decisions must match SQL.
            var wrongJournal=Path.Combine(directory,"wrong-history");
            await using(var wrong=await DevServer.Start(Path.GetFullPath(args[0]),"--create-dev-journal",wrongJournal,epoch))
            {
                for(var i=0;i<8;i++)
                    Check((await wrong.Client.RegisterBookAsync(Guid.NewGuid(),new BookKey{SessionId=Guid.NewGuid().ToString("D"),InstrumentId="WRONG-HISTORY"})).Record.Accepted?.Registered is not null,"alternate drained history");
            }
            var wrongArchive=Path.Combine(directory,"wrong-history-archive.v4");
            try { await Rotate(wrongJournal,wrongArchive,successor); throw new Exception("Expected receipt mismatch"); }
            catch(InvalidDataException e) when(e.Message=="Archived decision differs from PostgreSQL.") { }
            Check(File.Exists(wrongArchive) && await Cursor(epoch)==8 && (await client.GetStatusAsync()).HighWatermark==0,"different history cannot rotate");
            var result=await Rotate(journal,archive,successor);
            hash=result.ArchiveSha256;
            Check(result.RetiredEpoch==epoch && result.RetiredHead==8 && result.ActiveEpoch==successor && Hash(archive)==hash && Hash(journal)==hash,"authenticated rotation result");
            Console.WriteLine("PASS: authenticated archive replay matches SQL decisions, lease and wrong-history fencing, verified successor activation");
        }
        else
        await using(var conn=new NpgsqlConnection(raw))
        {
            await conn.OpenAsync(); await using var tx=await conn.BeginTransactionAsync();
            await using var q=new NpgsqlCommand("SELECT qd_exchange_v4.retire_and_activate_epoch(@old,8::bigint,0::bigint,@hash,@new,@format,@healthy,@head)",conn,tx);
            q.Parameters.AddWithValue("old",epoch);q.Parameters.AddWithValue("hash",hash);q.Parameters.AddWithValue("new",successor);
            q.Parameters.AddWithValue("format",checked((int)status.JournalFormat));q.Parameters.AddWithValue("healthy",status.Healthy);q.Parameters.AddWithValue("head",status.HighWatermark);
            await q.ExecuteNonQueryAsync();await tx.CommitAsync();
        }
        Check(await Cursor(epoch)==8 && await Cursor(successor)==0,"per epoch cursors");
        await CheckAccounting(94040m,105960m,40,60,2,5);
        await using(var stale=await DevServer.Start(Path.GetFullPath(args[0]),"--open-dev-journal",journal,epoch))
        {
            Check((await stale.Client.GetCommandReceiptAsync(buyCommand))?.Record.Accepted?.Submitted?.Fills.Count==2,"retired receipt readable");
            await MustDbReject(()=>new OperationalTradingFlow(stale.Client,options,2).ProcessNextAsync());
            using var oldHost=MakeHost(stale.Client, stale.Port);
            await MustDbReject(()=>oldHost.StartAsync());
            Check(oldHost.Services.GetRequiredService<OperationalHostedRecovery>().Health.State=="Faulted","old host fenced");
            Check((await stale.Client.GetStatusAsync()).HighWatermark==8,"stale engine unchanged");
        }
        await MustReject(()=>flow.DispatchAsync(buyCommand),"Command not ready for dispatch.");
        await MustReject(()=>flow.PrepareRegistrationAsync(buyCommand,book),"Conflicting durable intent.");
        await using(var conn=new NpgsqlConnection(raw))
        {
            await conn.OpenAsync();await using var tx=await conn.BeginTransactionAsync();
            var store=new OperationalCommandStore(conn,tx,2);
            var historical=await store.ReadAsync(buyCommand);
            Check(historical.Epoch==epoch && historical.Sequence==6 && historical.Phase=="accepted","historical decision retained");
            await MustReject(()=>store.MarkReservationConfirmedAsync(buyCommand),"Command requires active journal epoch.");
            await tx.CommitAsync();
        }
        Check((await client.GetStatusAsync()).HighWatermark==0,"no successor effects from retired IDs");
        var reg=Guid.NewGuid(); await flow.PrepareRegistrationAsync(reg,book);
        Check(OutcomeWire.Sequence((await flow.DispatchAsync(reg)).Record)==1,"successor sequence begins at one");
        var sellId=Guid.NewGuid(); var buyId=Guid.NewGuid();var sc=Guid.NewGuid();var bc=Guid.NewGuid();
        await Prepare(flow,buyer.OwnerUserId,sc,ExchangeWire.CreateOrder(session,instrument,sellId,buyer.Id,Side.Sell,150m,5));
        await flow.DispatchAsync(sc);
        await Prepare(flow,seller.OwnerUserId,bc,ExchangeWire.CreateOrder(session,instrument,buyId,seller.Id,Side.Buy,150m,5));
        Check((await flow.DispatchAsync(bc)).Record.Accepted?.Submitted?.Fills.Count==1,"successor real fill");
        var recovery=new OperationalRecoveryWorker(flow);
        Check(await recovery.RunPassAsync()==3 && await recovery.RunPassAsync()==0,"successor recovered");
        Check(await Cursor(epoch)==8 && await Cursor(successor)==3,"old cursor immutable and new cursor advanced");
        await CheckAccounting(94790m,105210m,35,65,3,7);
        Check(Hash(archive)==hash,"archive retained unchanged");
        Console.WriteLine("PASS: verified real archive, atomic test retirement, retired engine/command fencing, successor trading and cash/share conservation");
    }
    Console.WriteLine("M06 MULTI-EPOCH CSHARP INTEGRATION SMOKE PASSED");
}
finally
{
    try
    {
        await using var db = new QuantDeskDbContext(options);
        // Only remove the isolated schema created by this run. Never adopt or drop a pre-existing schema.
        if (schemaReady) await db.Database.ExecuteSqlRawAsync("DROP SCHEMA qd_exchange_v4 CASCADE");
        if (provisioned)
        {
            foreach (var a in new[] { buyer, seller })
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM equity_trade_settlements WHERE buyer_account_id = {a.Id} OR seller_account_id = {a.Id}");
            foreach (var a in new[] { buyer, seller })
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM equity_order_reservations WHERE account_id = {a.Id}");
            foreach (var a in new[] { buyer, seller })
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM comptes_trading WHERE \"Id\" = {a.Id}");
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id = {a.OwnerUserId}");
            }
        }
    }
    finally { Directory.Delete(directory, recursive: true); }
}

IHost MakeHost(OutcomeExchangeClient client, int port, bool enabled = true, bool resume = false)
{
    if (apiComposition) return ApiCompositionSmoke.Create(raw, port, client.JournalEpoch, enabled);
    var builder = Host.CreateApplicationBuilder();
    builder.Services.AddOperationalRecoveryCandidate(client, raw, enabled, resume, schemaVersion: 2);
    builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
    return builder.Build();
}

static Task Prepare(OperationalTradingFlow flow, Guid owner,Guid command,EquityLimitOrder order) => flow.PrepareSubmissionAsync(owner,command,order,"isolated-smoke-admission","fixture-only");
async Task<EquityOrderReservation> Hold(Guid id)
{
    await using var db = new QuantDeskDbContext(options);
    return await db.EquityOrderReservations.AsNoTracking().SingleAsync(r=>r.OrderId==id);
}
async Task<long> Cursor(Guid targetEpoch)
{
    await using var conn=new NpgsqlConnection(raw);await conn.OpenAsync();
    await using var q=new NpgsqlCommand("SELECT last_command_sequence FROM qd_exchange_v4.journal_binding WHERE journal_epoch=@epoch",conn);
    q.Parameters.AddWithValue("epoch",targetEpoch);return (long)(await q.ExecuteScalarAsync())!;
}
async Task CheckAccounting(decimal buyerCash,decimal sellerCash,long buyerShares,long sellerShares,int fills,int holds)
{
    await using var db=new QuantDeskDbContext(options);
    var b=await db.ComptesTrading.AsNoTracking().SingleAsync(a=>a.Id==buyer.Id);
    var s=await db.ComptesTrading.AsNoTracking().SingleAsync(a=>a.Id==seller.Id);
    Check(b.CashBalance==buyerCash && s.CashBalance==sellerCash,"cash conservation");
    Check(await db.PositionsAction.Where(p=>p.CompteTradingId==b.Id && p.InstrumentId==instrument).Select(p=>p.Quantity).SingleAsync()==buyerShares,"buyer shares");
    Check(await db.PositionsAction.Where(p=>p.CompteTradingId==s.Id && p.InstrumentId==instrument).Select(p=>p.Quantity).SingleAsync()==sellerShares,"seller shares");
    Check(await db.EquitySettlements.CountAsync(e=>(e.BuyerAccountId==b.Id && e.SellerAccountId==s.Id)||(e.BuyerAccountId==s.Id && e.SellerAccountId==b.Id))==fills,"settlement receipts");
    Check(await db.CashJournal.CountAsync(j=>j.CompteTradingId==b.Id || j.CompteTradingId==s.Id)==2+2*fills,"cash ledger count");
    var rs=await db.EquityOrderReservations.AsNoTracking().Where(r=>r.AccountId==b.Id || r.AccountId==s.Id).ToListAsync();
    Check(rs.Count==holds && rs.All(r=>(r.Status is EquityReservationStatus.Filled or EquityReservationStatus.Released) && r.ReservedCash==0 && r.ReservedShares==0),"terminal reservations");
}
static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
static async Task MustDbReject(Func<Task> action)
{
    try { await action(); } catch(PostgresException e) when(e.SqlState=="23514") { return; }
    throw new InvalidOperationException("Expected database epoch fence");
}
static void Check(bool condition, string label) { if (!condition) throw new InvalidOperationException("FAIL: " + label); }
static async Task MustReject(Func<Task> action, string message)
{
    try { await action(); }
    catch (InvalidOperationException e) when (e.Message == message) { return; }
    throw new Exception("Expected rejection: " + message);
}
sealed class DevServer : IAsyncDisposable
{
    private readonly Process process;
    public OutcomeExchangeClient Client {get;}
    public int Port {get;}
    private DevServer(Process p,int port,Guid epoch,string? tls){process=p;Port=port;Client=tls is null?new(port,epoch):new(OutcomeTlsOptions.FromDirectory(tls),port,epoch);}
    public static async Task<DevServer> Start(string exe,string mode,string file,Guid epoch)
    {
        var s=new ProcessStartInfo(exe){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
        var tls=Environment.GetEnvironmentVariable("QD_TEST_MTLS_DIRECTORY");
        if(tls is not null && !Directory.Exists(tls))throw new InvalidOperationException("Missing requested TLS directory");
        s.ArgumentList.Add(tls is null?mode:mode.Replace("-dev-","-secure-"));s.ArgumentList.Add(file);s.ArgumentList.Add(epoch.ToString("D"));
        if(tls is not null)s.ArgumentList.Add(tls);
        var p=Process.Start(s)??throw new InvalidOperationException("Native server failed to start");
        try {
            var line=await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            var match=Regex.Match(line??"",tls is null?@"^DEV V2 ONLY: unencrypted exchange at 127\.0\.0\.1:(\d+); journal V4$":@"^MTLS V2 ONLY: authenticated exchange at 127\.0\.0\.1:(\d+); journal V4$");
            if(!match.Success||!int.TryParse(match.Groups[1].Value,out var port))throw new InvalidOperationException("Unexpected server startup: "+line);
            return new(p,port,epoch,tls);
        } catch {await Stop(p);throw;}
    }
    public async ValueTask DisposeAsync(){Client.Dispose();await Stop(process);}
    private static async Task Stop(Process p){try{if(!p.HasExited)p.Kill(entireProcessTree:true);await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}finally{p.Dispose();}}
}
