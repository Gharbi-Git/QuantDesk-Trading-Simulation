using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchWorkerRegistry(QuantDeskDbContext db) : IResearchWorkerRegistry
{
    public async Task<string?> FindWorkerIdAsync(string bearerToken, CancellationToken ct)
    {
        if (bearerToken is not { Length: >= 32 and <= 8192 } || !bearerToken.All(c => c is >= '!' and <= '~')) return null;
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(bearerToken)));
        return await db.ResearchExecutionWorkers.AsNoTracking().Where(w => w.Enabled && w.TokenSha256 == digest)
            .Select(w => w.Id).SingleOrDefaultAsync(ct);
    }
    public async Task<bool> AuthenticateAsync(string workerId, string bearerToken, CancellationToken ct)
    {
        if (!ExecutionWire.Identifier(workerId) || bearerToken is not { Length: >= 32 and <= 8192 } ||
            !bearerToken.All(c => c is >= '!' and <= '~')) return false;
        var worker = await db.ResearchExecutionWorkers.AsNoTracking().SingleOrDefaultAsync(w => w.Id == workerId && w.Enabled, ct);
        if (worker is null || worker.TokenSha256 is not { Length: 64 } || !worker.TokenSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        var digest = SHA256.HashData(Encoding.ASCII.GetBytes(bearerToken));
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(worker.TokenSha256), digest);
    }
}
