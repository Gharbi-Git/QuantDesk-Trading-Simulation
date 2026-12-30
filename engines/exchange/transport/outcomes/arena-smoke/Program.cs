using System.Diagnostics;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Grpc.Core;
using Grpc.Net.Client;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using W = QuantDesk.Contracts.V1.Exchange;
using V = QuantDesk.Contracts.V2.Exchange;
using A = QuantDesk.Contracts.V3.Arena;

if (args.Length != 2 || !File.Exists(args[0]) || !Directory.Exists(args[1])) throw new ArgumentException("Expected native executable and fresh temporary directory");
var exe = Path.GetFullPath(args[0]); var dir = Path.GetFullPath(args[1]);
if (Directory.EnumerateFileSystemEntries(dir).Any()) throw new InvalidOperationException("Use an empty temporary directory");
using var serverCa = Root("QuantDesk test server CA");
using var clientCa = Root("QuantDesk test client CA");
using var alienCa = Root("QuantDesk unrelated CA");
File.WriteAllText(Path.Combine(dir,"server-ca.pem"),serverCa.ExportCertificatePem());
File.WriteAllText(Path.Combine(dir,"client-ca.pem"),clientCa.ExportCertificatePem());
File.WriteAllText(Path.Combine(dir,"alien-ca.pem"),alienCa.ExportCertificatePem());
Leaf(dir,"server",serverCa,true,true);
Leaf(dir,"backend",clientCa,false,true);
// Same subject and issuing CA but different leaf/key: must fail the exact certificate allowlist.
Leaf(dir,"other",clientCa,false,true);
Leaf(dir,"alien",alienCa,false,true);
var tls=OutcomeTlsOptions.FromDirectory(dir);
var epoch=Guid.NewGuid(); var journal=Path.Combine(dir,"arena-journal");
var now=(DateTimeOffset.UtcNow.UtcTicks-DateTimeOffset.UnixEpoch.UtcTicks)/10;
var scope=new ArenaTransportScope(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),now-60_000_000,now+600_000_000);
var book=new W.BookKey{SessionId=scope.SessionId.ToString("D"),InstrumentId="ARENA-TEST"};
var buy=ExchangeWire.CreateOrder(scope.SessionId,book.InstrumentId,Guid.NewGuid(),scope.FirstAccountId,W.Side.Buy,150m,10);
var sell=ExchangeWire.CreateOrder(scope.SessionId,book.InstrumentId,Guid.NewGuid(),scope.SecondAccountId,W.Side.Sell,149m,20);
var fillId=Guid.NewGuid(); V.CommandReceipt filled;
await using(var server=await Server.Start(exe,"--create-secure-arena",journal,epoch,dir,scope))
{
    using var c=new ArenaExchangeClient(tls,server.Port,epoch,scope);
    Check((await c.GetStatusAsync()).HighWatermark==0,"fresh Arena scope");
    using(var legacy=new OutcomeExchangeClient(tls,server.Port,epoch))
        await Denied(()=>legacy.RegisterBookAsync(Guid.NewGuid(),book),"ordinary V2 service unavailable",StatusCode.Unimplemented);
    using(var plain=GrpcChannel.ForAddress($"http://127.0.0.1:{server.Port}"))
    {
        var raw=new A.ArenaExchangeService.ArenaExchangeServiceClient(plain);
        await Denied(async()=>{_ = await raw.RegisterBookAsync(new W.RegisterBookRequest{Identity=new W.CommandIdentity{ExpectedJournalEpoch=epoch.ToString("D"),CommandId=Guid.NewGuid().ToString("D")},Book=book},deadline:DateTime.UtcNow.AddSeconds(5));},"plaintext");
    }
    using(var root=X509Certificate2.CreateFromPem(File.ReadAllText(tls.ServerCaFile)))
    using(var handler=new SocketsHttpHandler{UseProxy=false,AllowAutoRedirect=false,SslOptions=new SslClientAuthenticationOptions{CertificateChainPolicy=Policy(root)}})
    using(var channel=GrpcChannel.ForAddress($"https://127.0.0.1:{server.Port}",new GrpcChannelOptions{HttpHandler=handler}))
    {
        var raw=new A.ArenaExchangeService.ArenaExchangeServiceClient(channel);
        await Denied(async()=>{_ = await raw.RegisterBookAsync(new W.RegisterBookRequest{Identity=new W.CommandIdentity{ExpectedJournalEpoch=epoch.ToString("D"),CommandId=Guid.NewGuid().ToString("D")},Book=book},deadline:DateTime.UtcNow.AddSeconds(5));},"missing client certificate");
    }
    using(var wrongCa=new ArenaExchangeClient(tls with{ServerCaFile=Path.Combine(dir,"alien-ca.pem")},server.Port,epoch,scope))
        await Denied(()=>wrongCa.RegisterBookAsync(Guid.NewGuid(),book),"untrusted server CA");
    using(var other=new ArenaExchangeClient(tls with{ClientCertificateFile=Path.Combine(dir,"other.pem"),ClientKeyFile=Path.Combine(dir,"other-key.pem")},server.Port,epoch,scope))
        await Denied(()=>other.RegisterBookAsync(Guid.NewGuid(),book),"same CA unpinned client",StatusCode.PermissionDenied);
    using(var alien=new ArenaExchangeClient(tls with{ClientCertificateFile=Path.Combine(dir,"alien.pem"),ClientKeyFile=Path.Combine(dir,"alien-key.pem")},server.Port,epoch,scope))
        await Denied(()=>alien.RegisterBookAsync(Guid.NewGuid(),book),"untrusted client CA");
    using(var wrong=new ArenaExchangeClient(tls,server.Port,epoch,scope with{EndsAtMicros=scope.EndsAtMicros+1}))
    {
        bool refused=false;try{await wrong.RegisterBookAsync(Guid.NewGuid(),book);}catch(InvalidDataException){refused=true;}
        Check(refused,"wrong scope rejected before dispatch");
    }
    Check((await c.GetStatusAsync()).HighWatermark==0,"negative calls no effects");
    Check((await c.RegisterBookAsync(Guid.NewGuid(),book)).Record.Accepted?.Registered is not null,"register");
    Check((await c.SubmitOrderAsync(Guid.NewGuid(),sell)).Record.Accepted?.Submitted is not null,"sell");
    filled=await c.SubmitOrderAsync(fillId,buy);
    Check(filled.Record.Accepted.Submitted.Fills.Single().Quantity==10,"matching over authenticated Arena RPC");
    Check((await c.SubmitOrderAsync(fillId,buy)).Equals(filled),"retry");
    Check((await c.CancelOrderAsync(Guid.NewGuid(),book,Guid.Parse(sell.OrderId),scope.SecondAccountId)).Record.Accepted?.Cancelled is not null,"cancel");
    Check((await c.GetDeliveryBatchAsync(0)).Records.Count==4,"complete delivery");
    await Denied(()=>c.SealAsync(),"seal before expiry",StatusCode.FailedPrecondition);
}
await using(var server=await Server.Start(exe,"--open-secure-arena",journal,epoch,dir,scope))
{
    using var c=new ArenaExchangeClient(tls,server.Port,epoch,scope);
    Check((await c.GetCommandReceiptAsync(fillId))?.Equals(filled)==true,"receipt recovered");
    Check((await c.GetStatusAsync()).HighWatermark==4,"restart no duplicate");
    using(var other=new ArenaExchangeClient(tls with{ClientCertificateFile=Path.Combine(dir,"other.pem"),ClientKeyFile=Path.Combine(dir,"other-key.pem")},server.Port,epoch,scope))
        await Denied(()=>other.FreezeAsync(),"unpinned freeze caller",StatusCode.PermissionDenied);
    var cutoff=await c.FreezeAsync();
    Check(cutoff>scope.StartsAtMicros && cutoff<scope.EndsAtMicros && await c.FreezeAsync()==cutoff,"durable early freeze");
    await Task.Delay(10);
    var blocked=await c.SubmitOrderAsync(Guid.NewGuid(),ExchangeWire.CreateOrder(scope.SessionId,book.InstrumentId,Guid.NewGuid(),scope.FirstAccountId,W.Side.Buy,150m,1));
    Check(blocked.Record.Rejected?.RejectedSubmit is not null,"early freeze prevents new trade");
    Check((await c.GetCommandReceiptAsync(fillId))?.Equals(filled)==true,"freeze preserves completed trade");
    var seal=await c.SealAsync();
    Check(seal.FrozenAtMicros==cutoff && seal.SealedAtMicros<scope.EndsAtMicros,"early native seal");
}
await using(var server=await Server.Start(exe,"--open-secure-arena",journal,epoch,dir,scope))
{
    using var c=new ArenaExchangeClient(tls,server.Port,epoch,scope);
    var cutoff=await c.FreezeAsync();var seal=await c.SealAsync();
    Check(seal.FrozenAtMicros==cutoff && cutoff<scope.EndsAtMicros && seal.HighWatermark==5,"early cutoff and seal recovered after restart");
    Console.WriteLine("PASS: authenticated early freeze, seal and native restart recovery");
}
// Use an already expired window, without sleeping or manipulating the system clock.
var expired=scope with{StartsAtMicros=now-120_000_000,EndsAtMicros=now-60_000_000};
var lateEpoch=Guid.NewGuid();
var expiredPath=Path.Combine(dir,"expired-journal");
ArenaSeal sealedReceipt;
var expiredOrderId=Guid.NewGuid();
await using(var server=await Server.Start(exe,"--create-secure-arena",expiredPath,lateEpoch,dir,expired))
{
    using var c=new ArenaExchangeClient(tls,server.Port,lateEpoch,expired);
    await c.RegisterBookAsync(Guid.NewGuid(),book);
    var id=expiredOrderId;var result=await c.SubmitOrderAsync(id,buy);
    Check(result.Record.Rejected?.RejectedSubmit.Equals(buy)==true,"expired order durable rejection");
    Check((await c.SubmitOrderAsync(id,buy)).Equals(result),"late retry");
    Check((await c.GetDeliveryBatchAsync(0)).Records.Count==2,"late rejection persisted");
    sealedReceipt=await c.SealAsync();
    Check(sealedReceipt.HighWatermark==2&&sealedReceipt.SealedAtMicros>=expired.EndsAtMicros,"durable seal");
    Check(await c.SealAsync()==sealedReceipt,"seal retry");
    await Denied(()=>c.RegisterBookAsync(Guid.NewGuid(),book),"new registration after seal",StatusCode.FailedPrecondition);
    Check((await c.SubmitOrderAsync(id,buy)).Equals(result),"historical retry after seal");
}
await using(var server=await Server.Start(exe,"--open-secure-arena",expiredPath,lateEpoch,dir,expired))
{
    using var c=new ArenaExchangeClient(tls,server.Port,lateEpoch,expired);
    Check(await c.SealAsync()==sealedReceipt,"durable seal survives restart");
    Check((await c.GetStatusAsync()).OpenOrders==0 && (await c.GetCommandReceiptAsync(expiredOrderId)) is not null,"sealed journal remains readable");
    await Denied(()=>c.SubmitOrderAsync(Guid.NewGuid(),buy),"new submit after restart",StatusCode.FailedPrecondition);
    using var other=new ArenaExchangeClient(tls with{ClientCertificateFile=Path.Combine(dir,"other.pem"),ClientKeyFile=Path.Combine(dir,"other-key.pem")},server.Port,lateEpoch,expired);
    await Denied(()=>other.SealAsync(),"unpinned seal caller",StatusCode.PermissionDenied);
}
// Fresh isolated maker-enabled transport journal; no database reservations here.
var makerScope = scope with { LiquidityAccountId = Guid.NewGuid(), LiquidityInstrumentId = book.InstrumentId };
var makerEpoch = Guid.NewGuid(); var makerPath = Path.Combine(dir,"maker-journal");
var makerId = makerScope.LiquidityAccountId!.Value;
var makerAsk = ExchangeWire.CreateOrder(scope.SessionId,book.InstrumentId,Guid.NewGuid(),makerId,W.Side.Sell,149m,20);
var secondBuy = ExchangeWire.CreateOrder(scope.SessionId,book.InstrumentId,Guid.NewGuid(),scope.SecondAccountId,W.Side.Buy,150m,5);
var firstCommand=Guid.NewGuid(); V.CommandReceipt makerFill;
var expiredMakerId=Guid.NewGuid();
await using(var server=await Server.Start(exe,"--create-secure-arena-liquidity",makerPath,makerEpoch,dir,makerScope))
{
    using var client = new ArenaExchangeClient(tls,server.Port,makerEpoch,makerScope);
    Check((await client.GetStatusAsync()).ArenaJournalFormat==2,"Arena2 scope");
    using(var old = new ArenaExchangeClient(tls,server.Port,makerEpoch,scope))
    {
        bool refused=false;try{await old.GetStatusAsync();}catch(InvalidDataException){refused=true;}
        Check(refused,"Arena1 client scope cannot use Arena2");
    }
    using(var wrong = new ArenaExchangeClient(tls,server.Port,makerEpoch,makerScope with { LiquidityAccountId=Guid.NewGuid() }))
    {
        bool refused=false;try{await wrong.GetStatusAsync();}catch(InvalidDataException){refused=true;}
        Check(refused,"Wrong maker scope rejected");
    }
    await client.RegisterBookAsync(Guid.NewGuid(),book);
    await client.SubmitOrderAsync(Guid.NewGuid(),makerAsk);
    var depth=await client.GetBookDepthAsync();
    Check(depth.Asks.Length==1 && depth.Asks[0].Price==ExchangeWire.ToUsd(makerAsk.LimitPriceUnits) && depth.Asks[0].Quantity==makerAsk.Quantity,"Native book depth");
    var stale=makerAsk.Clone(); var staleId=expiredMakerId; stale.OrderId=staleId.ToString("D");
    var rejected=await client.ExpireSubmissionAsync(staleId,stale);
    Check(rejected.Record.Rejected?.RejectedSubmit.Equals(stale)==true && (await client.SubmitOrderAsync(staleId,stale)).Equals(rejected),"Stale quote durable rejection and same ID retry");
    makerFill=await client.SubmitOrderAsync(firstCommand,buy);
    var secondFill=await client.SubmitOrderAsync(Guid.NewGuid(),secondBuy);
    Check(makerFill.Record.Accepted.Submitted.Fills.Single().SellerAccountId==makerId.ToString("D") &&
        secondFill.Record.Accepted.Submitted.Fills.Single().SellerAccountId==makerId.ToString("D"),"Both players matched against maker");
    Check((await client.CancelOrderAsync(Guid.NewGuid(),book,Guid.Parse(makerAsk.OrderId),makerId)).Record.Accepted?.Cancelled is not null,"Maker cancellation");
    bool refusedBook=false;try{await client.RegisterBookAsync(Guid.NewGuid(),new W.BookKey{SessionId=book.SessionId,InstrumentId="OTHER"});}catch(ArgumentException){refusedBook=true;}
    Check(refusedBook && (await client.GetDeliveryBatchAsync(0)).HighWatermark==6,"Only funded instrument allowed");
}
await using(var server=await Server.Start(exe,"--open-secure-arena-liquidity",makerPath,makerEpoch,dir,makerScope))
{
    using var client=new ArenaExchangeClient(tls,server.Port,makerEpoch,makerScope);
    Check((await client.GetCommandReceiptAsync(firstCommand))?.Equals(makerFill)==true,"Arena2 maker fill replay");
    Check((await client.GetCommandReceiptAsync(expiredMakerId))?.Record.Rejected?.RejectedSubmit is not null,"Expired maker decision replay");
}
Console.WriteLine("M13 ARENA LIQUIDITY MTLS SCOPE SMOKE PASSED");
Console.WriteLine("M13 ARENA MTLS TRANSPORT SMOKE PASSED");

