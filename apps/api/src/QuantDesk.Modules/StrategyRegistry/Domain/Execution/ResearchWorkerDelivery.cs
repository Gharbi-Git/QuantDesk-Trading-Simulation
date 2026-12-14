namespace QuantDesk.Modules.StrategyRegistry.Domain.Execution;

// Immutable private evidence intake. This is NOT a published QEC report.
public sealed class ResearchWorkerDelivery
{
    private ResearchWorkerDelivery() { }
    public string WorkerId { get; private set; } = "";
    public string RequestId { get; private set; } = "";
    public Guid AttemptId { get; private set; }
    public long FenceGeneration { get; private set; }
    public string Operation { get; private set; } = "";
    public string PayloadSha256 { get; private set; } = "";
    public byte[] Payload { get; private set; } = [];
    public DateTime ReceivedAtUtc { get; private set; }
    public long? OutputSequence { get; private set; }
    public int OutputBytes { get; private set; }
    public bool Acknowledged { get; private set; }
    public string? QecReportsJson { get; private set; }

    internal static ResearchWorkerDelivery Record(string worker, string request, Guid attempt, long fence, string operation,
        string hash, byte[] payload, DateTime now, long? sequence, int outputBytes, bool acknowledged, string? qecReportsJson = null) => new()
        { WorkerId = worker, RequestId = request, AttemptId = attempt, FenceGeneration = fence, Operation = operation,
            PayloadSha256 = hash, Payload = (byte[])payload.Clone(), ReceivedAtUtc = now, OutputSequence = sequence,
            OutputBytes = outputBytes, Acknowledged = acknowledged, QecReportsJson = qecReportsJson };
}
