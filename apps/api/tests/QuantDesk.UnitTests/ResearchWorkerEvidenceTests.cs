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
}
