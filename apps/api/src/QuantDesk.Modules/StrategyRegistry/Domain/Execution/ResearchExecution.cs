namespace QuantDesk.Modules.StrategyRegistry.Domain.Execution;

// Native dispatch is still disabled. Claimed terminal publication requires verified evidence.
public sealed class ResearchExecution
{
    private ResearchExecution() { }
    public Guid Id { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid RevisionId { get; private set; }
    public long RevisionNumber { get; private set; }
    public Guid ArchiveId { get; private set; }
    public string EntryPointFileId { get; private set; } = "";
    public string EntryPointPath { get; private set; } = "";
    public string IdempotencyKeyHash { get; private set; } = "";
    public string IntentHash { get; private set; } = "";
    public string SpecificationJson { get; private set; } = "";
    public string State { get; private set; } = "QUEUED";
    public long StateRevision { get; private set; } = 1;
    public DateTime SubmittedAtUtc { get; private set; }
    public DateTime StateChangedAtUtc { get; private set; }
    public DateTime QueueDeadlineUtc { get; private set; }
    public string? StopReason { get; private set; }
    public DateTime? StopRequestedAtUtc { get; private set; }
    public Guid? ResultId { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public string? ResultJson { get; private set; }
    public long LatestEventSequence { get; private set; } = 1;

    public static ResearchExecution Admit(Guid owner, Guid project, Guid revision,
        long revisionNumber, Guid archive, string entryId, string entryPath,
        string keyHash, string intentHash, string specification, DateTime now)
    {
        if (owner == Guid.Empty || project == Guid.Empty || revision == Guid.Empty ||
            archive == Guid.Empty || revisionNumber < 1 || now.Kind != DateTimeKind.Utc ||
            string.IsNullOrEmpty(entryId) || string.IsNullOrEmpty(entryPath) ||
            keyHash.Length != 64 || intentHash.Length != 64 || string.IsNullOrEmpty(specification))
            throw new ArgumentException("Invalid execution admission.");
        return new ResearchExecution
        {
            Id = Guid.NewGuid(), OwnerUserId = owner, ProjectId = project, RevisionId = revision,
            RevisionNumber = revisionNumber, ArchiveId = archive, EntryPointFileId = entryId,
            EntryPointPath = entryPath, IdempotencyKeyHash = keyHash, IntentHash = intentHash,
            SpecificationJson = specification, SubmittedAtUtc = now, StateChangedAtUtc = now,
            QueueDeadlineUtc = now.AddSeconds(120)
        };
    }

    public bool IsTerminal => State is "SUCCEEDED" or "FAILED" or "CANCELLED" or "TIMED_OUT";

    internal void MarkClaimed(DateTime now)
    {
        if (State != "QUEUED" || now >= QueueDeadlineUtc) throw new InvalidOperationException("Execution is not claimable.");
        Transition("PREPARING", now);
    }

    internal void MarkObservedRunning(DateTime now)
    {
        if (State != "PREPARING" || StopReason is not null) throw new InvalidOperationException("Invalid running observation.");
        Transition("RUNNING", now);
    }

    internal long AppendVerifiedOutputEvent()
    {
        if (State != "FINALIZING") throw new InvalidOperationException("Output publication requires finalization.");
        return LatestEventSequence = checked(LatestEventSequence + 1);
    }

    internal void SettleObservedRun(DateTime now, string state, Guid resultId, string resultJson)
    {
        var expected = StopReason switch { "USER_CANCELLED" => "CANCELLED", "DEADLINE_EXCEEDED" => "TIMED_OUT", null => state, _ => "FAILED" };
        if (State != "FINALIZING" || state != expected || (StopReason is null && state is not ("SUCCEEDED" or "FAILED")) || resultId == Guid.Empty || string.IsNullOrEmpty(resultJson))
            throw new InvalidOperationException("Invalid observed execution outcome.");
        Transition(state, now);
        ResultId = resultId; ResultJson = resultJson; CompletedAtUtc = now;
        // No terminal STATE_CHANGED event: QEC terminal is EXECUTION_COMPLETED.
        LatestEventSequence = checked(LatestEventSequence + 1);
    }

    internal bool RequestClaimedStop(string reason, DateTime now)
    {
        if (State is not ("PREPARING" or "RUNNING" or "STOPPING" or "RECONCILING") || StopReason is not null || State == "RECONCILING") return false;
        if (reason is not ("USER_CANCELLED" or "DEADLINE_EXCEEDED" or "POLICY_REVOKED" or "RESOURCE_LIMIT" or "INFRASTRUCTURE_FAILURE"))
            throw new ArgumentException("Unknown stop reason.");
        Transition("STOPPING", now);
        StopReason = reason;
        StopRequestedAtUtc = now;
        return true;
    }

    internal void MarkReconciling(DateTime now)
    {
        if (State == "RECONCILING") return;
        if (State is not ("PREPARING" or "RUNNING" or "STOPPING")) throw new InvalidOperationException("No claimed authority to reconcile.");
        Transition("RECONCILING", now);
    }

    internal void SettleRecovered(DateTime now, string state, Guid resultId, string resultJson)
    {
        var expected = StopReason switch { "USER_CANCELLED" => "CANCELLED", "DEADLINE_EXCEEDED" => "TIMED_OUT", _ => "FAILED" };
        if (State != "RECONCILING" || state != expected || resultId == Guid.Empty || string.IsNullOrEmpty(resultJson))
            throw new InvalidOperationException("Invalid recovered execution outcome.");
        Transition(state, now);
        ResultId = resultId; ResultJson = resultJson; CompletedAtUtc = now;
        LatestEventSequence = checked(LatestEventSequence + 1);
    }
    internal void BeginVerifiedFinalization(DateTime now)
    {
        if (State is not ("PREPARING" or "RUNNING" or "STOPPING")) throw new InvalidOperationException("Invalid finalization state.");
        Transition("FINALIZING", now);
    }

    internal void SettleVerifiedNeverAllocated(DateTime now, string state, Guid resultId, string resultJson)
    {
        var expected = StopReason switch { "USER_CANCELLED" => "CANCELLED", "DEADLINE_EXCEEDED" => "TIMED_OUT", _ => "FAILED" };
        if (State != "FINALIZING" || state != expected || resultId == Guid.Empty || string.IsNullOrEmpty(resultJson))
            throw new InvalidOperationException("Invalid no-allocation terminal outcome.");
        Transition(state, now);
        ResultId = resultId; ResultJson = resultJson; CompletedAtUtc = now;
        // Terminal state is conveyed by EXECUTION_COMPLETED, not STATE_CHANGED.
        LatestEventSequence = checked(LatestEventSequence + 1);
    }

    private void Transition(string next, DateTime now)
    {
        if (now.Kind != DateTimeKind.Utc || now < StateChangedAtUtc || IsTerminal) throw new InvalidOperationException("Invalid state transition.");
        State = next;
        StateChangedAtUtc = now;
        StateRevision = checked(StateRevision + 1);
        LatestEventSequence = checked(LatestEventSequence + 1);
    }

    // Caller must serialize with admission and prove there has been no claim.
    public bool SettleUnclaimed(DateTime now, bool cancel, Func<Guid, string, DateTime, string> resultFactory)
    {
        if (now.Kind != DateTimeKind.Utc || now < StateChangedAtUtc)
            throw new ArgumentException("Invalid authoritative timestamp.");
        if (IsTerminal) return false;
        if (State != "QUEUED") throw new InvalidOperationException("Claimed executions require verified recovery/finalization.");
        if (!cancel && now < QueueDeadlineUtc) return false;
        var expired = now >= QueueDeadlineUtc;
        var state = expired ? "TIMED_OUT" : "CANCELLED";
        var resultId = Guid.NewGuid();
        var result = resultFactory(resultId, state, now);
        if (string.IsNullOrEmpty(result)) throw new InvalidOperationException("Result required.");
        State = state;
        StopReason = expired ? "DEADLINE_EXCEEDED" : "USER_CANCELLED";
        StopRequestedAtUtc = now;
        ResultId = resultId;
        ResultJson = result;
        CompletedAtUtc = StateChangedAtUtc = now;
        StateRevision++;
        LatestEventSequence = 3; // initial state, result available, completed
        return true;
    }
}