static X509ChainPolicy Policy(X509Certificate2 root)
{
    var p=new X509ChainPolicy{TrustMode=X509ChainTrustMode.CustomRootTrust,RevocationMode=X509RevocationMode.NoCheck,DisableCertificateDownloads=true};p.CustomTrustStore.Add(root);p.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));return p;
}
static X509Certificate2 Root(string name)
{
    using var key=RSA.Create(2048);
    var req=new CertificateRequest("CN="+name,key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true,false,0,true));
    req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign|X509KeyUsageFlags.CrlSign,true));
    req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey,false));
    return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10),DateTimeOffset.UtcNow.AddDays(2));
}
static void Leaf(string dir,string name,X509Certificate2 issuer,bool server,bool goodName)
{
    using var key=RSA.Create(2048);
    var req=new CertificateRequest(server?"CN=quantdesk-exchange":"CN=quantdesk-backend",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
    req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
    req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid(server?"1.3.6.1.5.5.7.3.1":"1.3.6.1.5.5.7.3.2")},true));
    req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey,false));
    if(server){var san=new SubjectAlternativeNameBuilder();san.AddIpAddress(System.Net.IPAddress.Parse(goodName?"127.0.0.1":"127.0.0.2"));req.CertificateExtensions.Add(san.Build());}
    var serial=RandomNumberGenerator.GetBytes(16);serial[0]&=0x7f;serial[15]|=1;
    using var cert=req.Create(issuer,DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddHours(12),serial);
    File.WriteAllText(Path.Combine(dir,name+".pem"),cert.ExportCertificatePem()+"\n");
    File.WriteAllText(Path.Combine(dir,name+"-key.pem"),key.ExportPkcs8PrivateKeyPem()+"\n");
}
static void Check(bool b,string label){if(!b)throw new InvalidOperationException("FAIL: "+label);}
static async Task Denied(Func<Task> call,string label,StatusCode? expected=null)
{
    try{await call();}
    catch(RpcException e) when(expected is not null?e.StatusCode==expected.Value:e.StatusCode is StatusCode.Unavailable or StatusCode.Internal or StatusCode.Unauthenticated or StatusCode.PermissionDenied){return;}
    throw new InvalidOperationException("Unauthorized RPC was not rejected as expected: "+label);
}
sealed class Server : IAsyncDisposable
{
    private readonly Process process;
    public int Port {get;}
    private Server(Process p,int port){process=p;Port=port;}
    public static ProcessStartInfo Info(string exe,string mode,string journal,Guid epoch,string dir,ArenaTransportScope scope)
    {
        var s=new ProcessStartInfo(exe){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
        foreach(var a in new[]{mode,journal,epoch.ToString("D"),dir,scope.SessionId.ToString("D"),scope.FirstAccountId.ToString("D"),scope.SecondAccountId.ToString("D"),scope.StartsAtMicros.ToString(System.Globalization.CultureInfo.InvariantCulture),scope.EndsAtMicros.ToString(System.Globalization.CultureInfo.InvariantCulture)})s.ArgumentList.Add(a);
        if(scope.LiquidityAccountId is Guid maker){s.ArgumentList.Add(maker.ToString("D"));s.ArgumentList.Add(scope.LiquidityInstrumentId!);}
        return s;
    }
    public static async Task<Server> Start(string exe,string mode,string journal,Guid epoch,string dir,ArenaTransportScope scope)
    {
        var p=Process.Start(Info(exe,mode,journal,epoch,dir,scope))??throw new Exception("start failed");
        try{var line=await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));var m=Regex.Match(line??"",@"^MTLS ARENA ONLY: authenticated exchange at 127\.0\.0\.1:(\d+); journal Arena"+(scope.LiquidityAccountId.HasValue?"2":"1")+"$");if(!m.Success||!int.TryParse(m.Groups[1].Value,out var port))throw new InvalidOperationException("Unexpected secure startup: "+line);return new(p,port);}
        catch{await Stop(p);throw;}
    }
    public async ValueTask DisposeAsync()=>await Stop(process);
    private static async Task Stop(Process p){try{if(!p.HasExited)p.Kill(true);await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}finally{p.Dispose();}}
}
