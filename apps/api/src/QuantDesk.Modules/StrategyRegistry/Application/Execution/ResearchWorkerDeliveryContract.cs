namespace QuantDesk.Modules.StrategyRegistry.Application.Execution;

public interface IResearchWorkerDeliveryIntake
{
    Task<ExecutionReply> ReceiveAsync(WorkerDeliveryRequest request, string token, CancellationToken ct);
}
