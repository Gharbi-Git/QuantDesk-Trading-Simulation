namespace QuantDesk.Modules.StrategyRegistry.Domain.Execution;

// Immutable identity copied from explicit administrator approval; no worker registration.
public sealed class ResearchEnvironmentIdentity
{
    private ResearchEnvironmentIdentity() { }
    public string Digest { get; private set; } = "";
    public string EnvironmentId { get; private set; } = "";
    public string Version { get; private set; } = "";
    public string ProfileId { get; private set; } = "";
    public string PythonVersion { get; private set; } = "";
    public string RuntimeImageId { get; private set; } = "";
    public DateTime RecordedAtUtc { get; private set; }
    internal static ResearchEnvironmentIdentity Record(string digest, string id, string version, string profile, string python, string image, DateTime now) =>
        new() { Digest = digest, EnvironmentId = id, Version = version, ProfileId = profile, PythonVersion = python, RuntimeImageId = image, RecordedAtUtc = now };
}

// One fresh inventory observation per claim ID. The physical attempt (including
// quarantine) is the durable reservation; no independent counter can drift.
public sealed class ResearchEnvironmentPreflight
{
    private ResearchEnvironmentPreflight() { }
    public string WorkerId { get; private set; } = "";
    public string ClaimId { get; private set; } = "";
    public string Digest { get; private set; } = "";
    public string PayloadHash { get; private set; } = "";
    public string Decision { get; private set; } = "";
    public DateTime RecordedAtUtc { get; private set; }
    public bool Current { get; private set; }
    internal static ResearchEnvironmentPreflight Record(string worker, string claim, string digest, string hash, string decision, DateTime now) =>
        new() { WorkerId = worker, ClaimId = claim, Digest = digest, PayloadHash = hash, Decision = decision, RecordedAtUtc = now, Current = true };
    internal void Supersede() => Current = false;
}
