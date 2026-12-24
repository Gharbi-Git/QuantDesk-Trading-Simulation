using System.Text;
using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using static QuantDesk.Modules.StrategyRegistry.Application.Execution.WorkerPrivateProtocol;

namespace QuantDesk.Modules.StrategyRegistry.Application.Execution;

public sealed record WorkerAttemptKey(string ExecutionId, string AttemptId, string WorkerId, long FenceGeneration);
public sealed record WorkerSourceRecord(WorkerAttemptKey Key, string ResearcherId, string RevisionId, string SourceDigest,
    string EnvironmentDigest, string EntryId, string EntryPath);
public sealed record WorkerOutputCandidate(string ReportId, long Sequence, string Channel, string Text, int Bytes);
public sealed record WorkerDeliveryRequest(string Operation, string RequestId, string WorkerId, WorkerAttemptKey? Key,
    WorkerSourceRecord? Record, WorkerOutputCandidate? Output, JsonElement Payload);

// Private v1 adapter, not the public QEC schema. Only the actual Serde shapes
// are accepted. No operation described here implies permission to execute.
public static class WorkerPrivateProtocol
{
    public const int MaxMessage = 24 * 1024 * 1024;
    public const int MaxRawOutput = 1024 * 1024;
    public const long MaxSafeInteger = 9007199254740991;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static void Require(bool ok) { if (!ok) throw new JsonException("Invalid private worker message."); }
    internal static void Shape(JsonElement e, string required, string optional = "")
    {
        Require(e.ValueKind == JsonValueKind.Object);
        var remaining = required.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var allowed = remaining.Concat(optional.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
        foreach (var p in e.EnumerateObject()) { Require(allowed.Remove(p.Name)); remaining.Remove(p.Name); }
        Require(remaining.Count == 0);
    }
    internal static JsonElement Get(JsonElement e, string name) => e.TryGetProperty(name, out var p) ? p : throw new JsonException("Missing property.");
    internal static string Text(JsonElement e, int max)
    {
        Require(e.ValueKind == JsonValueKind.String);
        string s;
        try { s = e.GetString()!; }
        catch (InvalidOperationException) { throw new JsonException("Invalid Unicode string."); }
        Require(Bytes(s) <= max);
        return s;
    }
    internal static int Bytes(string s)
    {
        try { return StrictUtf8.GetByteCount(s); }
        catch (EncoderFallbackException) { throw new JsonException("Invalid Unicode scalar."); }
    }
    internal static string Id(JsonElement e) { var s = Text(e, 128); Require(ExecutionWire.Identifier(s)); return s; }
    internal static string Digest(JsonElement e) { var s = Text(e, 71); Require(ExecutionWire.Digest(s)); return s; }
    internal static long Number(JsonElement e, long min = 0, long max = MaxSafeInteger)
    {
        if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt64(out var n) || n < min || n > max) throw new JsonException("Invalid integer.");
        return n;
    }
    internal static bool Bool(JsonElement e) { Require(e.ValueKind is JsonValueKind.True or JsonValueKind.False); return e.GetBoolean(); }
    internal static bool? OptionalBool(JsonElement e, string k) => !e.TryGetProperty(k, out var p) || p.ValueKind == JsonValueKind.Null ? null : Bool(p);
    internal static long? OptionalNumber(JsonElement e, string k, long min = 0, long max = MaxSafeInteger) => !e.TryGetProperty(k, out var p) || p.ValueKind == JsonValueKind.Null ? null : Number(p, min, max);
    internal static string? OptionalText(JsonElement e, string k, int max) => !e.TryGetProperty(k, out var p) || p.ValueKind == JsonValueKind.Null ? null : Text(p, max);
    internal static WorkerAttemptKey Key(JsonElement e)
    {
        Shape(e, "executionId attemptId workerId fenceGeneration");
        return new(Id(Get(e,"executionId")), Id(Get(e,"attemptId")), Id(Get(e,"workerId")), Number(Get(e,"fenceGeneration"), 1));
    }
    internal static WorkerSourceRecord Record(JsonElement e)
    {
        Shape(e, "key researcherId revisionId sourceDigest environmentDigest entryId entryPath");
        var path = Text(Get(e,"entryPath"), 512); Require(path.Length > 0);
        return new(Key(Get(e,"key")), Id(Get(e,"researcherId")), Id(Get(e,"revisionId")), Digest(Get(e,"sourceDigest")), Digest(Get(e,"environmentDigest")), Id(Get(e,"entryId")), path);
    }
    internal static bool IsStop(string? s) => s is "USER_CANCELLED" or "DEADLINE_EXCEEDED" or "RESOURCE_LIMIT" or "POLICY_REVOKED" or "INFRASTRUCTURE_FAILURE";
    internal static void StopDirective(JsonElement e)
    {
        Shape(e, "reason requestedAt stateRevision");
        Require(IsStop(Text(Get(e,"reason"),32)));
        _ = QecObservationTime.Parse(Text(Get(e,"requestedAt"),40));
        _ = Number(Get(e,"stateRevision"),1);
    }
    internal static WorkerOutputCandidate Output(JsonElement e, WorkerAttemptKey key, string requestId)
    {
        Shape(e, "contractVersion executionId attemptId fenceGeneration reportId reportSequence type payload");
        Require(Text(Get(e,"contractVersion"),3) == "1.0" && Id(Get(e,"executionId")) == key.ExecutionId && Id(Get(e,"attemptId")) == key.AttemptId && Number(Get(e,"fenceGeneration"),1) == key.FenceGeneration);
        var reportId = Id(Get(e,"reportId")); Require(reportId == requestId);
        var seq = Number(Get(e,"reportSequence"),1,4096);
        var keyBytes = JsonSerializer.SerializeToUtf8Bytes(key, ExecutionWire.Json);
        var expected = $"w-{Convert.ToHexStringLower(SHA256.HashData(keyBytes))}-{seq.ToString(CultureInfo.InvariantCulture)}";
        Require(reportId == expected);
        var channel = Text(Get(e,"type"),6); Require(channel is "STDOUT" or "STDERR");
        var p = Get(e,"payload"); Shape(p,"text"); var text = Text(Get(p,"text"),16384); Require(text.Length > 0);
        return new(reportId, seq, channel, text, Bytes(text));
    }
    public static WorkerDeliveryRequest Parse(ReadOnlySpan<byte> bytes)
    {
        Require(bytes.Length <= MaxMessage);
        using var doc = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
        var root = doc.RootElement; Shape(root,"protocol operation requestId payload");
        Require(Text(Get(root,"protocol"),32) == "qd-local-worker-v1");
        var op = Text(Get(root,"operation"),32); var id = Id(Get(root,"requestId")); var p = Get(root,"payload");
        Require(bytes.Length <= (op is "result" or "reconciliationRequired" or "recovered" ? MaxMessage : op == "outputReport" ? 128*1024 : 64*1024));
        WorkerAttemptKey? key = null; WorkerSourceRecord? record = null; WorkerOutputCandidate? output = null; string worker;
        switch (op)
        {
            case "health": Shape(p,"workerId"); worker = Id(Get(p,"workerId")); break;
            case "claim":
                Shape(p,"workerId freeSlots capabilities"); worker = Id(Get(p,"workerId")); _ = Number(Get(p,"freeSlots"),0,32);
                var caps = Get(p,"capabilities"); Require(caps.ValueKind == JsonValueKind.Array && caps.GetArrayLength() <= 32);
                var unique = new HashSet<string>(StringComparer.Ordinal);
                foreach (var c in caps.EnumerateArray()) Require(unique.Add(Id(c)));
                break;
            case "environmentSync":
                Shape(p,"workerId environmentDigest runtimeImageId state canPrepare"); worker = Id(Get(p,"workerId"));
                _ = Digest(Get(p,"environmentDigest")); _ = Digest(Get(p,"runtimeImageId"));
                var state = Text(Get(p,"state"),16); var canPrepare = Bool(Get(p,"canPrepare"));
                Require(state == "MISSING" || (state == "READY" && !canPrepare)); break;
            case "resolveClaim": Shape(p,"workerId claimId"); worker = Id(Get(p,"workerId")); _ = Id(Get(p,"claimId")); break;
            case "renew": key = Key(p); worker = key.WorkerId; break;
            case "recoverGrant": record = Record(p); key = record.Key; worker = key.WorkerId; break;
            case "decline": Shape(p,"key reason"); key = Key(Get(p,"key")); worker = key.WorkerId;
                Require(Text(Get(p,"reason"),32) is "WorkerDraining" or "InvalidAssignment" or "EnvironmentNotReady" or "CapacityUnavailable"); break;
            case "progress":
                Shape(p,"key phase","observation");
                key = Key(Get(p,"key")); worker = key.WorkerId;
                if (Text(Get(p,"phase"),32) == "Running") { Shape(p,"key phase observation"); _ = WorkerProcessObservation.Parse(Get(p,"observation"),"PINNED_SCRIPT_ARGV"); }
                else { Shape(p,"key phase"); Require(Text(Get(p,"phase"),32) == "Preparing"); }
                break;
            case "stopAck": Shape(p,"key directiveStateRevision"); key = Key(Get(p,"key")); worker = key.WorkerId; _ = Number(Get(p,"directiveStateRevision"),1); break;
            case "outputReport": Shape(p,"key report"); key = Key(Get(p,"key")); worker = key.WorkerId; output = Output(Get(p,"report"),key,id); break;
            case "result": case "reconciliationRequired": case "recovered":
                var evidence = WorkerNativeEvidence.Parse(p); record = evidence.Record; key = record.Key; worker = key.WorkerId;
                Require(op != "result" || !evidence.RequiresReconciliation);
                Require(op != "reconciliationRequired" || evidence.RequiresReconciliation); break;
            default: throw new JsonException("Unsupported worker operation.");
        }
        return new(op,id,worker,key,record,output,p.Clone());
    }
}

