namespace QuantDesk.Modules.StrategyRegistry.Domain.Execution;

// Persistent administrative registration. Workers cannot register themselves.
public sealed class ResearchExecutionWorker
{
    private ResearchExecutionWorker() { }
    public string Id { get; private set; } = "";
    public string HostId { get; private set; } = "";
    public string TokenSha256 { get; private set; } = "";
    public bool Enabled { get; private set; }
    public int MaxSlots { get; private set; }

    public static ResearchExecutionWorker Register(string id, string hostId, string tokenSha256, int maxSlots)
    {
        if (!ValidId(id) || !ValidId(hostId) || tokenSha256 is not { Length: 64 } ||
            !tokenSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') || maxSlots is < 1 or > 32)
            throw new ArgumentException("Invalid worker registration.");
        return new() { Id = id, HostId = hostId, TokenSha256 = tokenSha256, Enabled = true, MaxSlots = maxSlots };
    }
    internal static bool ValidId(string? value) => value is { Length: >= 1 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':');
}

// MVP: one committed physical attempt per logical execution. Verified never-
// allocated attempts may release capacity. Quarantine still requires recovery.
public sealed class ResearchExecutionAttempt
{
    private ResearchExecutionAttempt() { }
    public Guid Id { get; private set; }
    public Guid ExecutionId { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string WorkerId { get; private set; } = "";
    public long FenceGeneration { get; private set; } = 1;
    public DateTime ClaimedAtUtc { get; private set; }
    public DateTime PreparationDeadlineUtc { get; private set; }
    public DateTime AbsoluteDeadlineUtc { get; private set; }
    public DateTime LeaseExpiresAtUtc { get; private set; }
    public DateTime? CleanupDeadlineUtc { get; private set; }
    public bool Quarantined { get; private set; }
    public DateTime? FencedAtUtc { get; private set; }
    public DateTime? ReleasedAtUtc { get; private set; }

    internal static ResearchExecutionAttempt Claim(ResearchExecution execution, string worker, DateTime now)
    {
        if (execution.State != "QUEUED" || now.Kind != DateTimeKind.Utc || now < execution.StateChangedAtUtc ||
            now >= execution.QueueDeadlineUtc || !ResearchExecutionWorker.ValidId(worker))
            throw new InvalidOperationException("Execution is not claimable.");
        return new() { Id = Guid.NewGuid(), ExecutionId = execution.Id, OwnerUserId = execution.OwnerUserId,
            WorkerId = worker, ClaimedAtUtc = now, PreparationDeadlineUtc = now.AddSeconds(60),
            AbsoluteDeadlineUtc = now.AddSeconds(120), LeaseExpiresAtUtc = now.AddSeconds(15) };
    }
    internal void BeginStopping(DateTime now)
    {
        if (Quarantined || ReleasedAtUtc is not null || now.Kind != DateTimeKind.Utc || now < ClaimedAtUtc) throw new InvalidOperationException("Invalid stop authority.");
        CleanupDeadlineUtc ??= now.AddSeconds(30);
        if (LeaseExpiresAtUtc > CleanupDeadlineUtc.Value) LeaseExpiresAtUtc = CleanupDeadlineUtc.Value;
    }
    internal DateTime StageDeadline(ResearchExecution e)
    {
        if (CleanupDeadlineUtc is { } cleanup) return cleanup;
        var stage = e.State == "RUNNING" ? e.StateChangedAtUtc.AddSeconds(60) : PreparationDeadlineUtc;
        return stage < AbsoluteDeadlineUtc ? stage : AbsoluteDeadlineUtc;
    }
    internal bool Renew(DateTime now, DateTime? stageDeadline = null)
    {
        if (Quarantined || ReleasedAtUtc is not null || now.Kind != DateTimeKind.Utc || now < ClaimedAtUtc || now >= LeaseExpiresAtUtc) return false;
        var limit = stageDeadline ?? CleanupDeadlineUtc ?? PreparationDeadlineUtc;
        if (CleanupDeadlineUtc is null && AbsoluteDeadlineUtc < limit) limit = AbsoluteDeadlineUtc;
        if (now >= limit) return false;
        var proposed = now.AddSeconds(15);
        LeaseExpiresAtUtc = proposed < limit ? proposed : limit;
        return true;
    }
    // Native observed-run pilot: keep bounded ownership beyond the current
    // execution stage so the same fence can deliver verified cleanup. This is
    // NOT permission to run past the stage. The transport must separately cap
    // its RUN_ALLOWED grant to StageDeadline(e).
    internal bool RenewObservedOwnership(DateTime now, DateTime stageDeadline)
    {
        if (Quarantined || ReleasedAtUtc is not null || now.Kind != DateTimeKind.Utc ||
            now < ClaimedAtUtc || now >= LeaseExpiresAtUtc || now >= stageDeadline)
            return false;
        var stage = stageDeadline < AbsoluteDeadlineUtc ? stageDeadline : AbsoluteDeadlineUtc;
        var limit = CleanupDeadlineUtc ?? stage.AddSeconds(30);
        if (now >= limit) return false;
        var proposed = now.AddSeconds(15);
        LeaseExpiresAtUtc = proposed < limit ? proposed : limit;
        return true;
    }
    // Called only in the same transaction as verified terminal publication.
    internal void ReleaseObservedRun(DateTime now) => ReleaseNeverAllocated(now);
    internal void ReleaseNeverAllocated(DateTime now)
    {
        if (Quarantined || ReleasedAtUtc is not null || now.Kind != DateTimeKind.Utc || now < ClaimedAtUtc || now >= LeaseExpiresAtUtc)
            throw new InvalidOperationException("Attempt release requires current authority.");
        ReleasedAtUtc = now;
    }
    internal void ReleaseRecovered(DateTime now)
    {
        if (!Quarantined || FenceGeneration != 2 || FencedAtUtc is not { } fenced || ReleasedAtUtc is not null ||
            now.Kind != DateTimeKind.Utc || now < fenced || now < LeaseExpiresAtUtc)
            throw new InvalidOperationException("Recovery requires abandoned fenced authority.");
        // Retain fence and quarantine history; released_at is the capacity boundary.
        ReleasedAtUtc = now;
    }
    internal void Fence(DateTime now)
    {
        if (Quarantined || ReleasedAtUtc is not null) return;
        if (now.Kind != DateTimeKind.Utc || now < ClaimedAtUtc) throw new InvalidOperationException("Invalid fence time.");
        Quarantined = true;
        FencedAtUtc = now;
        FenceGeneration = checked(FenceGeneration + 1);
    }
}

// Immutable claim disposition; a no-job response also binds its request ID.
public sealed class ResearchWorkerClaimReceipt
{
    private ResearchWorkerClaimReceipt() { }
    public string WorkerId { get; private set; } = "";
    public string RequestId { get; private set; } = "";
    public string IntentHash { get; private set; } = "";
    public Guid? AttemptId { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }
    internal static ResearchWorkerClaimReceipt Record(string worker, string request, string hash, Guid? attempt, DateTime now) =>
        new() { WorkerId = worker, RequestId = request, IntentHash = hash, AttemptId = attempt, RecordedAtUtc = now };
}

public sealed class ResearchWorkerRenewalReceipt
{
    private ResearchWorkerRenewalReceipt() { }
    public string WorkerId { get; private set; } = "";
    public string RequestId { get; private set; } = "";
    public Guid AttemptId { get; private set; }
    public long FenceGeneration { get; private set; }
    public DateTime LeaseExpiresAtUtc { get; private set; }
    public string Directive { get; private set; } = "";
    // Null for legacy receipts: their original grant was the only recorded authority.
    public DateTime? OwnershipExpiresAtUtc { get; private set; }
    // Persist the grant actually issued, not the potentially longer ownership
    // lease. Replays and process-start validation must not acquire extra authority.
    internal static ResearchWorkerRenewalReceipt Record(ResearchExecutionAttempt attempt, string request, string directive,
        DateTime? grantExpiresAtUtc = null, DateTime? ownershipExpiresAtUtc = null) =>
        new() { WorkerId = attempt.WorkerId, RequestId = request, AttemptId = attempt.Id,
            FenceGeneration = attempt.FenceGeneration, LeaseExpiresAtUtc = grantExpiresAtUtc ?? attempt.LeaseExpiresAtUtc,
            OwnershipExpiresAtUtc = ownershipExpiresAtUtc, Directive = directive };
}

public sealed class ResearchExecutionEvent
{
    private ResearchExecutionEvent() { }
    public Guid ExecutionId { get; private set; }
    public long Sequence { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }
    public string Type { get; private set; } = "";
    public string PayloadJson { get; private set; } = "";
    internal static ResearchExecutionEvent Record(ResearchExecution execution, long sequence, DateTime when, string type, string json) =>
        new() { ExecutionId = execution.Id, Sequence = sequence, OccurredAtUtc = when, Type = type, PayloadJson = json };
}
