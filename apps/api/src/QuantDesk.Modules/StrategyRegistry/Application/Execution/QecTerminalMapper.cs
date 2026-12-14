using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static QuantDesk.Modules.StrategyRegistry.Application.Execution.WorkerPrivateProtocol;

namespace QuantDesk.Modules.StrategyRegistry.Application.Execution;

// QEC permits sub-tick precision. Validate the calendar second, then compare
// the complete fractional component rather than truncating to DateTime ticks.
public sealed partial record QecObservationTime(string Value, DateTime Second, string Fraction) : IComparable<QecObservationTime>
{
    [GeneratedRegex(@"\A([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2})(?:\.([0-9]+))?Z\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
    public static QecObservationTime Parse(string value)
    {
        Require(value.Length <= 40);
        var match = Pattern().Match(value);
        if (!match.Success || !DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var second)) throw new JsonException("Invalid UTC observation timestamp.");
        return new(value, second, match.Groups[2].Value.TrimEnd('0'));
    }
    public int CompareTo(QecObservationTime? other)
    {
        if (other is null) return 1;
        var c = Second.CompareTo(other.Second); if (c != 0) return c;
        var width = Math.Max(Fraction.Length, other.Fraction.Length);
        return string.CompareOrdinal(Fraction.PadRight(width,'0'),other.Fraction.PadRight(width,'0'));
    }
}

public sealed record QecCleanupFact(string SandboxDisposition, string VerifiedAt, string EvidenceRef);
public sealed record QecProcessFact(bool Launched, string? StartedAt = null, string? ExitedAt = null, int? ExitCode = null);
public sealed record QecResolvedFacts(WorkerAttemptKey Key, string ObservedAt, QecCleanupFact CleanupEvidence, QecProcessFact Process,
    string? ProcessStartedRef = null, string? ProcessExitedRef = null, string? FirstStopReason = null, string? StopEvidenceRef = null);

// Pure initial-batch mapper. Facts must be resolved by the trusted evidence
// authority, not supplied by a researcher or inferred from receipt timestamps.
// No publication or authority effects; not usable for recovery or accepted prefixes.
public static class QecTerminalMapper
{
    public static IReadOnlyList<JsonElement> Build(WorkerNativeEvidence evidence, QecResolvedFacts facts)
    {
        // Revalidate the typed input too: public record constructors do not imply trust.
        var e = WorkerNativeEvidence.Parse(JsonSerializer.SerializeToElement(evidence, ExecutionWire.Json));
        Require(e.Record.Key == facts.Key && !e.RequiresReconciliation && e.Outcome is not ("RecoveredAfterWorkerLoss" or "ReconciliationRequired" or "NotCompleted"));
        Require(e.ControlSignal is not ("CoordinationAuthorityLost" or "OwnershipAuthorityLost" or "CoordinationAuthorityUnverified"));
        var observed = QecObservationTime.Parse(facts.ObservedAt);
        var cleanup = facts.CleanupEvidence; var verified = QecObservationTime.Parse(cleanup.VerifiedAt);
        Require(ExecutionWire.Identifier(cleanup.EvidenceRef) && verified.CompareTo(observed) <= 0);
        var process = facts.Process; Require(process.Launched == e.GateReleased);
        object processPayload;
        if (process.Launched)
        {
            Require(process.StartedAt is not null && process.ExitedAt is not null && process.ExitCode is not null && process.ExitCode == e.ProcessExitCode);
            var start = QecObservationTime.Parse(process.StartedAt!); var exit = QecObservationTime.Parse(process.ExitedAt!);
            Require(start.CompareTo(exit) <= 0 && exit.CompareTo(verified) <= 0 && ExecutionWire.Identifier(facts.ProcessStartedRef) && ExecutionWire.Identifier(facts.ProcessExitedRef));
            processPayload = new { launched = true, startedAt = process.StartedAt, exitedAt = process.ExitedAt, exitCode = process.ExitCode };
        }
        else
        {
            Require(process.StartedAt is null && process.ExitedAt is null && process.ExitCode is null);
            processPayload = new { launched = false };
        }
        var disposition = e.NeverAllocated == true ? "NEVER_CREATED" : "REMOVED";
        Require(cleanup.SandboxDisposition == disposition && (disposition == "NEVER_CREATED" ? !process.Launched && !e.SandboxRemoved : e.SandboxRemoved && e.SourceDisposed));
        var stop = facts.FirstStopReason;
        Require(e.StopReason is null or "UserCancelled" or "DeadlineExceeded" or "ResourceLimit" or "PolicyRevoked" or "InfrastructureFailure");
        if (e.StopReason is not null || e.StopDirective is not null) Require(IsStop(stop));
        if (stop is not null) Require(IsStop(stop) && ExecutionWire.Identifier(facts.StopEvidenceRef));
        Require(Bytes(e.Stdout) + Bytes(e.Stderr) <= MaxRawOutput);
        var outDiscarded = e.StdoutObservedBytes - e.StdoutCapturedBytes; var errDiscarded = e.StderrObservedBytes - e.StderrCapturedBytes;
        string status; string? reason = null; object stdout; object stderr;
        if (!process.Launched)
        {
            Require(e.CapturedBytes == 0 && e.ObservedBytes == 0 && e.Stdout.Length == 0 && e.Stderr.Length == 0);
            status = "NOT_APPLICABLE"; stdout = stderr = new { capturedBytes = 0 };
        }
        else
        {
            stdout = new { capturedBytes = e.StdoutCapturedBytes, discardedBytes = outDiscarded };
            stderr = new { capturedBytes = e.StderrCapturedBytes, discardedBytes = errDiscarded };
            if (e.CaptureStatus == "Complete") { Require(outDiscarded == 0 && errDiscarded == 0); status = "COMPLETE"; }
            else
            {
                Require(e.CaptureStatus is "Partial" or "Unavailable");
                Require(e.CaptureStatus != "Unavailable" || e.CapturedBytes == 0);
                status = e.CaptureStatus.ToUpperInvariant();
                reason = outDiscarded + errDiscarded > 0 && e.ObservedBytes > MaxRawOutput ? "OUTPUT_LIMIT" : "COLLECTION_FAILED";
            }
        }
        var success = e.Outcome == "Succeeded";
        Require(!success || (process.Launched && process.ExitCode == 0 && status == "COMPLETE" && e.OomKilled != true));
        if (stop is null) Require(e.Outcome is not ("Cancelled" or "TimedOut" or "PolicyRevoked" or "StoppedByControl" or "ResourceLimit"));
        var state = stop switch { "USER_CANCELLED" => "CANCELLED", "DEADLINE_EXCEEDED" => "TIMED_OUT", null when success => "SUCCEEDED", _ => "FAILED" };
        var output = new Dictionary<string, object> { ["status"] = status, ["stdout"] = stdout, ["stderr"] = stderr };
        if (reason is not null) output["reason"] = reason;
        var usage = new Dictionary<string, long>(); if (process.Launched && e.CpuUsageUsec is { } cpu) usage["cpuTimeMs"] = cpu / 1000;
        var proposal = new Dictionary<string, object> { ["proposedState"] = state, ["process"] = processPayload, ["output"] = output,
            ["diagnostics"] = Array.Empty<object>(), ["structuredResults"] = new { status = "DISABLED" },
            ["artifacts"] = new { status = "DISABLED", entries = Array.Empty<object>() }, ["resourceUsage"] = usage, ["cleanupEvidence"] = cleanup };
        if (stop is not null) proposal["stopReason"] = stop;
        if (state == "FAILED")
        {
            var code = stop == "POLICY_REVOKED" ? "POLICY_REVOKED" : e.OomKilled == true ? "MEMORY_LIMIT_EXCEEDED" :
                stop == "RESOURCE_LIMIT" || e.Outcome is "ResourceLimit" or "OutputLimit" ? "FINALIZATION_FAILED" : e.Outcome switch
                { "Failed" => "PROCESS_FAILED", "PreparationFailed" => "PREPARATION_FAILED", "InvalidAssignment" => "SOURCE_INVALID", _ => "INFRASTRUCTURE_FAILURE" };
            proposal["error"] = new { code, message = "Execution did not complete successfully under the authorized policy.", retryable = false };
        }
        // Match the Python reference's ASCII, sorted key JSON (identifiers are ASCII).
        var key = facts.Key;
        var canonicalKey = JsonSerializer.Serialize(new { attemptId = key.AttemptId, executionId = key.ExecutionId, fenceGeneration = key.FenceGeneration, workerId = key.WorkerId });
        var prefix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalKey)));
        var reports = new List<JsonElement>();
        void Add(string type, object payload)
        {
            var seq = reports.Count + 1; Require(seq <= 4096);
            reports.Add(JsonSerializer.SerializeToElement(new { contractVersion = "1.0", executionId = key.ExecutionId, attemptId = key.AttemptId, fenceGeneration = key.FenceGeneration,
                reportId = $"w8-{prefix}-{seq.ToString(CultureInfo.InvariantCulture)}", reportSequence = seq, observedAt = facts.ObservedAt, type, payload }, ExecutionWire.Json));
        }
        if (process.Launched)
        {
            Add("PROCESS_STARTED", new { startedAt = process.StartedAt, evidenceRef = facts.ProcessStartedRef });
            foreach (var (channel,text) in new[] { ("STDOUT", e.Stdout), ("STDERR",e.Stderr) })
            {
                // Match reference's scalar-count initial slice and repeated halving.
                var scalarList = new List<Rune>(); foreach (var rune in text.EnumerateRunes()) scalarList.Add(rune);
                var runes = scalarList.ToArray();
                for (var pos = 0; pos < runes.Length;)
                {
                    var count = Math.Min(16384, runes.Length-pos);
                    int Size(int n) { var size = 0; for (var i=0;i<n;i++) size += runes[pos+i].Utf8SequenceLength; return size; }
                    while (Size(count) > 16384) count = Math.Max(1,count/2);
                    var chunk = new StringBuilder(); for (var i=0;i<count;i++) chunk.Append(runes[pos+i].ToString());
                    Add(channel,new { text = chunk.ToString() }); pos += count;
                }
            }
            if (reason is not null) Add("OUTPUT_TRUNCATED",new { channel = "COMBINED", reason });
        }
        if (stop is not null) Add("STOP_OBSERVED",new { reason = stop, evidenceRef = facts.StopEvidenceRef });
        if (process.Launched) Add("PROCESS_EXITED",new { process = processPayload, evidenceRef = facts.ProcessExitedRef });
        else if (stop is null) Add("FINALIZATION_OBSERVED",new { stage = "STARTED" });
        Add("FINALIZATION_OBSERVED",new { stage = "CLEANUP_VERIFIED", cleanupEvidence = cleanup });
        Add("TERMINAL_PROPOSAL",proposal);
        return reports.AsReadOnly();
    }
}
