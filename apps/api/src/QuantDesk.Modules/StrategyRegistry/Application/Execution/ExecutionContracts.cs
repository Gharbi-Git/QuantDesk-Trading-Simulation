using System.Text.Json;

namespace QuantDesk.Modules.StrategyRegistry.Application.Execution;

public sealed record ExecutionIntent(Guid ProjectId, Guid RevisionId, string EntryPointFileId,
    string? EnvironmentProfileId, string? ResourceProfileId, string? WorkingDirectory = null, IReadOnlyList<MarketDatasetSelection>? MarketDatasets = null);

public sealed record ApprovedExecutionEnvironment(string ProfileId, string EnvironmentId,
    string Version, string Digest, string PythonVersion);

public sealed record ExecutionReply(int Status, object Body);

public interface IResearchExecutionService
{
    Task<ExecutionReply> SubmitAsync(
        Guid owner,
        ExecutionIntent intent,
        string idempotencyKey,
        CancellationToken ct);

    Task<ExecutionReply> GetAsync(
        Guid owner,
        Guid id,
        CancellationToken ct);

    Task<ExecutionReply> CancelAsync(
        Guid owner,
        Guid id,
        CancellationToken ct);

    Task<ExecutionReply> ResultAsync(
        Guid owner,
        Guid id,
        CancellationToken ct);

    Task<ExecutionReply> WorkspaceCandidateAsync(Guid owner, Guid id, CancellationToken ct);

    Task<ExecutionReply> EventsAsync(
        Guid owner,
        Guid id,
        long after,
        int limit,
        CancellationToken ct);

    Task<ExecutionReply> HistoryAsync(
        Guid owner,
        Guid project,
        int limit,
        CancellationToken ct);

    Task<ExecutionReply> ActiveAsync(
        Guid owner,
        Guid project,
        CancellationToken ct);

    Task ExpireAsync(
        CancellationToken ct);
}
public static class ExecutionWire
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static ExecutionReply Error(int status, string code, string message, bool retryable = false) =>
        new(status, new { contractVersion = "1.0", error = new { code, message, retryable } });
    public static string Utc(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);
    public static bool Identifier(string? value) => value is { Length: >= 1 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':');
    public static bool Digest(string? value) => value is { Length: 71 } && value.StartsWith("sha256:", StringComparison.Ordinal) &&
        value[7..].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
