using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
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

// The worker and environment are fixture-specific. Do not run against a live
// dispatching pilot: these tests share the dedicated local M03 test database.
[Collection("Research execution coordinator database")]
public sealed class ResearchMultiProjectDispatchTests
{
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Current;
        public void Advance(int seconds) => Current = Current.AddSeconds(seconds);
    }

    private sealed record ProjectFixture(Guid Owner, Guid Project, Guid Revision, string Digest, byte[] Archive)
    {
        public ExecutionIntent Intent => new(Project, Revision, "main", null, null);
    }

    private static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(text)));

    private static JsonElement Body(ExecutionReply reply) =>
        JsonSerializer.SerializeToElement(reply.Body, ExecutionWire.Json);

    private static async Task<QuantDeskDbContext> OpenAsync()
    {
        var db = M03PostgreSqlTestDatabase.CreateContext();
        try
        {
            await M03PostgreSqlTestDatabase.VerifyDatabaseAsync(db);
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private static ResearchAssignmentAcceptanceOptions AllProjects(string worker, string digest, string image) =>
        new(true, worker, Guid.Empty, digest, EnableObservedRuns: true, RuntimeImageId: image,
            EnableRecovery: true, EnableEnvironmentCoordination: true, EnableAllProjects: true);

    [Fact]
    public void AllProjectScopeRequiresExplicitFullyObservedRecoveryEnabledConfiguration()
    {
        var digest = "sha256:" + new string('a', 64);
        var image = "sha256:" + new string('b', 64);
        var project = Guid.NewGuid();
        var all = AllProjects("worker-1", digest, image);
        Assert.True(all.Valid);
        Assert.True(all.AllowsProject(project));
        Assert.True(all.AllowsProject(Guid.NewGuid()));
        Assert.False(all.AllowsProject(Guid.Empty));

        Assert.False((all with { Enabled = false }).Valid);
        Assert.False((all with { EnableObservedRuns = false }).Valid);
        Assert.False((all with { EnableRecovery = false }).Valid);
        Assert.False((all with { EnableEnvironmentCoordination = false }).Valid);
        Assert.False((all with { RuntimeImageId = null }).Valid);
        Assert.False((all with { EnvironmentDigest = "invalid" }).Valid);
        Assert.False((all with { WorkerId = "" }).Valid);
        Assert.False((all with { ProjectId = project }).Valid);
        Assert.False((all with { EnableAllProjects = false }).Valid);

        var pilot = all with { EnableAllProjects = false, ProjectId = project };
        Assert.True(pilot.Valid);
        Assert.True(pilot.AllowsProject(project));
        Assert.False(pilot.AllowsProject(Guid.NewGuid()));
        Assert.False(ResearchAssignmentAcceptanceOptions.Disabled.AllowsProject(project));
        Assert.True(new ResearchAssignmentAcceptanceOptions(true, "worker-1", project, digest).Valid);
    }

    [Fact]
    public async Task OneWorkerExecutesAcrossProjectsAndOwnersWithScopedClaimsAndRecovery()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new TestClock(now);
        var ownerA = Guid.NewGuid();
        var ownerB = Guid.NewGuid();
        var tag = Guid.NewGuid().ToString("N");
        var worker = "all-project-" + tag;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var environment = new ApprovedExecutionEnvironment("python-default", "all-project-test",
            "fixture-" + tag, "sha256:" + Hash(tag), "3.12.0");
        var unsupported = new ApprovedExecutionEnvironment("other-profile", "other-environment",
            "fixture-" + tag, "sha256:" + Hash("other-" + tag), "3.12.0");
        ApprovedExecutionEnvironment[] environments = [environment, unsupported];
        var image = "sha256:" + Hash("image-" + tag);
        var all = AllProjects(worker, environment.Digest, image);
        var projects = new List<ProjectFixture>();

        ResearchExecutionService Service(QuantDeskDbContext db, ResearchAssignmentAcceptanceOptions? scope = null) =>
            new(db, new ZipSourceArchiveReader(), clock, environments, scope ?? all);

        async Task<ProjectFixture> CreateProjectAsync(QuantDeskDbContext db, Guid owner, string name, string code)
        {
            var project = ResearchProject.Create(owner, name, ResearchProjectTemplate.Blank, clock.Current.UtcDateTime);
            db.ResearchProjects.Add(project);
            await db.SaveChangesAsync();
            var archive = new ZipSourceArchiveWriter().Create(project.Id,
                WorkspaceSnapshot.Create([WorkspaceNode.CreateFile("main", null, "main.py", code)]), clock.Current.UtcDateTime);
            db.SourceArchives.Add(archive);
            await db.SaveChangesAsync();
            var revision = project.CreateNextRevision(null, archive, clock.Current.UtcDateTime);
            db.WorkspaceRevisions.Add(revision);
            await db.SaveChangesAsync();
            return new(owner, project.Id, revision.Id, archive.Digest, archive.GetVerifiedContent());
        }

        async Task<ExecutionReply> SendAsync(string op, string requestId, object payload,
            ResearchAssignmentAcceptanceOptions? scope = null, string? credential = null)
        {
            var request = WorkerPrivateProtocol.Parse(JsonSerializer.SerializeToUtf8Bytes(
                new { protocol = "qd-local-worker-v1", operation = op, requestId, payload }, ExecutionWire.Json));
            await using var db = await OpenAsync();
            return (op is "outputReport" or "result" or "reconciliationRequired" or "stopAck") ||
                (op == "progress" && request.Payload.GetProperty("phase").GetString() == "Running")
                ? await new ResearchWorkerDeliveryIntake(db, clock, scope ?? all).ReceiveAsync(request, credential ?? token, default)
                : await new ResearchAssignmentAcceptance(db, new ZipSourceArchiveReader(), clock, scope ?? all, environments)
                    .ExchangeAsync(request, credential ?? token, default);
        }

        object Inventory() => new { workerId = worker, environmentDigest = environment.Digest,
            runtimeImageId = image, state = "READY", canPrepare = false };
        object Claim() => new { workerId = worker, freeSlots = 1,
            capabilities = new[] { "python-entrypoint", "process-output", "cancellation", "observed-process-v1" } };

        async Task<Guid> SubmitAsync(ProjectFixture project, string idempotency)
        {
            await using var db = await OpenAsync();
            var response = await Service(db).SubmitAsync(project.Owner, project.Intent, idempotency, default);
            Assert.Equal(202, response.Status);
            clock.Advance(1);
            return Body(response).GetProperty("executionId").GetGuid();
        }

        async Task<ResearchWorkerAssignment> ClaimAsync(string requestId, ProjectFixture expected, Guid execution)
        {
            var ready = await SendAsync("environmentSync", requestId + "-environment", Inventory());
            Assert.Equal(200, ready.Status);
            Assert.True(Body(ready).GetProperty("claimAllowed").GetBoolean());
            var reply = await SendAsync("claim", requestId, Claim());
            Assert.Equal(200, reply.Status);
            var job = Body(reply).GetProperty("job").Deserialize<ResearchWorkerAssignment>(ExecutionWire.Json);
            Assert.NotNull(job);
            Assert.Equal(execution.ToString("D"), job.Key.ExecutionId);
            Assert.Equal(worker, job.Key.WorkerId);
            Assert.Equal(1L, job.Key.FenceGeneration);
            Assert.Equal(expected.Owner.ToString("D"), job.ResearcherId);
            Assert.Equal(expected.Revision.ToString("D"), job.RevisionId);
            Assert.Equal(expected.Digest, job.SourceDigest);
            Assert.Equal(expected.Archive, Convert.FromHexString(job.ArchiveHex));
            Assert.Equal(environment.Digest, job.EnvironmentDigest);
            Assert.Equal("mvp-002", job.PolicyVersion);
            return job;
        }

        static WorkerSourceRecord Record(ResearchWorkerAssignment job) =>
            new(job.Key, job.ResearcherId, job.RevisionId, job.SourceDigest, job.EnvironmentDigest, job.EntryId, job.EntryPath);

        async Task<JsonElement> AssertTerminalAsync(ProjectFixture project, Guid id, string state, bool? launched)
        {
            await using var db = await OpenAsync();
            var service = Service(db);
            var reply = await service.ResultAsync(project.Owner, id, default);
            Assert.Equal(200, reply.Status);
            var result = Body(reply);
            Assert.Equal(state, result.GetProperty("state").GetString());
            var process = result.GetProperty("process").GetProperty("launched");
            if (launched is bool value)
                Assert.Equal(value, process.GetBoolean());
            else
                Assert.Equal(JsonValueKind.Null, process.ValueKind);
            var source = result.GetProperty("reproducibility").GetProperty("source");
            Assert.Equal(project.Project, source.GetProperty("projectId").GetGuid());
            Assert.Equal(project.Revision, source.GetProperty("revisionId").GetGuid());
            Assert.Equal(project.Digest, source.GetProperty("archiveDigest").GetString());
            var status = Body(await service.GetAsync(project.Owner, id, default));
            Assert.Equal(state, status.GetProperty("state").GetString());
            Assert.Equal(result.GetProperty("resultId").GetGuid(), status.GetProperty("resultId").GetGuid());
            var page = Body(await service.EventsAsync(project.Owner, id, 0, 100, default));
            var events = page.GetProperty("events").EnumerateArray().ToArray();
            Assert.Equal("RESULT_AVAILABLE", events[^2].GetProperty("type").GetString());
            Assert.Equal("EXECUTION_COMPLETED", events[^1].GetProperty("type").GetString());
            var attempt = await db.ResearchExecutionAttempts.SingleAsync(a => a.ExecutionId == id);
            Assert.NotNull(attempt.ReleasedAtUtc);
            var other = project.Owner == ownerA ? ownerB : ownerA;
            Assert.Equal(404, (await service.GetAsync(other, id, default)).Status);
            Assert.Equal(404, (await service.ResultAsync(other, id, default)).Status);
            Assert.Equal(404, (await service.EventsAsync(other, id, 0, 100, default)).Status);
            Assert.Equal(404, (await service.CancelAsync(other, id, default)).Status);
            Assert.Equal(404, (await service.HistoryAsync(other, project.Project, 100, default)).Status);
            return result;
        }

        try
        {
            await using (var db = await OpenAsync())
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                foreach (var owner in new[] { ownerA, ownerB })
                {
                    var key = owner.ToString("N");
                    var user = new Utilisateur
                    {
                        Id = owner, KeycloakSubject = "all-project-" + key, Username = "all_project_" + key,
                        Email = key + "@example.invalid", CreatedAtUtc = now.UtcDateTime
                    };
                    user.UpdateDisplayName("Multi-project test");
                    db.Utilisateurs.Add(user);
                }
                db.ResearchExecutionWorkers.Add(ResearchExecutionWorker.Register(worker, worker, Hash(token), 1));
                await db.SaveChangesAsync();
                projects.Add(await CreateProjectAsync(db, ownerA, "Project A", "print(42)"));
                projects.Add(await CreateProjectAsync(db, ownerA, "Project B", "print(43)"));
                projects.Add(await CreateProjectAsync(db, ownerB, "Project C", "print(44)"));
                await tx.CommitAsync();
            }

            var a = projects[0];
            var b = projects[1];
            var c = projects[2];
            var pilot = all with { EnableAllProjects = false, ProjectId = a.Project };
            await using (var db = await OpenAsync())
            {
                var dispatch = new ResearchAssignmentAcceptance(db, new ZipSourceArchiveReader(), clock, all, environments);
                Assert.True(await dispatch.ReadyAsync(worker, token, default));
                Assert.False(await dispatch.ReadyAsync(worker, new string('x', 64), default));
                Assert.Equal(503, (await Service(db, pilot).SubmitAsync(ownerA, b.Intent, "wrong-scope", default)).Status);
                Assert.Equal(404, (await Service(db).SubmitAsync(ownerA, c.Intent, "wrong-owner", default)).Status);
                Assert.Equal(409, (await Service(db).SubmitAsync(ownerA, a.Intent with { RevisionId = b.Revision },
                    "wrong-revision", default)).Status);
                Assert.Equal(422, (await Service(db).SubmitAsync(ownerA, a.Intent with { EnvironmentProfileId = unsupported.ProfileId },
                    "wrong-environment", default)).Status);
                Assert.False(await db.ResearchExecutions.AnyAsync(e => e.OwnerUserId == ownerA || e.OwnerUserId == ownerB));
            }

            var executionA = await SubmitAsync(a, "intent-a");
            var executionB = await SubmitAsync(b, "intent-b");
            var executionC = await SubmitAsync(c, "intent-c");
            await using (var db = await OpenAsync())
            {
                // Changing scope must not create a duplicate execution or erase
                // the original admitted idempotency receipt.
                var replay = await Service(db, pilot).SubmitAsync(ownerA, b.Intent, "intent-b", default);
                Assert.Equal(200, replay.Status);
                Assert.Equal(executionB, Body(replay).GetProperty("executionId").GetGuid());
            }

            const string first = "100-123456789-claim-1";
            const string second = "100-123456789-claim-2";
            const string third = "100-123456789-claim-3";
            const string blocked = "100-123456789-claim-4";
            var jobA = await ClaimAsync(first, a, executionA);
            Assert.Equal(409, (await SendAsync("environmentSync", blocked + "-environment", Inventory())).Status);
            Assert.Equal(409, (await SendAsync("claim", blocked, Claim())).Status);
            // Even for the same project and environment, an old pilot scope
            // cannot replay the all-project claim or issue a new lease.
            Assert.Equal(409, (await SendAsync("claim", first, Claim(), pilot)).Status);
            Assert.Equal(409, (await SendAsync("renew", first + "-lease-0", jobA.Key, pilot)).Status);
            Assert.Equal(409, (await SendAsync("renew", first + "-lease-0",
                jobA.Key with { ExecutionId = executionB.ToString("D") })).Status);
            Assert.Equal(401, (await SendAsync("renew", first + "-lease-0", jobA.Key,
                credential: new string('x', 64))).Status);

            // Observed success on project A.
            clock.Advance(1);
            var leaseA = await SendAsync("renew", first + "-lease-0", jobA.Key);
            Assert.Equal(200, leaseA.Status);
            Assert.Equal("RUN_ALLOWED", Body(leaseA).GetProperty("directive").GetString());
            clock.Advance(1);
            var start = new WorkerProcessObservation(1, "PINNED_SCRIPT_ARGV", new string('c', 64), 123,
                clock.Current.ToUnixTimeSeconds(), 0);
            var running = new { key = jobA.Key, phase = "Running", observation = start };
            Assert.Equal(409, (await SendAsync("progress", first + "-running", running, pilot)).Status);
            Assert.Equal(200, (await SendAsync("progress", first + "-running", running)).Status);
            var reportId = "w-" + Convert.ToHexStringLower(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(jobA.Key, ExecutionWire.Json))) + "-1";
            var output = new
            {
                key = jobA.Key,
                report = new { contractVersion = "1.0", executionId = jobA.Key.ExecutionId,
                    attemptId = jobA.Key.AttemptId, fenceGeneration = 1, reportId, reportSequence = 1,
                    type = "STDOUT", payload = new { text = "42\n" } }
            };
            Assert.Equal(200, (await SendAsync("outputReport", reportId, output)).Status);
            clock.Advance(1);
            var exit = start with { Method = "VERIFIED_INITIAL_EXIT", UnixSeconds = clock.Current.ToUnixTimeSeconds() };
            clock.Advance(1);
            var cleanup = new WorkerCleanupObservation(1, "OWNED_RESOURCES_REMOVED", clock.Current.ToUnixTimeSeconds(), 0);
            var success = new WorkerNativeEvidence(Record(jobA), "Succeeded", null, null, null, 0, false, true,
                null, true, true, false, "Complete", "42\n", "", 3, 3, 1000, 1024, 3, 0, 3, 0, null, image, cleanup, start, exit);
            clock.Advance(1);
            Assert.Equal(200, (await SendAsync("result", first + "-result", success)).Status);
            Assert.Equal(200, (await SendAsync("result", first + "-result", success)).Status);
            await AssertTerminalAsync(a, executionA, "SUCCEEDED", true);

            // Same owner, different project: a prelaunch cancellation must
            // settle and release capacity without borrowing A's authority.
            // Reproduce the original bug explicitly: with only B and C
            // queued, a worker restricted to A has no eligible demand.
            var pilotWait = await SendAsync("environmentSync",
                "100-123456789-claim-5-environment", Inventory(), pilot);
            Assert.Equal(200, pilotWait.Status);
            Assert.False(Body(pilotWait).GetProperty("claimAllowed").GetBoolean());
            Assert.Equal(JsonValueKind.Null, Body(pilotWait).GetProperty("prepareDigest").ValueKind);
            var jobB = await ClaimAsync(second, b, executionB);
            await using (var db = await OpenAsync())
                Assert.Equal(200, (await Service(db).CancelAsync(ownerA, executionB, default)).Status);
            clock.Advance(1);
            var stop = await SendAsync("renew", second + "-lease-0", jobB.Key);
            Assert.Equal(200, stop.Status);
            var stopBody = Body(stop);
            Assert.Equal("STOP_ONLY", stopBody.GetProperty("directive").GetString());
            var directive = stopBody.GetProperty("stopDirective");
            var neverAllocated = new WorkerNativeEvidence(Record(jobB), "StoppedBeforePreparation", null,
                "CoordinatorStopBeforePreparation", directive, null, null, false, true, false, false, false,
                "NotApplicable", "", "", 0, 0, null, null, 0, 0, 0, 0, null, null,
                new(1, "NEVER_ALLOCATED", clock.Current.ToUnixTimeSeconds(), 0));
            clock.Advance(1);
            Assert.Equal(409, (await SendAsync("result", second + "-result",
                neverAllocated with { Record = Record(jobB) with { RevisionId = a.Revision.ToString("D") } })).Status);
            Assert.Equal(200, (await SendAsync("result", second + "-result", neverAllocated)).Status);
            await AssertTerminalAsync(b, executionB, "CANCELLED", false);

            // Different owner: recover a cancelled execution after a lost
            // launch history, only after expiry and exclusive recovery proof.
            var jobC = await ClaimAsync(third, c, executionC);
            clock.Advance(1);
            Assert.Equal(200, (await SendAsync("renew", third + "-lease-0", jobC.Key)).Status);
            await using (var db = await OpenAsync())
            {
                Assert.Equal(404, (await Service(db).CancelAsync(ownerA, executionC, default)).Status);
                Assert.Equal(200, (await Service(db).CancelAsync(ownerB, executionC, default)).Status);
            }
            const string recovery = "200-123456789-recovery-0";
            Assert.Equal(409, (await SendAsync("recoverGrant", recovery, Record(jobC))).Status);
            clock.Advance(20);
            Assert.Equal(409, (await SendAsync("recoverGrant", recovery,
                Record(jobC) with { ResearcherId = ownerA.ToString("D") })).Status);
            var grant = await SendAsync("recoverGrant", recovery, Record(jobC));
            Assert.Equal(200, grant.Status);
            Assert.Equal(jobC, Body(grant).GetProperty("job").Deserialize<ResearchWorkerAssignment>(ExecutionWire.Json));
            Assert.Equal(409, (await SendAsync("renew", third + "-lease-0", jobC.Key)).Status);
            clock.Advance(1);
            var recovered = new WorkerNativeEvidence(Record(jobC), "RecoveredAfterWorkerLoss", null, null, null,
                null, null, false, null, true, true, false, "Unavailable", "", "", 0, 0, null, null, 0, 0, 0, 0,
                null, null, new(1, "RECOVERY_INVENTORY_ABSENT", clock.Current.ToUnixTimeSeconds(), 0));
            Assert.Equal(200, (await SendAsync("recovered", recovery + "-evidence", recovered)).Status);
            Assert.Equal(200, (await SendAsync("recovered", recovery + "-evidence", recovered)).Status);
            var recoveredResult = await AssertTerminalAsync(c, executionC, "CANCELLED", null);
            Assert.Equal("UNKNOWN", recoveredResult.GetProperty("process").GetProperty("launchStatus").GetString());

            await using (var db = await OpenAsync())
            {
                Assert.Equal(3, await db.ResearchExecutionAttempts.CountAsync(x => x.WorkerId == worker));
                Assert.False(await db.ResearchExecutionAttempts.AnyAsync(x => x.WorkerId == worker && x.ReleasedAtUtc == null));
            }
            var idle = await SendAsync("environmentSync", "100-123456789-claim-6-environment", Inventory());
            Assert.Equal(200, idle.Status);
            Assert.False(Body(idle).GetProperty("claimAllowed").GetBoolean());
        }
        finally
        {
            // Delete only exact fixture identities, never unrelated pilot data.
            await using var db = await OpenAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_environment_preflights WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_environment_identities WHERE digest = {environment.Digest}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_deliveries WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_renewal_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_worker_claim_receipts WHERE worker_id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_attempts WHERE worker_id = {worker}");
            foreach (var p in projects)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_events WHERE execution_id IN (SELECT id FROM research_executions WHERE owner_user_id = {p.Owner} AND project_id = {p.Project})");
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_executions WHERE owner_user_id = {p.Owner} AND project_id = {p.Project}");
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE research_projects SET current_revision_id = NULL, current_revision_number = 0 WHERE id = {p.Project} AND owner_user_id = {p.Owner}");
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM workspace_revisions WHERE project_id = {p.Project}");
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM source_archives WHERE project_id = {p.Project}");
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_projects WHERE id = {p.Project} AND owner_user_id = {p.Owner}");
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM research_execution_workers WHERE id = {worker}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id = {ownerA} OR id = {ownerB}");
            await tx.CommitAsync();
        }
    }
}