public sealed record WorkerCleanupObservation(int Version, string Method, long UnixSeconds, int Nanoseconds)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Timestamp => DateTimeOffset.FromUnixTimeSeconds(UnixSeconds).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + "." + Nanoseconds.ToString("D9", CultureInfo.InvariantCulture) + "Z";
}

// Observation timestamps are host readings after identity verification, not exact kernel transition times.
public sealed record WorkerProcessObservation(int Version, string Method, string RuntimeId, int Pid, long UnixSeconds, int Nanoseconds)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Timestamp => new WorkerCleanupObservation(Version, Method, UnixSeconds, Nanoseconds).Timestamp;
    public static WorkerProcessObservation Parse(JsonElement value, string expectedMethod)
    {
        Shape(value,"version method runtimeId pid unixSeconds nanoseconds");
        var method = Text(Get(value,"method"),32); Require(method == expectedMethod);
        var runtime = Text(Get(value,"runtimeId"),64);
        Require(runtime.Length == 64 && runtime.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'));
        return new((int)Number(Get(value,"version"),1,1), method, runtime, (int)Number(Get(value,"pid"),1,int.MaxValue),
            Number(Get(value,"unixSeconds"),0,253402300799L), (int)Number(Get(value,"nanoseconds"),0,999999999));
    }
}

