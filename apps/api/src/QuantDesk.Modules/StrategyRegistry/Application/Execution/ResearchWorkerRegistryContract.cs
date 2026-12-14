namespace QuantDesk.Modules.StrategyRegistry.Application.Execution;

public interface IResearchWorkerRegistry
{
    Task<string?> FindWorkerIdAsync(string bearerToken, CancellationToken ct);
    Task<bool> AuthenticateAsync(string workerId, string bearerToken, CancellationToken ct);
}
