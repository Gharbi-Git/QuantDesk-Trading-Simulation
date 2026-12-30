using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchWorkerEvidenceTests
{
    private static JsonDocument Fixtures() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"ResearchWorkerTerminalFixtures.json")));
    private static WorkerDeliveryRequest Parse(string operation, string id, object payload) => WorkerPrivateProtocol.Parse(JsonSerializer.SerializeToUtf8Bytes(
        new { protocol = "qd-local-worker-v1", operation, requestId = id, payload },ExecutionWire.Json));
    [Fact]
    public void TerminalMapperMatchesPythonReferenceBatches()
    {
        using var fixtures = Fixtures();
        foreach (var f in fixtures.RootElement.EnumerateArray())
        {
            var evidence = WorkerNativeEvidence.Parse(f.GetProperty("evidence"));
            var facts = f.GetProperty("facts").Deserialize<QecResolvedFacts>(ExecutionWire.Json)!;
            var expected = f.GetProperty("expected");
            var reports = QecTerminalMapper.Build(evidence,facts);
            Assert.Equal(expected.GetArrayLength(),reports.Count);
            for (var i=0;i<reports.Count;i++) Assert.True(JsonElement.DeepEquals(expected[i],reports[i]),$"{f.GetProperty("name").GetString()} report {i+1}");
        }
    }
    [Fact]
    public void TerminalMappingRequiresRealBoundFactsAndExactChronology()
    {
        using var f = Fixtures(); var first = f.RootElement[0];
        var e = WorkerNativeEvidence.Parse(first.GetProperty("evidence"));
        var facts = first.GetProperty("facts").Deserialize<QecResolvedFacts>(ExecutionWire.Json)!;
        Assert.Throws<JsonException>(() => QecTerminalMapper.Build(e with { RequiresReconciliation = true },facts));
        foreach (var signal in new[] { "CoordinationAuthorityLost", "OwnershipAuthorityLost", "CoordinationAuthorityUnverified" })
            Assert.Throws<JsonException>(() => QecTerminalMapper.Build(e with { ControlSignal = signal }, facts));
        Assert.Throws<JsonException>(() => QecTerminalMapper.Build(e,facts with { Key = facts.Key with { FenceGeneration = 2 } }));
        Assert.Throws<JsonException>(() => QecTerminalMapper.Build(e,facts with { ProcessStartedRef = null }));
        Assert.Throws<JsonException>(() => QecTerminalMapper.Build(e with { OomKilled = true },facts));
        Assert.Throws<JsonException>(() => QecTerminalMapper.Build(e with { SourceDisposed = false },facts));
        Assert.Throws<JsonException>(() => QecTerminalMapper.Build(e,facts with { Process = facts.Process with { StartedAt = "2026-12-10T00:00:00.000000001Z", ExitedAt = "2026-12-10T00:00:00.000000000Z" } }));
        Assert.True(QecObservationTime.Parse("2026-12-10T00:00:00.000000001Z").CompareTo(QecObservationTime.Parse("2026-12-10T00:00:00Z")) > 0);
    }
    [Theory]
    [InlineData("{\"protocol\":\"qd-local-worker-v1\",\"operation\":\"health\",\"requestId\":\"r\",\"payload\":{\"workerId\":\"w\",\"workerId\":\"x\"}}")]
    [InlineData("{\"protocol\":\"qd-local-worker-v1\",\"operation\":\"renew\",\"requestId\":\"r\",\"payload\":{\"executionId\":\"e\",\"attemptId\":\"a\",\"workerId\":\"w\",\"fenceGeneration\":0}}")]
    [InlineData("{\"protocol\":\"qd-local-worker-v1\",\"operation\":\"health\",\"requestId\":\"r\",\"payload\":{\"workerId\":\"w\",\"unknown\":1}}")]
    [InlineData("{\"protocol\":\"qd-local-worker-v1\",\"operation\":\"health\",\"requestId\":\"r\",\"payload\":{\"workerId\":\"\\ud800\"}}")]
    public void MalformedPrivateRequestsAreRejected(string json) => Assert.Throws<JsonException>(() => WorkerPrivateProtocol.Parse(Encoding.UTF8.GetBytes(json)));
    [Fact]
    public void WorkerOperationsBindExactAttemptAndOutputReportIdentity()
    {
        var key = new WorkerAttemptKey("e","a","w",1);
        var id = "w-"+Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(key,ExecutionWire.Json)))+"-1";
        var report = new { contractVersion = "1.0", executionId = "e", attemptId = "a", fenceGeneration = 1, reportId = id, reportSequence = 1, type = "STDOUT", payload = new { text = "é🙂" } };
        var request = Parse("outputReport",id,new { key,report });
        Assert.Equal(key,request.Key); Assert.Equal(6,request.Output!.Bytes);
        Assert.Throws<JsonException>(() => Parse("outputReport","wrong",new { key,report }));
        Assert.Throws<JsonException>(() => Parse("outputReport",id,new { key = key with { FenceGeneration = 2 },report }));
        Assert.Equal(key,Parse("renew","renew-1",key).Key);
        Assert.Equal(key,Parse("progress","progress-1",new { key,phase = "Preparing" }).Key);
        Assert.Equal(key,Parse("stopAck","stop-1",new { key,directiveStateRevision = 3 }).Key);
        Assert.Equal(key,Parse("decline","decline-1",new { key,reason = "EnvironmentNotReady" }).Key);
        Assert.Equal("w",Parse("claim","claim-1",new { workerId = "w",freeSlots = 2,capabilities = new[]{"python-entrypoint","process-output","cancellation"} }).WorkerId);
        Assert.Equal("w",Parse("resolveClaim","resolve-1",new { workerId = "w",claimId = "claim-1" }).WorkerId);
    }
    [Fact]
    public void CleanupObservationIsOptionalVersionedAndPhysicallyConsistent()
    {
        using var fixtures = Fixtures();
        var launched = WorkerNativeEvidence.Parse(fixtures.RootElement[0].GetProperty("evidence"));
        Assert.Null(launched.CleanupObservation);
        var observation = new WorkerCleanupObservation(1,"NEVER_ALLOCATED",1796947200,123456789);
        Assert.EndsWith(".123456789Z",observation.Timestamp,StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => WorkerNativeEvidence.Parse(JsonSerializer.SerializeToElement(launched with { CleanupObservation = observation },ExecutionWire.Json)));
        var noAllocation = launched with { Outcome = "PreparationFailed", StopReason = null, StopDirective = null, GateReleased = false, NeverAllocated = true,
            SandboxRemoved = false, SourceDisposed = false, ProcessExitCode = null, OomKilled = null, CaptureStatus = "NotApplicable",
            Stdout = "", Stderr = "", ObservedBytes = 0, CapturedBytes = 0, StdoutObservedBytes = 0, StderrObservedBytes = 0, StdoutCapturedBytes = 0,
            StderrCapturedBytes = 0, CpuUsageUsec = null, MemoryLastBytes = null, CaptureIssue = null, RuntimeImageId = null, CleanupObservation = observation };
        var wire = JsonSerializer.SerializeToElement(noAllocation,ExecutionWire.Json);
        Assert.Equal(observation,WorkerNativeEvidence.Parse(wire).CleanupObservation);
        Assert.False(wire.GetProperty("cleanupObservation").TryGetProperty("timestamp",out _));
        Assert.Throws<JsonException>(() => WorkerNativeEvidence.Parse(JsonSerializer.SerializeToElement(noAllocation with { CleanupObservation = observation with { Version = 2 } },ExecutionWire.Json)));
        Assert.Throws<JsonException>(() => WorkerNativeEvidence.Parse(JsonSerializer.SerializeToElement(noAllocation with { CleanupObservation = observation with { Nanoseconds = 1000000000 } },ExecutionWire.Json)));
    }

    [Fact]
    public void EnvironmentPreflightFixtureIsBoundAndStrict()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"ResearchWorkerAssignmentFixture.json")));
        var request = WorkerPrivateProtocol.Parse(Encoding.UTF8.GetBytes(fixture.RootElement.GetProperty("environmentSync").GetRawText()));
        var reply = fixture.RootElement.GetProperty("environmentSyncReply");
        Assert.Equal("environmentSync",request.Operation);
        Assert.Equal(request.WorkerId,reply.GetProperty("workerId").GetString());
        Assert.Equal(request.RequestId,reply.GetProperty("requestId").GetString());
        Assert.Equal(request.Payload.GetProperty("environmentDigest").GetString(),reply.GetProperty("prepareDigest").GetString());
        Assert.False(reply.GetProperty("claimAllowed").GetBoolean());
        var raw = request.Payload.GetRawText();
        using var malformed = JsonDocument.Parse(raw.Replace("MISSING","PREPARED",StringComparison.Ordinal));
        Assert.Throws<JsonException>(() => Parse("environmentSync",request.RequestId,malformed.RootElement));
        Assert.Throws<JsonException>(() => Parse("environmentSync",request.RequestId,new { workerId = request.WorkerId, environmentDigest = "invalid", runtimeImageId = request.Payload.GetProperty("runtimeImageId").GetString(), state = "MISSING", canPrepare = true }));
        Assert.False(new ResearchAssignmentAcceptanceOptions(true,"w",Guid.NewGuid(),request.Payload.GetProperty("environmentDigest").GetString()!,EnableEnvironmentCoordination:true).Valid);
    }

    [Fact]
    public void AssignmentWireFixtureMatchesRustJobShape()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "ResearchWorkerAssignmentFixture.json")));
        var expected = fixture.RootElement.GetProperty("claim").GetProperty("job");
        var job = expected.Deserialize<ResearchWorkerAssignment>(ExecutionWire.Json)!;
        Assert.NotNull(job);
        Assert.True(JsonElement.DeepEquals(expected, JsonSerializer.SerializeToElement(job, ExecutionWire.Json)));
        Assert.Equal(job.SourceDigest, "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(job.ArchiveHex))));
        Assert.Equal("models/analyse_é.py", job.EntryPath);
        Assert.Equal("STOP_ONLY", fixture.RootElement.GetProperty("lease").GetProperty("directive").GetString());
        Assert.False(ResearchAssignmentAcceptanceOptions.Disabled.Valid);
        Assert.True(new ResearchAssignmentAcceptanceOptions(true, job.Key.WorkerId, Guid.NewGuid(), job.EnvironmentDigest).Valid);
    }

    [Fact]
    public void ObservedProcessWireBindsPinnedIdentityAndChronology()
    {
        using var fixtures = Fixtures();
        var evidence = WorkerNativeEvidence.Parse(fixtures.RootElement[0].GetProperty("evidence"));
        var start = new WorkerProcessObservation(1,"PINNED_SCRIPT_ARGV",new string('a',64),321,1796947200,1);
        var exit = start with { Method = "VERIFIED_INITIAL_EXIT", Nanoseconds = 2 };
        var pair = evidence with { RuntimeImageId = "sha256:"+new string('b',64), ProcessStartObservation = start, ProcessExitObservation = exit };
        Assert.Equal(start,WorkerNativeEvidence.Parse(JsonSerializer.SerializeToElement(pair,ExecutionWire.Json)).ProcessStartObservation);
        Assert.Equal(exit,WorkerNativeEvidence.Parse(JsonSerializer.SerializeToElement(pair,ExecutionWire.Json)).ProcessExitObservation);
        Assert.Throws<JsonException>(() => WorkerNativeEvidence.Parse(JsonSerializer.SerializeToElement(pair with { ProcessExitObservation = exit with { Pid = 322 } },ExecutionWire.Json)));
        Assert.Throws<JsonException>(() => WorkerNativeEvidence.Parse(JsonSerializer.SerializeToElement(pair with { ProcessExitObservation = exit with { Nanoseconds = 0 } },ExecutionWire.Json)));
        Assert.Throws<JsonException>(() => WorkerNativeEvidence.Parse(JsonSerializer.SerializeToElement(pair with { ProcessStartObservation = null },ExecutionWire.Json)));
        Assert.Equal(evidence.Record.Key,Parse("progress","running-1",new { key = evidence.Record.Key, phase = "Running", observation = start }).Key);
        Assert.Throws<JsonException>(() => Parse("progress","running-1",new { key = evidence.Record.Key, phase = "Running" }));
        Assert.Throws<JsonException>(() => Parse("progress","running-1",new { key = evidence.Record.Key, phase = "Running", observation = start with { Method = "DOCKER_STARTED_AT" } }));
        Assert.False(new ResearchAssignmentAcceptanceOptions(true,"w",Guid.NewGuid(),pair.RuntimeImageId!,true).Valid);
        Assert.True(new ResearchAssignmentAcceptanceOptions(true,"w",Guid.NewGuid(),pair.RuntimeImageId!,true,pair.RuntimeImageId).Valid);
    }

}
