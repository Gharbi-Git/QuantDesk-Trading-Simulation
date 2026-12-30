using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Abstractions;

public interface ISourceArchiveWriter
{
    SourceArchive Create(
        Guid projectId,
        WorkspaceSnapshot workspace,
        DateTime utcNow);
}