public sealed record WorkerNativeEvidence(WorkerSourceRecord Record, string Outcome, string? StopReason,
    string? ControlSignal, JsonElement? StopDirective, int? ProcessExitCode, bool? OomKilled, bool GateReleased,
    bool? NeverAllocated, bool SandboxRemoved, bool SourceDisposed, bool RequiresReconciliation, string CaptureStatus,
    string Stdout, string Stderr, long ObservedBytes, long CapturedBytes, long? CpuUsageUsec, long? MemoryLastBytes,
    long StdoutObservedBytes, long StderrObservedBytes, long StdoutCapturedBytes, long StderrCapturedBytes,
    string? CaptureIssue, string? RuntimeImageId, WorkerCleanupObservation? CleanupObservation = null,
    WorkerProcessObservation? ProcessStartObservation = null, WorkerProcessObservation? ProcessExitObservation = null,
    string? WorkspaceTarHex = null)
{
    public static WorkerNativeEvidence Parse(JsonElement p)
    {
        Shape(p, "record outcome gateReleased sandboxRemoved sourceDisposed requiresReconciliation captureStatus stdout stderr observedBytes capturedBytes stdoutObservedBytes stderrObservedBytes stdoutCapturedBytes stderrCapturedBytes",
            "stopReason controlSignal stopDirective processExitCode oomKilled neverAllocated cpuUsageUsec memoryLastBytes captureIssue runtimeImageId cleanupObservation processStartObservation processExitObservation workspaceTarHex");
        JsonElement? directive = null;
        if (p.TryGetProperty("stopDirective", out var d) && d.ValueKind != JsonValueKind.Null) { WorkerPrivateProtocol.StopDirective(d); directive = d.Clone(); }
        WorkerCleanupObservation? cleanup = null;
        if (p.TryGetProperty("cleanupObservation", out var c) && c.ValueKind != JsonValueKind.Null)
        {
            Shape(c,"version method unixSeconds nanoseconds");
            var version = Number(Get(c,"version"),1,1);
            var method = Text(Get(c,"method"),32);
            Require(method is "NEVER_ALLOCATED" or "OWNED_RESOURCES_REMOVED" or "RECOVERY_INVENTORY_ABSENT");
            cleanup = new((int)version,method,Number(Get(c,"unixSeconds"),0,253402300799L),(int)Number(Get(c,"nanoseconds"),0,999999999));
        }
        WorkerProcessObservation? started = null, exited = null;
        if (p.TryGetProperty("processStartObservation",out var s) && s.ValueKind != JsonValueKind.Null) started = WorkerProcessObservation.Parse(s,"PINNED_SCRIPT_ARGV");
        if (p.TryGetProperty("processExitObservation",out var x) && x.ValueKind != JsonValueKind.Null) exited = WorkerProcessObservation.Parse(x,"VERIFIED_INITIAL_EXIT");
        var exit = OptionalNumber(p,"processExitCode",int.MinValue,int.MaxValue);
        var e = new WorkerNativeEvidence(WorkerPrivateProtocol.Record(Get(p,"record")), Text(Get(p,"outcome"),64), OptionalText(p,"stopReason",64), OptionalText(p,"controlSignal",64), directive,
            exit.HasValue ? (int)exit.Value : null, OptionalBool(p,"oomKilled"), Bool(Get(p,"gateReleased")), OptionalBool(p,"neverAllocated"),
            Bool(Get(p,"sandboxRemoved")), Bool(Get(p,"sourceDisposed")), Bool(Get(p,"requiresReconciliation")), Text(Get(p,"captureStatus"),32),
            Text(Get(p,"stdout"),3*MaxRawOutput), Text(Get(p,"stderr"),3*MaxRawOutput), Number(Get(p,"observedBytes")), Number(Get(p,"capturedBytes"),0,MaxRawOutput),
            OptionalNumber(p,"cpuUsageUsec"), OptionalNumber(p,"memoryLastBytes"), Number(Get(p,"stdoutObservedBytes")), Number(Get(p,"stderrObservedBytes")),
            Number(Get(p,"stdoutCapturedBytes"),0,MaxRawOutput), Number(Get(p,"stderrCapturedBytes"),0,MaxRawOutput), OptionalText(p,"captureIssue",128), OptionalText(p,"runtimeImageId",128), cleanup, started, exited, OptionalText(p,"workspaceTarHex",16*1024*1024));
        Require(e.Outcome.Length > 0 && e.CaptureStatus is ("Complete" or "Partial" or "Unavailable" or "NotApplicable"));
        Require(e.StdoutCapturedBytes <= e.StdoutObservedBytes && e.StderrCapturedBytes <= e.StderrObservedBytes &&
            e.StdoutCapturedBytes + e.StderrCapturedBytes == e.CapturedBytes && e.StdoutObservedBytes + e.StderrObservedBytes == e.ObservedBytes);
        Require(Bytes(e.Stdout) <= 3*e.StdoutCapturedBytes && Bytes(e.Stderr) <= 3*e.StderrCapturedBytes &&
            (e.StdoutCapturedBytes == 0 || e.Stdout.Length > 0) && (e.StderrCapturedBytes == 0 || e.Stderr.Length > 0));
        if (e.WorkspaceTarHex is { } tar)
            Require(tar.Length is >= 2 and <= 16*1024*1024 && tar.Length % 2 == 0 &&
                tar.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'));
        if (e.RuntimeImageId is not null) Require(ExecutionWire.Digest(e.RuntimeImageId));
        if (started is not null) Require(e.NeverAllocated != true && (e.GateReleased || e.RequiresReconciliation) && e.RuntimeImageId is not null);
        if (exited is not null) Require(started is not null && e.GateReleased && e.ProcessExitCode is not null &&
            started.RuntimeId == exited.RuntimeId && started.Pid == exited.Pid &&
            QecObservationTime.Parse(started.Timestamp).CompareTo(QecObservationTime.Parse(exited.Timestamp)) <= 0);
        if (cleanup is not null)
        {
            Require(cleanup.Method switch
            {
                "NEVER_ALLOCATED" => e.NeverAllocated == true && !e.GateReleased && !e.SandboxRemoved && !e.SourceDisposed && e.ProcessExitCode is null && e.ObservedBytes == 0 && e.CapturedBytes == 0,
                "OWNED_RESOURCES_REMOVED" => e.NeverAllocated != true && e.SandboxRemoved && e.SourceDisposed && e.RuntimeImageId is not null,
                "RECOVERY_INVENTORY_ABSENT" => e.Outcome == "RecoveredAfterWorkerLoss" && e.NeverAllocated is null && !e.GateReleased && e.SandboxRemoved && e.SourceDisposed,
                _ => false
            });
        }
        return e;
    }
}
