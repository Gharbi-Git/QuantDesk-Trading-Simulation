namespace QuantDesk.Modules.StrategyRegistry.Application.Execution;

public interface IResearchWorkerRegistry
{
    Task<bool> AuthenticateAsync(string workerId, string bearerToken, CancellationToken ct);
}
