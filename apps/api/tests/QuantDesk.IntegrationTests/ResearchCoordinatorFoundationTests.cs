using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;
using Xunit;

namespace QuantDesk.IntegrationTests;

[CollectionDefinition("Research execution coordinator database", DisableParallelization = true)]
public sealed class ResearchExecutionCoordinatorDatabaseCollection { }

[Collection("Research execution coordinator database")]
public sealed class ResearchCoordinatorFoundationTests
{
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Current;
    }
    private static async Task<QuantDeskDbContext> OpenAsync()
    {
        var db = M03PostgreSqlTestDatabase.CreateContext();
        try { await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
    private static JsonElement Body(ExecutionReply r) => JsonSerializer.SerializeToElement(r.Body, ExecutionWire.Json);
    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

    [Fact]
    public async Task RegisteredWorkerHealthIsAuthenticatedAndNeverGrantsDispatch()
    {
        var worker = "health-" + Guid.NewGuid().ToString("N");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using (var db = await OpenAsync())
        {
            db.ResearchExecutionWorkers.Add(ResearchExecutionWorker.Register(worker, worker, Hash(token), 1));
            await db.SaveChangesAsync();
        }
        try
        {
            await using var fixture = await M03ResearchHttpFixture.CreateAsync();
            using var client = fixture.CreateClient(null, null);
            async Task<HttpResponseMessage> Send(string bearer, string workerId, string operation = "health")
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/worker-adapter");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                request.Content = new StringContent(JsonSerializer.Serialize(new { protocol = "qd-local-worker-v1", operation, requestId = "health-1", payload = new { workerId } }), Encoding.UTF8, "application/json");
                return await client.SendAsync(request);
            }
            using (var accepted = await Send(token, worker))
            {
                Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
                using var body = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
                Assert.False(body.RootElement.GetProperty("ready").GetBoolean());
                Assert.Equal(worker, body.RootElement.GetProperty("workerId").GetString());
                Assert.Equal("health-1", body.RootElement.GetProperty("requestId").GetString());
            }
            using (var invalid = await Send(new string('x', 64), worker)) Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
            using (var foreign = await Send(token, worker + "-other")) Assert.Equal(HttpStatusCode.Unauthorized, foreign.StatusCode);
            using (var claim = await Send(token, worker, "claim")) Assert.Equal(HttpStatusCode.ServiceUnavailable, claim.StatusCode);
            await using (var db = await OpenAsync())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE research_execution_workers SET enabled = false WHERE id = {worker}");
            }
            using (var revoked = await Send(token, worker)) Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        }
        finally
        {
            await using var db = await OpenAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_workers WHERE id = {worker}");
        }
    }

    [Fact]
    public async Task ConcurrentClaimsLeaseReplayCancellationAndFencingRetainCapacity()
    {
        var now = DateTimeOffset.UtcNow;
        var clock = new TestClock(now);
        var owner = Guid.NewGuid();
        var tag = owner.ToString("N");
        var worker = "coord-" + tag;
        var digest = "sha256:" + Hash(tag);
        Guid projectId, revisionId;
        await using (var db = await OpenAsync())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var user = new Utilisateur { Id = owner, KeycloakSubject = "p9b-" + tag, Username = "p9b_" + tag, Email = tag + "@example.invalid", CreatedAtUtc = now.UtcDateTime };
            user.UpdateDisplayName("P9B Coordinator Test");
            db.Utilisateurs.Add(user); await db.SaveChangesAsync();
            var project = ResearchProject.Create(owner, "Coordinator test", ResearchProjectTemplate.Blank, now.UtcDateTime);
            db.ResearchProjects.Add(project); await db.SaveChangesAsync();
            var workspace = WorkspaceSnapshot.Create(new[] { WorkspaceNode.CreateFile("main", null, "main.py", "print(42)") });
            var archive = new ZipSourceArchiveWriter().Create(project.Id, workspace, now.UtcDateTime);
            db.SourceArchives.Add(archive); await db.SaveChangesAsync();
            var revision = project.CreateNextRevision(null, archive, now.UtcDateTime);
            db.WorkspaceRevisions.Add(revision);
            db.ResearchExecutionWorkers.Add(ResearchExecutionWorker.Register(worker, worker, Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))), 2));
            await db.SaveChangesAsync(); await tx.CommitAsync();
            projectId = project.Id; revisionId = revision.Id;
        }
        ResearchExecutionService Service(QuantDeskDbContext db) => new(db, new ZipSourceArchiveReader(), clock,
            new[] { new ApprovedExecutionEnvironment("python-default", "test-only", "fixture-1", digest, "3.12.0") });
        async Task<ResearchCoordinatorStore.ClaimDisposition> Claim(string request, int slots = 2)
        {
            await using var db = await OpenAsync();
            return await new ResearchCoordinatorStore(db, clock).ClaimForAcceptanceAsync(worker, request, slots, new[] { digest }, default);
        }
        async Task<ResearchCoordinatorStore.LeaseDisposition?> Renew(string request, Guid executionId, Guid attemptId, long fence = 1)
        {
            await using var db = await OpenAsync();
            return await new ResearchCoordinatorStore(db, clock).RenewForAcceptanceAsync(worker, request, executionId, attemptId, fence, default);
        }
        try
        {
            var intent = new ExecutionIntent(projectId, revisionId, "main", null, null);
            await using (var db = await OpenAsync())
            {
                Assert.Equal(202, (await Service(db).SubmitAsync(owner, intent, "first", default)).Status);
            }
            await using (var db = await OpenAsync())
            {
                Assert.Equal(202, (await Service(db).SubmitAsync(owner, intent, "second", default)).Status);
            }
            var claims = await Task.WhenAll(Claim("claim-a"), Claim("claim-b"));
            var claimed = Assert.Single(claims, x => x.AttemptId.HasValue);
            Assert.Single(claims, x => !x.AttemptId.HasValue);
            var execution = claimed.ExecutionId!.Value; var attempt = claimed.AttemptId!.Value;
            var winningRequest = claims[0].AttemptId.HasValue ? "claim-a" : "claim-b";
            var replay = await Claim(winningRequest);
            Assert.True(replay.Replay); Assert.Equal(attempt, replay.AttemptId!.Value);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Claim(winningRequest, 1));
            clock.Current = now.AddSeconds(5);
            var first = await Renew("renew-1", execution, attempt);
            Assert.NotNull(first); Assert.Equal("RUN_ALLOWED", first!.Directive);
            clock.Current = now.AddSeconds(6);
            var renewalReplay = await Renew("renew-1", execution, attempt);
            Assert.NotNull(renewalReplay); Assert.Equal(first!.ExpiresAtUtc, renewalReplay!.ExpiresAtUtc);
            await using (var db = await OpenAsync())
            {
                var cancelled = Body(await Service(db).CancelAsync(owner, execution, default));
                Assert.Equal("STOPPING", cancelled.GetProperty("state").GetString());
                Assert.Equal("USER_CANCELLED", cancelled.GetProperty("stopReason").GetString());
                Assert.Equal(409, (await Service(db).ResultAsync(owner, execution, default)).Status);
            }
            Assert.Null(await Renew("renew-1", execution, attempt)); // old run directive must not revive
            var stopping = await Renew("renew-2", execution, attempt);
            Assert.NotNull(stopping); Assert.Equal("STOP_ONLY", stopping!.Directive);
            clock.Current = now.AddSeconds(25);
            Assert.Null(await Renew("renew-late", execution, attempt));
            Assert.Null(await Renew("renew-stale", execution, attempt, 1));
            Assert.Null((await Claim("claim-after-fence")).AttemptId);
            await using (var db = await OpenAsync())
            {
                var a = await db.ResearchExecutionAttempts.SingleAsync(x => x.Id == attempt);
                Assert.True(a.Quarantined); Assert.Equal(2, a.FenceGeneration);
                var status = Body(await Service(db).GetAsync(owner, execution, default));
                Assert.Equal("RECONCILING", status.GetProperty("state").GetString());
                Assert.Equal("USER_CANCELLED", status.GetProperty("stopReason").GetString());
                Assert.Equal(409, (await Service(db).ResultAsync(owner, execution, default)).Status);
                var page = Body(await Service(db).EventsAsync(owner, execution, 0, 100, default));
                Assert.Equal(4, page.GetProperty("events").GetArrayLength());
                Assert.Equal("RECONCILING", page.GetProperty("events")[3].GetProperty("payload").GetProperty("state").GetString());
            }
        }
        finally
        {
            // Only the synthetic test data, in the explicitly guarded test DB.
            await using var db = await OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_renewal_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_claim_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_attempts WHERE worker_id = {worker} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_events WHERE execution_id IN (SELECT id FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_workers WHERE id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE research_projects SET current_revision_id = NULL, current_revision_number = 0 WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM workspace_revisions WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM source_archives WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_projects WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id = {owner}");
            await tx.CommitAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrivateDeliveryIsDurableOrderedAndNeverPublishesUnverifiedResult(bool uncertain)
    {
        var now = DateTimeOffset.UtcNow;
        var clock = new TestClock(now);
        var owner = Guid.NewGuid(); var tag = owner.ToString("N"); var worker = "evidence-"+tag;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var digest = "sha256:"+Hash(tag); Guid projectId, revisionId; string archiveDigest;
        await using (var db = await OpenAsync())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var user = new Utilisateur { Id = owner, KeycloakSubject = "evidence-"+tag, Username = "evidence_"+tag, Email = tag+"@example.invalid", CreatedAtUtc = now.UtcDateTime };
            user.UpdateDisplayName("Evidence intake test"); db.Utilisateurs.Add(user); await db.SaveChangesAsync();
            var project = ResearchProject.Create(owner,"Evidence intake test",ResearchProjectTemplate.Blank,now.UtcDateTime);
            db.ResearchProjects.Add(project); await db.SaveChangesAsync();
            var workspace = WorkspaceSnapshot.Create(new[] { WorkspaceNode.CreateFile("main",null,"main.py","print(42)") });
            var archive = new ZipSourceArchiveWriter().Create(project.Id,workspace,now.UtcDateTime);
            db.SourceArchives.Add(archive); await db.SaveChangesAsync();
            var revision = project.CreateNextRevision(null,archive,now.UtcDateTime); db.WorkspaceRevisions.Add(revision);
            db.ResearchExecutionWorkers.Add(ResearchExecutionWorker.Register(worker,worker,Hash(token),1));
            await db.SaveChangesAsync(); await tx.CommitAsync();
            projectId = project.Id; revisionId = revision.Id; archiveDigest = archive.Digest;
        }
        ResearchExecutionService Service(QuantDeskDbContext db) => new(db,new ZipSourceArchiveReader(),clock,
            new[] { new ApprovedExecutionEnvironment("python-default","test-only","fixture-1",digest,"3.12.0") });
        WorkerDeliveryRequest Request(string operation,string id,object payload) => WorkerPrivateProtocol.Parse(JsonSerializer.SerializeToUtf8Bytes(
            new { protocol = "qd-local-worker-v1",operation,requestId = id,payload },ExecutionWire.Json));
        async Task<ExecutionReply> Receive(WorkerDeliveryRequest request,string? credential = null)
        {
            await using var db = await OpenAsync();
            return await new ResearchWorkerDeliveryIntake(db,clock).ReceiveAsync(request,credential ?? token,default);
        }
        try
        {
            await using (var db = await OpenAsync()) Assert.Equal(202,(await Service(db).SubmitAsync(owner,new(projectId,revisionId,"main",null,null),"evidence-intent",default)).Status);
            ResearchCoordinatorStore.ClaimDisposition claim;
            await using (var db = await OpenAsync()) claim = await new ResearchCoordinatorStore(db,clock).ClaimForAcceptanceAsync(worker,"claim-evidence",1,new[] { digest },default);
            var execution = claim.ExecutionId!.Value; var attempt = claim.AttemptId!.Value;
            var key = new WorkerAttemptKey(execution.ToString("D"),attempt.ToString("D"),worker,1);
            var record = new WorkerSourceRecord(key,owner.ToString("D"),revisionId.ToString("D"),archiveDigest,digest,"main","main.py");
            WorkerDeliveryRequest Chunk(int sequence,string text)
            {
                var id = "w-"+Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(key,ExecutionWire.Json)))+"-"+sequence;
                var report = new { contractVersion = "1.0", executionId = key.ExecutionId, attemptId = key.AttemptId, fenceGeneration = 1,
                    reportId = id, reportSequence = sequence, type = "STDOUT", payload = new { text } };
                return Request("outputReport",id,new { key,report });
            }
            var first = Chunk(1,"42\n");
            Assert.Equal(401,(await Receive(first,new string('x',64))).Status);
            Assert.Equal(409,(await Receive(Chunk(2,"gap"))).Status);
            if (!uncertain)
            {
                var accepted = await Receive(first); Assert.Equal(200,accepted.Status); Assert.True(Body(accepted).GetProperty("accepted").GetBoolean());
                Assert.Equal(200,(await Receive(first)).Status);
                Assert.Equal(409,(await Receive(Chunk(1,"different"))).Status);
            }
            var evidence = new WorkerNativeEvidence(record,uncertain ? "ReconciliationRequired" : "Succeeded",null,null,null,0,false,true,null,
                !uncertain,!uncertain,uncertain,uncertain ? "Unavailable" : "Complete",uncertain ? "" : "42\n","",uncertain ? 0 : 3,uncertain ? 0 : 3,
                1000,1234,uncertain ? 0 : 3,0,uncertain ? 0 : 3,0,null,"sha256:"+Hash("image"));
            if (!uncertain) evidence = evidence with { CleanupObservation = new(1,"OWNED_RESOURCES_REMOVED",now.ToUnixTimeSeconds(),0) };
            var op = uncertain ? "reconciliationRequired" : "result";
            var request = Request(op,"delivery-1",evidence);
            var substituted = Request(op,"delivery-substitution",evidence with { Record = record with { RevisionId = Guid.NewGuid().ToString("D") } });
            Assert.Equal(409,(await Receive(substituted)).Status);
            if (!uncertain)
                Assert.Equal(409,(await Receive(Request(op,"delivery-mismatch",evidence with { Stdout = "41\n" }))).Status);
            Assert.Equal(uncertain ? 200 : 503,(await Receive(request)).Status);
            Assert.Equal(uncertain ? 200 : 503,(await Receive(request)).Status);
            Assert.Equal(409,(await Receive(Request(op,"delivery-1",evidence with { CpuUsageUsec = 2000 }))).Status);
            Assert.Equal(409,(await Receive(Chunk(2,"late"))).Status);
            if (!uncertain) Assert.Equal(200,(await Receive(first)).Status); // accepted prefix replay after fence
            await using (var db = await OpenAsync())
            {
                var stored = await db.ResearchWorkerDeliveries.AsNoTracking().Where(x => x.AttemptId == attempt).ToListAsync();
                Assert.Equal(uncertain ? 1 : 2,stored.Count);
                var result = Assert.Single(stored,x => x.Operation == op);
                Assert.Equal(uncertain,result.Acknowledged);
                Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(result.Payload)),result.PayloadSha256);
                var a = await db.ResearchExecutionAttempts.SingleAsync(x => x.Id == attempt);
                Assert.True(a.Quarantined); Assert.Equal(2,a.FenceGeneration);
                var status = Body(await Service(db).GetAsync(owner,execution,default));
                Assert.Equal("RECONCILING",status.GetProperty("state").GetString());
                Assert.Equal(409,(await Service(db).ResultAsync(owner,execution,default)).Status);
                var events = Body(await Service(db).EventsAsync(owner,execution,0,100,default));
                Assert.Equal(3,events.GetProperty("events").GetArrayLength());
                Assert.Equal("RECONCILING",events.GetProperty("events")[2].GetProperty("payload").GetProperty("state").GetString());
            }
            // Exercise the actual HTTP adapter for an exact replay of a durable
            // candidate. It cannot launch a job or expose unverified output.
            await using var fixture = await M03ResearchHttpFixture.CreateAsync();
            using var client = fixture.CreateClient(null,null);
            async Task<HttpResponseMessage> Send(WorkerDeliveryRequest r,string bearer)
            {
                using var msg = new HttpRequestMessage(HttpMethod.Post,"/internal/worker-adapter");
                msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer",bearer);
                // Write the original raw payload without changing its lexical hash.
                msg.Content = new StringContent("{\"protocol\":\"qd-local-worker-v1\",\"operation\":\"" + r.Operation + "\",\"requestId\":\"" + r.RequestId + "\",\"payload\":" + r.Payload.GetRawText() + "}",Encoding.UTF8,"application/json");
                return await client.SendAsync(msg);
            }
            using (var reply = await Send(uncertain ? request : first,token)) Assert.Equal(HttpStatusCode.OK,reply.StatusCode);
            using (var reply = await Send(request,new string('x',64))) Assert.Equal(HttpStatusCode.Unauthorized,reply.StatusCode);
        }
        finally
        {
            await using var db = await OpenAsync(); await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_deliveries WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_renewal_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_claim_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_attempts WHERE worker_id = {worker} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_events WHERE execution_id IN (SELECT id FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_workers WHERE id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE research_projects SET current_revision_id = NULL, current_revision_number = 0 WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM workspace_revisions WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM source_archives WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_projects WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id = {owner}");
            await tx.CommitAsync();
        }
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("future")]
    [InlineData("expired")]
    public async Task VerifiedPrelaunchSettlementAndStopAckAreAtomic(string scenario)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new TestClock(now);
        var owner = Guid.NewGuid(); var tag = owner.ToString("N"); var worker = "settlement-"+tag;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var digest = "sha256:"+Hash(tag); Guid projectId, revisionId; string archiveDigest;
        await using (var db = await OpenAsync())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var user = new Utilisateur { Id = owner, KeycloakSubject = "settlement-"+tag, Username = "settlement_"+tag, Email = tag+"@example.invalid", CreatedAtUtc = now.UtcDateTime };
            user.UpdateDisplayName("Evidence intake test"); db.Utilisateurs.Add(user); await db.SaveChangesAsync();
            var project = ResearchProject.Create(owner,"Evidence intake test",ResearchProjectTemplate.Blank,now.UtcDateTime);
            db.ResearchProjects.Add(project); await db.SaveChangesAsync();
            var workspace = WorkspaceSnapshot.Create(new[] { WorkspaceNode.CreateFile("main",null,"main.py","print(42)") });
            var archive = new ZipSourceArchiveWriter().Create(project.Id,workspace,now.UtcDateTime);
            db.SourceArchives.Add(archive); await db.SaveChangesAsync();
            var revision = project.CreateNextRevision(null,archive,now.UtcDateTime); db.WorkspaceRevisions.Add(revision);
            db.ResearchExecutionWorkers.Add(ResearchExecutionWorker.Register(worker,worker,Hash(token),1));
            await db.SaveChangesAsync(); await tx.CommitAsync();
            projectId = project.Id; revisionId = revision.Id; archiveDigest = archive.Digest;
        }
        ResearchExecutionService Service(QuantDeskDbContext db) => new(db,new ZipSourceArchiveReader(),clock,
            new[] { new ApprovedExecutionEnvironment("python-default","test-only","fixture-1",digest,"3.12.0") });
        WorkerDeliveryRequest Request(string operation,string id,object payload) => WorkerPrivateProtocol.Parse(JsonSerializer.SerializeToUtf8Bytes(
            new { protocol = "qd-local-worker-v1",operation,requestId = id,payload },ExecutionWire.Json));
        async Task<ExecutionReply> Receive(WorkerDeliveryRequest request,string? credential = null)
        {
            await using var db = await OpenAsync();
            return await new ResearchWorkerDeliveryIntake(db,clock).ReceiveAsync(request,credential ?? token,default);
        }
        try
        {
            await using (var db = await OpenAsync())
            {
                Assert.Equal(202,(await Service(db).SubmitAsync(owner,new(projectId,revisionId,"main",null,null),"settle-intent",default)).Status);
                Assert.Equal(202,(await Service(db).SubmitAsync(owner,new(projectId,revisionId,"main",null,null),"next-intent",default)).Status);
            }
            ResearchCoordinatorStore.ClaimDisposition claim;
            await using (var db = await OpenAsync()) claim = await new ResearchCoordinatorStore(db,clock).ClaimForAcceptanceAsync(worker,"claim-settlement",1,new[] { digest },default);
            var execution = claim.ExecutionId!.Value; var attempt = claim.AttemptId!.Value;
            var key = new WorkerAttemptKey(execution.ToString("D"),attempt.ToString("D"),worker,1);
            var record = new WorkerSourceRecord(key,owner.ToString("D"),revisionId.ToString("D"),archiveDigest,digest,"main","main.py");
            clock.Current = now.AddSeconds(1);
            WorkerDeliveryRequest? stop = null;
            JsonElement? directive = null;
            if (scenario == "cancelled")
            {
                await using (var db = await OpenAsync()) Assert.Equal(200,(await Service(db).CancelAsync(owner,execution,default)).Status);
                stop = Request("stopAck","stop-ack",new { key,directiveStateRevision = 3 });
                Assert.Equal(409,(await Receive(Request("stopAck","wrong-stop",new { key,directiveStateRevision = 2 }))).Status);
                var reply = await Receive(stop); Assert.Equal(200,reply.Status);
                Assert.Equal(3L,Body(reply).GetProperty("directiveStateRevision").GetInt64());
                Assert.Equal(200,(await Receive(stop)).Status);
                Assert.Equal(409,(await Receive(Request("stopAck","another-stop",new { key,directiveStateRevision = 3 }))).Status);
                directive = JsonSerializer.SerializeToElement(new { reason = "USER_CANCELLED", requestedAt = ExecutionWire.Utc(clock.Current.UtcDateTime), stateRevision = 3 },ExecutionWire.Json);
            }
            clock.Current = now.AddSeconds(scenario == "expired" ? 16 : 2);
            var at = now.AddSeconds(scenario == "future" ? 3 : 1);
            var evidence = new WorkerNativeEvidence(record,"PreparationFailed",null,null,directive,null,null,false,true,false,false,false,
                "NotApplicable","","",0,0,null,null,0,0,0,0,null,null,new(1,"NEVER_ALLOCATED",at.ToUnixTimeSeconds(),0));
            var request = Request("result","settle-result",evidence);
            var accepted = scenario is "failed" or "cancelled";
            var expected = scenario == "expired" ? 409 : accepted ? 200 : 503;
            Assert.Equal(expected,(await Receive(request)).Status);
            Assert.Equal(expected,(await Receive(request)).Status);
            Assert.Equal(409,(await Receive(Request("result","settle-result",evidence with { Outcome = "InvalidAssignment" }))).Status);
            await using (var db = await OpenAsync())
            {
                var a = await db.ResearchExecutionAttempts.SingleAsync(x => x.Id == attempt);
                var state = scenario == "cancelled" ? "CANCELLED" : accepted ? "FAILED" : "RECONCILING";
                Assert.Equal(state,Body(await Service(db).GetAsync(owner,execution,default)).GetProperty("state").GetString());
                Assert.Equal(accepted,a.ReleasedAtUtc.HasValue);
                Assert.Equal(!accepted,a.Quarantined);
                var result = await Service(db).ResultAsync(owner,execution,default);
                Assert.Equal(accepted ? 200 : 409,result.Status);
                if (accepted)
                {
                    var body = Body(result);
                    Assert.False(body.GetProperty("process").GetProperty("launched").GetBoolean());
                    Assert.Equal("NOT_APPLICABLE",body.GetProperty("output").GetProperty("status").GetString());
                    if (scenario == "cancelled") Assert.Equal("USER_CANCELLED",body.GetProperty("stopReason").GetString());
                    else Assert.Equal("PREPARATION_FAILED",body.GetProperty("error").GetProperty("code").GetString());
                    var delivery = await db.ResearchWorkerDeliveries.SingleAsync(x => x.AttemptId == attempt && x.Operation == "result");
                    Assert.True(delivery.Acknowledged);
                    using var reports = JsonDocument.Parse(delivery.QecReportsJson!);
                    Assert.Equal(3,reports.RootElement.GetArrayLength());
                    Assert.Equal("TERMINAL_PROPOSAL",reports.RootElement[2].GetProperty("type").GetString());
                    var page = Body(await Service(db).EventsAsync(owner,execution,0,100,default));
                    var events = page.GetProperty("events");
                    Assert.Equal(scenario == "cancelled" ? 6 : 5,events.GetArrayLength());
                    for (var i=0;i<events.GetArrayLength();i++) Assert.Equal(i+1L,events[i].GetProperty("eventSequence").GetInt64());
                    Assert.Equal("EXECUTION_COMPLETED",events[events.GetArrayLength()-1].GetProperty("type").GetString());
                }
            }
            if (stop is not null) Assert.Equal(200,(await Receive(stop)).Status);
            await using (var db = await OpenAsync())
            {
                var next = await new ResearchCoordinatorStore(db,clock).ClaimForAcceptanceAsync(worker,"next-claim",1,new[] { digest },default);
                Assert.Equal(accepted,next.AttemptId.HasValue);
                if (accepted) Assert.NotEqual(attempt,next.AttemptId!.Value);
            }
        }
        finally
        {
            await using var db = await OpenAsync(); await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_deliveries WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_renewal_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_claim_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_attempts WHERE worker_id = {worker} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_events WHERE execution_id IN (SELECT id FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_workers WHERE id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE research_projects SET current_revision_id = NULL, current_revision_number = 0 WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM workspace_revisions WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM source_archives WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_projects WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id = {owner}");
            await tx.CommitAsync();
        }
    }


    [Fact]
    public async Task LocalAssignmentTransportBindsImmutableRevisionAndNeverGrantsRunAuthority()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new TestClock(now);
        var owner = Guid.NewGuid(); var tag = owner.ToString("N"); var worker = "assignment-" + tag;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var environment = new ApprovedExecutionEnvironment("python-default", "test-only", "fixture-1", "sha256:" + Hash(tag), "3.12.0");
        var environments = new[] { environment };
        Guid projectId, revisionId; string sourceDigest; byte[] originalBytes;
        await using (var db = await OpenAsync())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var user = new Utilisateur { Id = owner, KeycloakSubject = "assignment-" + tag, Username = "assignment_" + tag,
                Email = tag + "@example.invalid", CreatedAtUtc = now.UtcDateTime };
            user.UpdateDisplayName("Assignment test"); db.Utilisateurs.Add(user); await db.SaveChangesAsync();
            var project = ResearchProject.Create(owner, "Assignment test", ResearchProjectTemplate.Blank, now.UtcDateTime);
            db.ResearchProjects.Add(project); await db.SaveChangesAsync();
            var archive = new ZipSourceArchiveWriter().Create(project.Id,
                WorkspaceSnapshot.Create(new[] { WorkspaceNode.CreateFile("main", null, "main.py", "print(42)") }), now.UtcDateTime);
            db.SourceArchives.Add(archive); await db.SaveChangesAsync();
            var revision = project.CreateNextRevision(null, archive, now.UtcDateTime); db.WorkspaceRevisions.Add(revision);
            db.ResearchExecutionWorkers.Add(ResearchExecutionWorker.Register(worker, worker, Hash(token), 1));
            await db.SaveChangesAsync(); await tx.CommitAsync();
            projectId = project.Id; revisionId = revision.Id; sourceDigest = archive.Digest; originalBytes = archive.GetVerifiedContent();
        }
        ResearchExecutionService Service(QuantDeskDbContext db) => new(db, new ZipSourceArchiveReader(), clock, environments);
        var options = new ResearchAssignmentAcceptanceOptions(true, worker, projectId, environment.Digest);
        const string first = "100-123456789-claim-1", absent = "100-123456789-claim-2", empty = "100-123456789-claim-3", blocked = "100-123456789-claim-4";
        object ClaimPayload(int slots = 1) => new { workerId = worker, freeSlots = slots, capabilities = new[] { "python-entrypoint", "process-output", "cancellation" } };
        try
        {
            Guid executionId;
            await using (var db = await OpenAsync())
            {
                var submitted = await Service(db).SubmitAsync(owner, new(projectId, revisionId, "main", null, null), "assignment-intent", default);
                Assert.Equal(202, submitted.Status); executionId = Body(submitted).GetProperty("executionId").GetGuid();
            }
            // Advance the project's current head after admission. The assignment must
            // still contain the original immutable revision, never the new editor head.
            await using (var db = await OpenAsync())
            {
                var project = await db.ResearchProjects.SingleAsync(x => x.Id == projectId);
                var changed = new ZipSourceArchiveWriter().Create(project.Id,
                    WorkspaceSnapshot.Create(new[] { WorkspaceNode.CreateFile("main", null, "main.py", "print(999)") }), now.UtcDateTime);
                db.SourceArchives.Add(changed); await db.SaveChangesAsync();
                db.WorkspaceRevisions.Add(project.CreateNextRevision(revisionId, changed, now.UtcDateTime)); await db.SaveChangesAsync();
            }
            string connection;
            await using (var db = await OpenAsync()) connection = db.Database.GetConnectionString()!;
            await using var baseFactory = new M03ResearchHttpTestFactory(connection);
            await using var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ResearchAssignmentAcceptanceOptions>(); services.AddSingleton(options);
                services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<IReadOnlyList<ApprovedExecutionEnvironment>>(); services.AddSingleton<IReadOnlyList<ApprovedExecutionEnvironment>>(environments);
            }));
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            async Task<(int Status, JsonElement Body)> Send(string op, string id, object payload, string? credential = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/worker-adapter");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential ?? token);
                request.Content = new StringContent(JsonSerializer.Serialize(new { protocol = "qd-local-worker-v1", operation = op, requestId = id, payload }, ExecutionWire.Json), Encoding.UTF8, "application/json");
                using var reply = await client.SendAsync(request); var text = await reply.Content.ReadAsStringAsync();
                if (text.Length == 0) return ((int)reply.StatusCode, default);
                using var body = JsonDocument.Parse(text); return ((int)reply.StatusCode, body.RootElement.Clone());
            }
            Assert.Equal(401, (await Send("health", "health-1", new { workerId = worker }, new string('x',64))).Status);
            var health = await Send("health", "health-1", new { workerId = worker });
            Assert.Equal(200, health.Status); Assert.True(health.Body.GetProperty("ready").GetBoolean());
            Assert.Equal(401, (await Send("claim", first, new { workerId = worker+"-other", freeSlots = 1, capabilities = new[] { "python-entrypoint", "process-output", "cancellation" } })).Status);
            var resolved = await Send("resolveClaim", absent+"-resolve", new { workerId = worker, claimId = absent });
            Assert.Equal(200, resolved.Status); Assert.True(resolved.Body.GetProperty("resolved").GetBoolean());
            Assert.Equal(409, (await Send("claim", absent, ClaimPayload())).Status); // late claim cannot allocate
            var noJob = await Send("claim", empty, ClaimPayload(0));
            Assert.Equal(200, noJob.Status); Assert.Equal(JsonValueKind.Null, noJob.Body.GetProperty("job").ValueKind);
            Assert.True(JsonElement.DeepEquals(noJob.Body, (await Send("claim", empty, ClaimPayload(0))).Body));
            Assert.Equal(409, (await Send("claim", empty, ClaimPayload())).Status);
            var claim = await Send("claim", first, ClaimPayload()); Assert.Equal(200, claim.Status);
            var job = claim.Body.GetProperty("job").Deserialize<ResearchWorkerAssignment>(ExecutionWire.Json)!;
            Assert.NotNull(job); Assert.Equal(executionId.ToString("D"), job.Key.ExecutionId);
            Assert.Equal(worker, job.Key.WorkerId); Assert.Equal(1L, job.Key.FenceGeneration);
            Assert.Equal(owner.ToString("D"), job.ResearcherId); Assert.Equal(revisionId.ToString("D"), job.RevisionId);
            Assert.Equal(sourceDigest, job.SourceDigest); Assert.Equal(environment.Digest, job.EnvironmentDigest);
            Assert.Equal("main", job.EntryId); Assert.Equal("main.py", job.EntryPath);
            Assert.Equal("SCRIPT", job.Mode); Assert.Equal("mvp-002", job.PolicyVersion); Assert.Equal("standard", job.ResourceProfileId);
            Assert.Equal(originalBytes, Convert.FromHexString(job.ArchiveHex));
            using (var metadata = JsonDocument.Parse(job.Metadata))
            {
                Assert.Equal("1.0", metadata.RootElement.GetProperty("formatVersion").GetString());
                Assert.Equal(sourceDigest, metadata.RootElement.GetProperty("digest").GetString());
                Assert.Equal(originalBytes.Length, metadata.RootElement.GetProperty("compressedSizeBytes").GetInt32());
            }
            Assert.True(JsonElement.DeepEquals(claim.Body, (await Send("claim", first, ClaimPayload())).Body));
            Assert.Equal(409, (await Send("claim", first, ClaimPayload(2))).Status);
            Assert.False((await Send("resolveClaim", first+"-resolve", new { workerId = worker, claimId = first })).Body.GetProperty("resolved").GetBoolean());
            Assert.Equal(JsonValueKind.Null, (await Send("claim", blocked, ClaimPayload())).Body.GetProperty("job").ValueKind);
            Assert.Equal(409, (await Send("renew", first+"-lease-0", job.Key with { FenceGeneration = 2 })).Status);
            Assert.Equal(200, (await Send("progress", first+"-preparing", new { key = job.Key, phase = "Preparing" })).Status);
            clock.Current = now.AddSeconds(1);
            var lease = await Send("renew", first+"-lease-0", job.Key);
            Assert.Equal(200, lease.Status); Assert.Equal("STOP_ONLY", lease.Body.GetProperty("directive").GetString());
            Assert.Equal(15000L, lease.Body.GetProperty("remainingMs").GetInt64());
            var directive = lease.Body.GetProperty("stopDirective"); Assert.Equal("POLICY_REVOKED", directive.GetProperty("reason").GetString());
            Assert.Equal(3L, directive.GetProperty("stateRevision").GetInt64());
            clock.Current = now.AddSeconds(2);
            var replay = await Send("renew", first+"-lease-0", job.Key);
            Assert.Equal(14000L, replay.Body.GetProperty("remainingMs").GetInt64());
            Assert.Equal(409, (await Send("renew", first+"-lease-1", job.Key)).Status);
            var ack = await Send("stopAck", first+"-stop-3", new { key = job.Key, directiveStateRevision = 3 });
            Assert.Equal(200, ack.Status); Assert.True(ack.Body.GetProperty("accepted").GetBoolean());
            var record = new WorkerSourceRecord(job.Key, job.ResearcherId, job.RevisionId, job.SourceDigest, job.EnvironmentDigest, job.EntryId, job.EntryPath);
            var evidence = new WorkerNativeEvidence(record, "StoppedBeforePreparation", null, "CoordinatorStopBeforePreparation", directive,
                null, null, false, true, false, false, false, "NotApplicable", "", "", 0, 0, null, null, 0, 0, 0, 0, null, null,
                new(1, "NEVER_ALLOCATED", clock.Current.ToUnixTimeSeconds(), 0));
            clock.Current = now.AddSeconds(3);
            var result = await Send("result", first+"-result", evidence);
            Assert.Equal(200, result.Status); Assert.True(result.Body.GetProperty("accepted").GetBoolean());
            Assert.Equal(200, (await Send("result", first+"-result", evidence)).Status);
            Assert.Equal(409, (await Send("renew", first+"-lease-0", job.Key)).Status);
            Assert.Equal(409, (await Send("claim", first, ClaimPayload())).Status);
            Assert.True((await Send("resolveClaim", first+"-resolve", new { workerId = worker, claimId = first })).Body.GetProperty("resolved").GetBoolean());
            await using (var db = await OpenAsync())
            {
                var a = await db.ResearchExecutionAttempts.SingleAsync(x => x.ExecutionId == executionId);
                Assert.NotNull(a.ReleasedAtUtc); Assert.False(a.Quarantined);
                var published = Body(await Service(db).ResultAsync(owner, executionId, default));
                Assert.Equal("FAILED", published.GetProperty("state").GetString());
                Assert.Equal("POLICY_REVOKED", published.GetProperty("stopReason").GetString());
                Assert.False(published.GetProperty("process").GetProperty("launched").GetBoolean());
                Assert.Equal(revisionId, published.GetProperty("reproducibility").GetProperty("source").GetProperty("revisionId").GetGuid());
                Assert.Equal(404, (await Service(db).ResultAsync(Guid.NewGuid(), executionId, default)).Status);
                Assert.Equal(1, await db.ResearchExecutionAttempts.CountAsync(x => x.WorkerId == worker));
            }
        }
        finally
        {
            await using var db = await OpenAsync(); await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_deliveries WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_renewal_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_claim_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_attempts WHERE worker_id = {worker} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_events WHERE execution_id IN (SELECT id FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_workers WHERE id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE research_projects SET current_revision_id = NULL, current_revision_number = 0 WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM workspace_revisions WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM source_archives WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_projects WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id = {owner}");
            await tx.CommitAsync();
        }
    }


    [Theory]
    [InlineData("success")]
    [InlineData("failure")]
    [InlineData("timeout-boundary")]
    [InlineData("deadline-cancel-before")]
    [InlineData("deadline-cancel-at")]
    [InlineData("deadline-cancel-after")]
    [InlineData("renewal-unavailable")]
    [InlineData("renewal-unavailable-legacy")]
    [InlineData("renewal-unavailable-normalized")]
    [InlineData("renewal-unavailable-no-cleanup")]
    [InlineData("renewal-unavailable-wrong-outcome")]
    [InlineData("cancel")]
    [InlineData("cancel-split-control")]
    [InlineData("unbound-control")]
    [InlineData("missing-start")]
    [InlineData("wrong-image")]
    [InlineData("recover-lost-claim")]
    [InlineData("recover-known-start")]
    [InlineData("recover-unknown-start")]
    [InlineData("recover-unknown-cancel")]
    [InlineData("environment-coordination")]
    public async Task ObservedRunTransportCommitsOnlyBoundEvidence(string scenario)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new TestClock(now);
        var owner = Guid.NewGuid(); var tag = owner.ToString("N"); var worker = "assignment-" + tag;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var environment = new ApprovedExecutionEnvironment("python-default", "test-only", scenario == "environment-coordination" ? "fixture-"+tag : "fixture-1", "sha256:" + Hash(tag), "3.12.0");
        var environments = new[] { environment };
        Guid projectId, revisionId; string sourceDigest; byte[] originalBytes;
        await using (var db = await OpenAsync())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var user = new Utilisateur { Id = owner, KeycloakSubject = "assignment-" + tag, Username = "assignment_" + tag,
                Email = tag + "@example.invalid", CreatedAtUtc = now.UtcDateTime };
            user.UpdateDisplayName("Assignment test"); db.Utilisateurs.Add(user); await db.SaveChangesAsync();
            var project = ResearchProject.Create(owner, "Assignment test", ResearchProjectTemplate.Blank, now.UtcDateTime);
            db.ResearchProjects.Add(project); await db.SaveChangesAsync();
            var archive = new ZipSourceArchiveWriter().Create(project.Id,
                WorkspaceSnapshot.Create(new[] { WorkspaceNode.CreateFile("main", null, "main.py", "print(42)") }), now.UtcDateTime);
            db.SourceArchives.Add(archive); await db.SaveChangesAsync();
            var revision = project.CreateNextRevision(null, archive, now.UtcDateTime); db.WorkspaceRevisions.Add(revision);
            db.ResearchExecutionWorkers.Add(ResearchExecutionWorker.Register(worker, worker, Hash(token), 1));
            await db.SaveChangesAsync(); await tx.CommitAsync();
            projectId = project.Id; revisionId = revision.Id; sourceDigest = archive.Digest; originalBytes = archive.GetVerifiedContent();
        }
        ResearchExecutionService Service(QuantDeskDbContext db) => new(db, new ZipSourceArchiveReader(), clock, environments);
        async Task<JsonElement> AssertStatusAsync(
            QuantDeskDbContext db,
            Guid executionId,
            string expectedState,
            string? expectedStartedAt,
            JsonElement? terminalResult = null)
        {
            var service = Service(db);

            var reply = await service.GetAsync(
                owner, executionId, default);

            Assert.Equal(200, reply.Status);

            var status = Body(reply);

            Assert.Equal(
                executionId,
                status.GetProperty("executionId").GetGuid());

            Assert.Equal(
                expectedState,
                status.GetProperty("state").GetString());

            Assert.Equal(
                expectedStartedAt is not null,
                status.TryGetProperty("startedAt", out var startedAt));

            if (expectedStartedAt is not null)
            {
                Assert.Equal(
                    expectedStartedAt,
                    startedAt.GetString());
            }

            if (terminalResult is { } terminal)
            {
                Assert.True(JsonElement.DeepEquals(
                    terminal.GetProperty("resultId"),
                    status.GetProperty("resultId")));

                Assert.True(JsonElement.DeepEquals(
                    terminal.GetProperty("completedAt"),
                    status.GetProperty("completedAt")));

                var hasStop = terminal.TryGetProperty("stopReason", out var expectedStop);
                Assert.Equal(hasStop, status.TryGetProperty("stopReason", out var actualStop));
                Assert.Equal(hasStop, status.TryGetProperty("stopRequestedAt", out _));
                if (hasStop) Assert.True(JsonElement.DeepEquals(expectedStop, actualStop));

                var hasError = terminal.TryGetProperty(
                    "error", out var expectedError);

                Assert.Equal(
                    hasError,
                    status.TryGetProperty("error", out var actualError));

                if (hasError)
                {
                    Assert.True(JsonElement.DeepEquals(
                        expectedError, actualError));
                }

                if (expectedState == "FAILED")
                {
                    Assert.True(hasError);
                }
            }
            else
            {
                Assert.False(status.TryGetProperty("completedAt", out _));
                Assert.False(status.TryGetProperty("resultId", out _));
                Assert.False(status.TryGetProperty("error", out _));
            }

            var historyReply = await service.HistoryAsync(
                owner, projectId, 100, default);

            Assert.Equal(200, historyReply.Status);

            var history = Body(historyReply)
                .EnumerateArray()
                .ToArray();

            var entry = Assert.Single(
                history,
                x => x.GetProperty("status")
                    .GetProperty("executionId")
                    .GetGuid() == executionId);

            Assert.True(JsonElement.DeepEquals(
                status,
                entry.GetProperty("status")));

            return status;
        }
        var image = "sha256:" + Hash("image-"+tag);
        var options = new ResearchAssignmentAcceptanceOptions(true, worker, projectId, environment.Digest, true, image, EnableRecovery: true, EnableEnvironmentCoordination: scenario == "environment-coordination");
        const string first = "100-123456789-claim-1", blocked = "100-123456789-claim-2";
        object ClaimPayload(int slots = 1) => new { workerId = worker, freeSlots = slots, capabilities = new[] { "python-entrypoint", "process-output", "cancellation", "observed-process-v1" } };
        try
        {
            Guid executionId;
            await using (var db = await OpenAsync())
            {
                var submitted = await Service(db).SubmitAsync(owner, new(projectId, revisionId, "main", null, null), "assignment-intent", default);
                Assert.Equal(202, submitted.Status); executionId = Body(submitted).GetProperty("executionId").GetGuid();
            }
            // Advance the project's current head after admission. The assignment must
            // still contain the original immutable revision, never the new editor head.
            await using (var db = await OpenAsync())
            {
                var project = await db.ResearchProjects.SingleAsync(x => x.Id == projectId);
                var changed = new ZipSourceArchiveWriter().Create(project.Id,
                    WorkspaceSnapshot.Create(new[] { WorkspaceNode.CreateFile("main", null, "main.py", "print(999)") }), now.UtcDateTime);
                db.SourceArchives.Add(changed); await db.SaveChangesAsync();
                db.WorkspaceRevisions.Add(project.CreateNextRevision(revisionId, changed, now.UtcDateTime)); await db.SaveChangesAsync();
            }
            string connection;
            await using (var db = await OpenAsync()) connection = db.Database.GetConnectionString()!;
            await using var baseFactory = new M03ResearchHttpTestFactory(connection);
            await using var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ResearchAssignmentAcceptanceOptions>(); services.AddSingleton(options);
                services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<IReadOnlyList<ApprovedExecutionEnvironment>>(); services.AddSingleton<IReadOnlyList<ApprovedExecutionEnvironment>>(environments);
            }));
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            async Task<(int Status, JsonElement Body)> Send(string op, string id, object payload, string? credential = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/worker-adapter");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential ?? token);
                request.Content = new StringContent(JsonSerializer.Serialize(new { protocol = "qd-local-worker-v1", operation = op, requestId = id, payload }, ExecutionWire.Json), Encoding.UTF8, "application/json");
                using var reply = await client.SendAsync(request); var text = await reply.Content.ReadAsStringAsync();
                if (text.Length == 0) return ((int)reply.StatusCode, default);
                using var body = JsonDocument.Parse(text); return ((int)reply.StatusCode, body.RootElement.Clone());
            }
            Assert.True((await Send("health", "health-1", new { workerId = worker })).Body.GetProperty("ready").GetBoolean());
            // An old worker must not accidentally get launch authority.
            Assert.Equal(400,(await Send("claim",first,new { workerId = worker, freeSlots = 1, capabilities = new[] { "python-entrypoint","process-output","cancellation" } })).Status);
            object Inventory(string state, bool prepare = true, string? digest = null, string? runtime = null) => new { workerId = worker,
                environmentDigest = digest ?? environment.Digest, runtimeImageId = runtime ?? image, state, canPrepare = prepare };
            if (options.EnableEnvironmentCoordination)
            {
                const string cold = "100-123456789-claim-10", stale = "100-123456789-claim-11";
                Assert.Equal(409,(await Send("claim",first,ClaimPayload())).Status);
                Assert.Equal(401,(await Send("environmentSync",cold+"-environment",Inventory("MISSING"),new string('a',64))).Status);
                Assert.Equal(409,(await Send("environmentSync",cold+"-environment",Inventory("MISSING",digest:image))).Status);
                Assert.Equal(409,(await Send("environmentSync",cold+"-environment",Inventory("MISSING",runtime:environment.Digest))).Status);
                var prepare = await Send("environmentSync",cold+"-environment",Inventory("MISSING"));
                Assert.Equal(200,prepare.Status);
                Assert.False(prepare.Body.GetProperty("claimAllowed").GetBoolean());
                Assert.Equal(environment.Digest,prepare.Body.GetProperty("prepareDigest").GetString());
                Assert.True(JsonElement.DeepEquals(prepare.Body,(await Send("environmentSync",cold+"-environment",Inventory("MISSING"))).Body));
                Assert.Equal(409,(await Send("environmentSync",cold+"-environment",Inventory("READY",false))).Status);
                Assert.Equal(409,(await Send("claim",cold,ClaimPayload())).Status);
                await using (var db = await OpenAsync())
                {
                    Assert.False(await db.ResearchExecutionAttempts.AnyAsync(x => x.ExecutionId == executionId));
                    Assert.Equal("QUEUED",Body(await Service(db).GetAsync(owner,executionId,default)).GetProperty("state").GetString());
                    var identity = await db.ResearchEnvironmentIdentities.SingleAsync(x => x.Digest == environment.Digest);
                    Assert.Equal(image,identity.RuntimeImageId);
                }
                var ready = await Send("environmentSync",stale+"-environment",Inventory("READY",false));
                Assert.Equal(200,ready.Status); Assert.True(ready.Body.GetProperty("claimAllowed").GetBoolean());
                Assert.Equal(JsonValueKind.Null,ready.Body.GetProperty("prepareDigest").ValueKind);
                Assert.Equal(409,(await Send("environmentSync",cold+"-environment",Inventory("MISSING"))).Status);
                now = now.AddSeconds(31); clock.Current = now;
                Assert.Equal(409,(await Send("claim",stale,ClaimPayload())).Status);
                ready = await Send("environmentSync",first+"-environment",Inventory("READY",false));
                Assert.Equal(200,ready.Status); Assert.True(ready.Body.GetProperty("claimAllowed").GetBoolean());
                Assert.Equal(409,(await Send("claim",stale,ClaimPayload())).Status);
            }
            var response = await Send("claim",first,ClaimPayload()); Assert.Equal(200,response.Status);
            var job = response.Body.GetProperty("job").Deserialize<ResearchWorkerAssignment>(ExecutionWire.Json)!;
            Assert.Equal(sourceDigest,job.SourceDigest); Assert.Equal(originalBytes,Convert.FromHexString(job.ArchiveHex));
            if (options.EnableEnvironmentCoordination)
                Assert.Equal(409,(await Send("environmentSync",blocked+"-environment",Inventory("MISSING"))).Status);
            if (scenario.StartsWith("recover-",StringComparison.Ordinal))
            {
                var recordForRecovery = new WorkerSourceRecord(job.Key,job.ResearcherId,job.RevisionId,job.SourceDigest,job.EnvironmentDigest,job.EntryId,job.EntryPath);
                const string grantId = "200-123456789-recovery-0";
                var lostClaim = scenario == "recover-lost-claim";
                var knownStart = scenario == "recover-known-start";
                var unknown = !lostClaim && !knownStart;
                var cancelled = knownStart || scenario == "recover-unknown-cancel";
                if (!lostClaim)
                {
                    clock.Current = now.AddSeconds(1);
                    Assert.Equal(200,(await Send("renew",first+"-lease-0",job.Key)).Status);
                    if (knownStart)
                    {
                        clock.Current = now.AddSeconds(2);
                        var observation = new WorkerProcessObservation(1,"PINNED_SCRIPT_ARGV",new string('c',64),123,clock.Current.ToUnixTimeSeconds(),0);
                        Assert.Equal(200,(await Send("progress",first+"-running",new { key = job.Key, phase = "Running", observation })).Status);
                    }
                    if (cancelled)
                    {
                        await using var db = await OpenAsync();
                        Assert.Equal(200,(await Service(db).CancelAsync(owner,executionId,default)).Status);
                    }
                }
                Assert.Equal(409,(await Send("recoverGrant",grantId,recordForRecovery)).Status);
                clock.Current = now.AddSeconds(20);
                if (lostClaim)
                {
                    var resolved = await Send("resolveClaim",first+"-resolve",new { workerId = worker, claimId = first });
                    Assert.Equal(200,resolved.Status); Assert.False(resolved.Body.GetProperty("resolved").GetBoolean());
                    Assert.Equal(job,resolved.Body.GetProperty("job").Deserialize<ResearchWorkerAssignment>(ExecutionWire.Json));
                }
                Assert.Equal(401,(await Send("recoverGrant",grantId,recordForRecovery,"wrong-credential-"+new string('a',32))).Status);
                Assert.Equal(409,(await Send("recoverGrant",grantId,recordForRecovery with { RevisionId = Guid.NewGuid().ToString("D") })).Status);
                var grant = await Send("recoverGrant",grantId,recordForRecovery);
                Assert.Equal(200,grant.Status); Assert.True(grant.Body.GetProperty("exclusiveAbandonment").GetBoolean());
                Assert.Equal(job,grant.Body.GetProperty("job").Deserialize<ResearchWorkerAssignment>(ExecutionWire.Json));
                var ttl = grant.Body.GetProperty("remainingMs").GetInt64();
                clock.Current = now.AddSeconds(21);
                var replay = await Send("recoverGrant",grantId,recordForRecovery);
                Assert.Equal(200,replay.Status); Assert.Equal(ttl-1000,replay.Body.GetProperty("remainingMs").GetInt64());
                Assert.Equal(409,(await Send("recoverGrant","200-123456789-recovery-1",recordForRecovery)).Status);
                Assert.Equal(409,(await Send("renew",first+"-lease-0",job.Key)).Status);
                var cleanupProof = new WorkerCleanupObservation(1,"RECOVERY_INVENTORY_ABSENT",clock.Current.ToUnixTimeSeconds(),0);
                var recovered = new WorkerNativeEvidence(recordForRecovery,"RecoveredAfterWorkerLoss",null,null,null,null,null,false,null,true,true,false,"Unavailable","","",0,0,null,null,0,0,0,0,null,null,cleanupProof);
                Assert.Equal(409,(await Send("recovered","200-123456789-recovery-1-evidence",recovered)).Status);
                Assert.Equal(409,(await Send("recovered",grantId+"-evidence",recovered with { CleanupObservation = cleanupProof with { UnixSeconds = now.ToUnixTimeSeconds() } })).Status);
                Assert.Equal(409,(await Send("recovered",grantId+"-evidence",recovered with { CleanupObservation = null })).Status);
                Assert.Equal(200,(await Send("recovered",grantId+"-evidence",recovered)).Status);
                clock.Current = now.AddSeconds(90);
                Assert.Equal(200,(await Send("recovered",grantId+"-evidence",recovered)).Status);
                Assert.Equal(409,(await Send("recovered",grantId+"-evidence",recovered with { CleanupObservation = null })).Status);
                Assert.Equal(409,(await Send("recoverGrant",grantId,recordForRecovery)).Status);
                await using (var db = await OpenAsync())
                {
                    var physical = await db.ResearchExecutionAttempts.SingleAsync(x => x.ExecutionId == executionId);
                    Assert.True(physical.Quarantined); Assert.Equal(2L,physical.FenceGeneration); Assert.True(physical.ReleasedAtUtc.HasValue);
                    var result = await Service(db).ResultAsync(owner,executionId,default);
                    Assert.Equal(200,result.Status);
                    var body = Body(result);
                    var expectedState = cancelled ? "CANCELLED" : "FAILED";
                    Assert.Equal(expectedState,body.GetProperty("state").GetString());
                    var process = body.GetProperty("process");
                    if (unknown)
                    {
                        Assert.Equal(JsonValueKind.Null,process.GetProperty("launched").ValueKind);
                        Assert.Equal("UNKNOWN",process.GetProperty("launchStatus").GetString());
                    }
                    else
                    {
                        Assert.Equal(knownStart,process.GetProperty("launched").GetBoolean());
                        Assert.False(process.TryGetProperty("launchStatus",out _));
                    }
                    Assert.Equal(knownStart,process.TryGetProperty("startedAt",out _));
                    Assert.False(process.TryGetProperty("exitCode",out _));
                    Assert.False(process.TryGetProperty("exitedAt",out _));
                    Assert.False(process.TryGetProperty("terminationSignal",out _));
                    var recoveredOutput = body.GetProperty("output");
                    Assert.Equal(lostClaim ? "NOT_APPLICABLE" : "UNAVAILABLE", recoveredOutput.GetProperty("status").GetString());
                    Assert.Equal(0, recoveredOutput.GetProperty("stdout").GetProperty("capturedBytes").GetInt32());
                    Assert.Equal(0, recoveredOutput.GetProperty("stderr").GetProperty("capturedBytes").GetInt32());
                    Assert.Empty(body.GetProperty("resourceUsage").EnumerateObject());
                    Assert.Equal(1,await db.ResearchWorkerDeliveries.CountAsync(x => x.AttemptId == physical.Id && x.Operation == "recovered" && x.Acknowledged));
                    await AssertStatusAsync(db,executionId,expectedState,knownStart ? process.GetProperty("startedAt").GetString() : null,body);
                }
                var resolvedAfterRecovery = await Send("resolveClaim",first+"-resolve",new { workerId = worker, claimId = first });
                Assert.True(resolvedAfterRecovery.Body.GetProperty("resolved").GetBoolean());
                return;
            }
            Assert.Equal(200,(await Send("progress",first+"-preparing",new { key = job.Key, phase = "Preparing" })).Status);
            Assert.Equal(409,(await Send("renew",first+"-lease-1",job.Key)).Status);
            clock.Current = now.AddSeconds(1);
            var lease = await Send("renew",first+"-lease-0",job.Key);
            Assert.Equal(200,lease.Status); Assert.Equal("RUN_ALLOWED",lease.Body.GetProperty("directive").GetString());
            Assert.Equal(409,(await Send("claim",first,ClaimPayload())).Status);
            if (options.EnableEnvironmentCoordination) Assert.Equal(409,(await Send("claim",blocked,ClaimPayload())).Status);
            else Assert.Equal(JsonValueKind.Null,(await Send("claim",blocked,ClaimPayload())).Body.GetProperty("job").ValueKind);
            clock.Current = now.AddSeconds(2);
            var start = new WorkerProcessObservation(1,"PINNED_SCRIPT_ARGV",new string('c',64),123,clock.Current.ToUnixTimeSeconds(),0);
            var started = new { key = job.Key, phase = "Running", observation = start };
            if (scenario != "missing-start")
            {
                Assert.Equal(200,(await Send("progress",first+"-running",started)).Status);
                Assert.Equal(200,(await Send("progress",first+"-running",started)).Status);
                Assert.Equal(409,(await Send("progress",first+"-running",new { key = job.Key, phase = "Running", observation = start with { Pid = 124 } })).Status);
                await using var db = await OpenAsync();
                await AssertStatusAsync(db, executionId, "RUNNING", start.Timestamp);
            }
            // A healthy worker must retain exclusive ownership when the computation
            // deadline arrives, so it can acknowledge STOP_ONLY and settle cleanup.
            if (scenario is "timeout-boundary" or "deadline-cancel-before" or "deadline-cancel-at" or "deadline-cancel-after")
            {
                // RUNNING was accepted at now+2; its deadline is now+62.
                // Keep renewing every five seconds, then approach the exact boundary.
                var sequence = 1;
                for (var second = 7; second <= 57; second += 5)
                {
                    clock.Current = now.AddSeconds(second);
                    var heartbeat = await Send("renew", first + "-lease-" + sequence++, job.Key);
                    Assert.Equal(200, heartbeat.Status);
                    Assert.Equal("RUN_ALLOWED", heartbeat.Body.GetProperty("directive").GetString());
                }

                clock.Current = now.AddSeconds(61);
                var lastRunId = first + "-lease-" + sequence++;
                var lastRun = await Send("renew", lastRunId, job.Key);
                Assert.Equal(200, lastRun.Status);
                Assert.Equal("RUN_ALLOWED", lastRun.Body.GetProperty("directive").GetString());
                // The short run grant must not shorten ownership authority.
                Assert.Equal(1000L, lastRun.Body.GetProperty("remainingMs").GetInt64());
                Assert.Equal(15000L, lastRun.Body.GetProperty("ownershipRemainingMs").GetInt64());
                await using (var db = await OpenAsync())
                {
                    var owned = await db.ResearchExecutionAttempts.SingleAsync(x => x.ExecutionId == executionId);
                    Assert.Equal(now.AddSeconds(76).UtcDateTime, owned.LeaseExpiresAtUtc);
                    var receipt = await db.ResearchWorkerRenewalReceipts.SingleAsync(x => x.WorkerId == worker && x.RequestId == lastRunId);
                    Assert.Equal(now.AddSeconds(62).UtcDateTime, receipt.LeaseExpiresAtUtc);
                    Assert.Equal(now.AddSeconds(76).UtcDateTime, receipt.OwnershipExpiresAtUtc);
                }
                clock.Current = now.AddSeconds(61).AddMilliseconds(250);
                var replayRun = await Send("renew", lastRunId, job.Key);
                Assert.Equal(200, replayRun.Status);
                Assert.Equal(750L, replayRun.Body.GetProperty("remainingMs").GetInt64());
                Assert.Equal(14750L, replayRun.Body.GetProperty("ownershipRemainingMs").GetInt64());
                // A subsequent fresh renewal extends ownership only for its own receipt.
                clock.Current = now.AddSeconds(61).AddMilliseconds(500);
                var newerRun = await Send("renew", first + "-lease-" + sequence++, job.Key);
                Assert.Equal(200, newerRun.Status);
                Assert.Equal(500L, newerRun.Body.GetProperty("remainingMs").GetInt64());
                Assert.Equal(15000L, newerRun.Body.GetProperty("ownershipRemainingMs").GetInt64());
                var oldRun = await Send("renew", lastRunId, job.Key);
                Assert.Equal(200, oldRun.Status);
                Assert.Equal(500L, oldRun.Body.GetProperty("remainingMs").GetInt64());
                Assert.Equal(14500L, oldRun.Body.GetProperty("ownershipRemainingMs").GetInt64());

                // Deterministic ordering at the actual durable run deadline.
                // A cancellation before the deadline wins; at or after it the
                // coordinator must latch DEADLINE_EXCEEDED before cancellation.
                var expectedReason = scenario == "deadline-cancel-before" ? "USER_CANCELLED" : "DEADLINE_EXCEEDED";
                if (scenario == "deadline-cancel-before")
                {
                    await using var db = await OpenAsync();
                    var cancel = await Service(db).CancelAsync(owner, executionId, default);
                    Assert.Equal(200, cancel.Status);
                    Assert.Equal(expectedReason, Body(cancel).GetProperty("stopReason").GetString());
                }
                clock.Current = now.AddSeconds(62);
                if (scenario == "deadline-cancel-at")
                {
                    await using var db = await OpenAsync();
                    var cancel = await Service(db).CancelAsync(owner, executionId, default);
                    Assert.Equal(200, cancel.Status);
                    Assert.Equal(expectedReason, Body(cancel).GetProperty("stopReason").GetString());
                }
                // Reject a stale/wrong fence without consuming the next sequence.
                Assert.Equal(409, (await Send("renew", first + "-lease-" + sequence,
                    job.Key with { FenceGeneration = 2 })).Status);
                var stopId = first + "-lease-" + sequence++;
                var stop = await Send("renew", stopId, job.Key);
                Assert.Equal(200, stop.Status);
                Assert.Equal("STOP_ONLY", stop.Body.GetProperty("directive").GetString());
                Assert.Equal(15000L, stop.Body.GetProperty("ownershipRemainingMs").GetInt64());
                Assert.Equal(15000L, stop.Body.GetProperty("remainingMs").GetInt64());
                var deadlineDirective = stop.Body.GetProperty("stopDirective");
                Assert.Equal(expectedReason, deadlineDirective.GetProperty("reason").GetString());
                Assert.Equal(4L, deadlineDirective.GetProperty("stateRevision").GetInt64());
                Assert.Equal(409, (await Send("renew", lastRunId, job.Key)).Status);
                Assert.Equal(200, (await Send("stopAck", first + "-stop-4",
                    new { key = job.Key, directiveStateRevision = 4 })).Status);

                if (scenario == "deadline-cancel-after")
                {
                    clock.Current = now.AddSeconds(62).AddMilliseconds(250);
                    await using var db = await OpenAsync();
                    var cancel = await Service(db).CancelAsync(owner, executionId, default);
                    Assert.Equal(200, cancel.Status);
                    Assert.Equal(expectedReason, Body(cancel).GetProperty("stopReason").GetString());
                    Assert.Equal(4L, Body(cancel).GetProperty("stateRevision").GetInt64());
                }
                // Simulate loss of an acknowledged STOP_ONLY response: exact replay
                // cannot add a receipt or extend its original ownership TTL.
                clock.Current = now.AddSeconds(62).AddMilliseconds(500);
                var stopReplay = await Send("renew", stopId, job.Key);
                Assert.Equal(200, stopReplay.Status);
                Assert.Equal("STOP_ONLY", stopReplay.Body.GetProperty("directive").GetString());
                Assert.Equal(14500L, stopReplay.Body.GetProperty("ownershipRemainingMs").GetInt64());
                Assert.True(JsonElement.DeepEquals(deadlineDirective, stopReplay.Body.GetProperty("stopDirective")));
                await using (var db = await OpenAsync())
                {
                    var authorityAttempt = Guid.Parse(job.Key.AttemptId);
                    Assert.Equal(sequence, await db.ResearchWorkerRenewalReceipts.CountAsync(x => x.AttemptId == authorityAttempt, default));
                    var active = await db.ResearchExecutionAttempts.SingleAsync(x => x.ExecutionId == executionId);
                    Assert.Equal(1L, active.FenceGeneration);
                    Assert.False(active.Quarantined);
                    Assert.Null(active.ReleasedAtUtc);
                    Assert.True(active.LeaseExpiresAtUtc > clock.Current.UtcDateTime);
                    var status = await AssertStatusAsync(db, executionId, "STOPPING", start.Timestamp);
                    Assert.Equal(expectedReason, status.GetProperty("stopReason").GetString());
                }

                clock.Current = now.AddSeconds(64);
                var cleanupLease = await Send("renew", first + "-lease-" + sequence++, job.Key);
                Assert.Equal(200, cleanupLease.Status);
                Assert.Equal("STOP_ONLY", cleanupLease.Body.GetProperty("directive").GetString());
                Assert.True(JsonElement.DeepEquals(deadlineDirective, cleanupLease.Body.GetProperty("stopDirective")));
                var timeoutRecord = new WorkerSourceRecord(job.Key, job.ResearcherId, job.RevisionId,
                    job.SourceDigest, job.EnvironmentDigest, job.EntryId, job.EntryPath);
                var timeoutExit = start with { Method = "VERIFIED_INITIAL_EXIT", UnixSeconds = now.AddSeconds(63).ToUnixTimeSeconds() };
                var timeoutCleanup = new WorkerCleanupObservation(1, "OWNED_RESOURCES_REMOVED", now.AddSeconds(64).ToUnixTimeSeconds(), 0);
                var userWon = expectedReason == "USER_CANCELLED";
                var timeoutEvidence = new WorkerNativeEvidence(timeoutRecord,
                    userWon ? "StoppedByControl" : "TimedOut",
                    userWon ? "UserCancelled" : "DeadlineExceeded",
                    userWon ? "CoordinatorStopOrFinalize" : "ExecutionAuthorityExpired",
                    deadlineDirective, 137, false, true, null, true, true, false, "Complete", "", "", 0, 0,
                    1000, 1024, 0, 0, 0, 0, null, image, timeoutCleanup, start, timeoutExit);
                clock.Current = now.AddSeconds(65);
                var terminalReply = await Send("result", first + "-result", timeoutEvidence);
                Assert.Equal(200, terminalReply.Status);
                Assert.Equal(200, (await Send("result", first + "-result", timeoutEvidence)).Status);
                await using (var db = await OpenAsync())
                {
                    var settled = await db.ResearchExecutionAttempts.SingleAsync(x => x.ExecutionId == executionId);
                    Assert.Equal(1L, settled.FenceGeneration);
                    Assert.False(settled.Quarantined);
                    Assert.NotNull(settled.ReleasedAtUtc);
                    var result = await Service(db).ResultAsync(owner, executionId, default);
                    Assert.Equal(200, result.Status);
                    var terminal = Body(result);
                    Assert.Equal(expectedReason, terminal.GetProperty("stopReason").GetString());
                    Assert.Equal(137, terminal.GetProperty("process").GetProperty("exitCode").GetInt32());
                    Assert.Equal("COMPLETE", terminal.GetProperty("output").GetProperty("status").GetString());
                    await AssertStatusAsync(db, executionId, userWon ? "CANCELLED" : "TIMED_OUT", start.Timestamp, terminal);
                    var events = Body(await Service(db).EventsAsync(owner, executionId, 0, 100, default))
                        .GetProperty("events").EnumerateArray().ToArray();
                    Assert.DoesNotContain(events, item => item.GetProperty("type").GetString() == "STATE_CHANGED" &&
                        item.GetProperty("payload").GetProperty("state").GetString() == "RECONCILING");
                    Assert.Equal("EXECUTION_COMPLETED", events[^1].GetProperty("type").GetString());
                    for (var n = 0; n < events.Length; n++)
                        Assert.Equal(n + 1L, events[n].GetProperty("eventSequence").GetInt64());
                }
                return;
            }
            clock.Current = now.AddSeconds(3);
            JsonElement? stopDirective = null;
            if (scenario is "cancel" or "cancel-split-control")
            {
                await using (var db = await OpenAsync())
                {
                    var cancelled = await Service(db).CancelAsync(owner, executionId, default);
                    Assert.Equal(200, cancelled.Status);
                    var cancelledStatus = await AssertStatusAsync(db, executionId, "STOPPING", start.Timestamp);
                    Assert.Equal("USER_CANCELLED", cancelledStatus.GetProperty("stopReason").GetString());
                    Assert.True(cancelledStatus.TryGetProperty("stopRequestedAt", out _));
                    Assert.True(JsonElement.DeepEquals(Body(cancelled), cancelledStatus));
                }
                Assert.Equal(409,(await Send("renew",first+"-lease-0",job.Key)).Status); // no stale run replay
            }
            var renewed = await Send("renew",first+"-lease-1",job.Key); Assert.Equal(200,renewed.Status);
            Assert.Equal((scenario is "cancel" or "cancel-split-control") ? "STOP_ONLY" : "RUN_ALLOWED",renewed.Body.GetProperty("directive").GetString());
            if (scenario is "cancel" or "cancel-split-control")
            {
                stopDirective = renewed.Body.GetProperty("stopDirective");
                Assert.Equal(200,(await Send("stopAck",first+"-stop-4",new { key = job.Key, directiveStateRevision = 4 })).Status);
            }
            var id = "w-"+Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(job.Key,ExecutionWire.Json)))+"-1";
            var output = new { key = job.Key, report = new { contractVersion = "1.0", executionId = job.Key.ExecutionId,
                attemptId = job.Key.AttemptId, fenceGeneration = 1, reportId = id, reportSequence = 1, type = "STDOUT", payload = new { text = "42\n" } } };
            Assert.Equal(200,(await Send("outputReport",id,output)).Status);
            Assert.Equal(200,(await Send("outputReport",id,output)).Status);
            var record = new WorkerSourceRecord(job.Key,job.ResearcherId,job.RevisionId,job.SourceDigest,job.EnvironmentDigest,job.EntryId,job.EntryPath);
            var exit = start with { Method = "VERIFIED_INITIAL_EXIT", UnixSeconds = now.AddSeconds(4).ToUnixTimeSeconds() };
            var cleanup = new WorkerCleanupObservation(1,"OWNED_RESOURCES_REMOVED",now.AddSeconds(5).ToUnixTimeSeconds(),0);
            var evidence = new WorkerNativeEvidence(record,"Succeeded",null,null,stopDirective,0,false,true,null,true,true,false,"Complete",
                "42\n","",3,3,1000,1024,3,0,3,0,null,scenario == "wrong-image" ? "sha256:"+new string('d',64) : image,cleanup,start,exit);
            if (scenario == "failure")
            {
                evidence = evidence with { Outcome = "Failed", ProcessExitCode = 7 };
            }
            if (scenario == "cancel-split-control")
            {
                evidence = evidence with { Outcome = "StoppedByControl", StopReason = "UserCancelled",
                    ControlSignal = "CoordinatorStopOrFinalize", ProcessExitCode = 137 };
            }
            if (scenario == "unbound-control")
            {
                evidence = evidence with { Outcome = "StoppedByControl", StopReason = "UserCancelled",
                    ControlSignal = "CoordinatorStopOrFinalize", ProcessExitCode = 137 };
            }
            if (scenario.StartsWith("renewal-unavailable", StringComparison.Ordinal))
            {
                evidence = evidence with
                {
                    Outcome = "StoppedByControl",
                    StopReason = scenario switch
                    {
                        "renewal-unavailable-legacy" => "UserCancelled",
                        "renewal-unavailable-normalized" => "InfrastructureFailure",
                        _ => null
                    },
                    ControlSignal = "ExecutionRenewalUnavailable",
                    ProcessExitCode = 137
                };
                if (scenario == "renewal-unavailable-no-cleanup")
                    evidence = evidence with { CleanupObservation = null };
                // A normally successful exit must still be rejected if it carries
                // a contradictory renewal-unavailable control signal.
                if (scenario == "renewal-unavailable-wrong-outcome")
                    evidence = evidence with { Outcome = "Succeeded", ProcessExitCode = 0 };
            }
            clock.Current = now.AddSeconds(6);
            var acceptedRenewalFailure = scenario is "renewal-unavailable" or "renewal-unavailable-legacy" or "renewal-unavailable-normalized";
            var accepted = acceptedRenewalFailure || scenario is "success" or "failure" or "cancel" or "cancel-split-control" or "environment-coordination";
            Assert.Equal(accepted ? 200 : 503,(await Send("result",first+"-result",evidence)).Status);
            Assert.Equal(accepted ? 200 : 503,(await Send("result",first+"-result",evidence)).Status);
            Assert.Equal(409,(await Send("result",first+"-result",evidence with { CpuUsageUsec = 2000 })).Status);
            await using (var db = await OpenAsync())
            {
                var attempt = await db.ResearchExecutionAttempts.SingleAsync(x => x.ExecutionId == executionId);
                Assert.Equal(accepted,attempt.ReleasedAtUtc.HasValue); Assert.Equal(!accepted,attempt.Quarantined);
                var expectedState = scenario switch
                {
                    "success" or "environment-coordination" => "SUCCEEDED",
                    "failure" or "renewal-unavailable" or "renewal-unavailable-legacy" or "renewal-unavailable-normalized" => "FAILED",
                    "cancel" or "cancel-split-control" => "CANCELLED",
                    _ => "RECONCILING"
                };
                var result = await Service(db).ResultAsync(owner, executionId, default);
                Assert.Equal(accepted ? 200 : 409, result.Status);
                if (accepted)
                {
                    var terminal = Body(result);
                    Assert.True(terminal.GetProperty("process").GetProperty("launched").GetBoolean());
                    await AssertStatusAsync(db, executionId, expectedState, start.Timestamp, terminal);
                    if (scenario == "failure")
                    {
                        Assert.Equal(7, terminal.GetProperty("process").GetProperty("exitCode").GetInt32());
                        Assert.True(terminal.TryGetProperty("error", out _));
                    }
                    if (acceptedRenewalFailure)
                    {
                        Assert.Equal("FAILED", terminal.GetProperty("state").GetString());
                        Assert.Equal("INFRASTRUCTURE_FAILURE", terminal.GetProperty("stopReason").GetString());
                        var infrastructureError = terminal.GetProperty("error");
                        Assert.Equal("INFRASTRUCTURE_FAILURE", infrastructureError.GetProperty("code").GetString());
                        Assert.False(infrastructureError.GetProperty("retryable").GetBoolean());
                        Assert.Equal(137, terminal.GetProperty("process").GetProperty("exitCode").GetInt32());
                        Assert.True(terminal.GetProperty("process").GetProperty("launched").GetBoolean());
                        Assert.Equal(1L, attempt.FenceGeneration);
                        Assert.False(attempt.Quarantined);
                        Assert.NotNull(attempt.ReleasedAtUtc);
                        Assert.Equal(1, await db.ResearchWorkerDeliveries.CountAsync(x => x.AttemptId == attempt.Id && x.Operation == "result" && x.Acknowledged));
                    }
                    var page = Body(await Service(db).EventsAsync(owner,executionId,0,100,default));
                    var events = page.GetProperty("events").EnumerateArray().ToArray();
                    Assert.Equal("42\n",Assert.Single(events,x => x.GetProperty("type").GetString() == "STDOUT").GetProperty("payload").GetProperty("text").GetString());
                    for (var n = 0; n < events.Length; n++) Assert.Equal(n+1L,events[n].GetProperty("eventSequence").GetInt64());
                    Assert.Equal("EXECUTION_COMPLETED",events[^1].GetProperty("type").GetString());
                    Assert.Equal(404,(await Service(db).ResultAsync(Guid.NewGuid(),executionId,default)).Status);
                }
                else
                {
                    await AssertStatusAsync(db, executionId, expectedState,
                        scenario == "missing-start" ? null : start.Timestamp);
                }
            }
            if (options.EnableEnvironmentCoordination)
            {
                var wait = await Send("environmentSync",blocked+"-environment",Inventory("MISSING"));
                Assert.Equal(200,wait.Status); Assert.False(wait.Body.GetProperty("claimAllowed").GetBoolean());
                Assert.Equal(JsonValueKind.Null,wait.Body.GetProperty("prepareDigest").ValueKind);
                await using var db = await OpenAsync();
                Assert.False(await db.ResearchEnvironmentPreflights.AnyAsync(x => x.WorkerId == worker && x.Current));
            }
        }
        finally
        {
            await using var db = await OpenAsync(); await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_environment_preflights WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_environment_identities WHERE digest = {environment.Digest}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_deliveries WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_renewal_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_claim_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_attempts WHERE worker_id = {worker} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_events WHERE execution_id IN (SELECT id FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId})");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_executions WHERE owner_user_id = {owner} AND project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_workers WHERE id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE research_projects SET current_revision_id = NULL, current_revision_number = 0 WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM workspace_revisions WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM source_archives WHERE project_id = {projectId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_projects WHERE id = {projectId} AND owner_user_id = {owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id = {owner}");
            await tx.CommitAsync();
        }
    }

}
