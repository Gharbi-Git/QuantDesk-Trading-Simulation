using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Datasets;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Api.MarketData;

// Reuses the M03 attachment port. It does NOT authorize execution or change the trusted worker protocol.
public sealed class MarketDatasetAccessResolver(QuantDeskDbContext db, IMarketDatasetStore store,
    MarketDatasetSettings settings, MarketDataSettings market, MarketCatalogSettings catalog)
    : IResearchDatasetAccessResolver
{
    public async Task<ResearchDatasetAccessResolution?> ResolveAuthorizedAsync(Guid ownerUserId, Guid projectId,
        string datasetId, string datasetVersion, DatasetFormat format, CancellationToken cancellationToken = default)
    {
        if (!settings.Allows(ownerUserId, market, catalog) || format != DatasetFormat.Csv ||
            !DatasetIdentity.Valid(datasetId,datasetVersion) ||
            !await db.ResearchProjects.AnyAsync(p => p.Id == projectId && p.OwnerUserId == ownerUserId &&
                p.DeletedAtUtc == null,cancellationToken)) return null;
        var descriptor = await store.FindAsync(ownerUserId,datasetId,datasetVersion,market.DeutscheBoerseTermsAccepted,cancellationToken);
        return descriptor is null ? null : new(ownerUserId,projectId,datasetId,datasetVersion,format);
    }
}
