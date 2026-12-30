using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Datasets;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Api.MarketData;

// Admission resolves only an already prepared, exactly attached immutable version.
// No external I/O under the execution coordinator transaction.
public sealed class MarketExecutionDatasetResolver(QuantDeskDbContext db,IMarketDatasetStore store,
    MarketSdkSettings sdk,MarketDatasetSettings settings,MarketDataSettings market,MarketCatalogSettings catalog)
    : IMarketExecutionDatasetResolver
{
    private async Task<bool> Allowed(Guid owner,CancellationToken ct)=>sdk.Enabled&&settings.Allows(owner,market,catalog)&&
        await db.Utilisateurs.AsNoTracking().AnyAsync(u=>u.Id==owner&&u.Status==UserStatus.Active,ct);
    private static MarketResolvedDataset Bind(DatasetDescriptor d,string alias)=>new(d.DatasetId,d.DatasetVersion,alias,"csv",
        d.DatasetId,"sha256:"+d.Manifest.CsvSha256,d.Manifest.CsvBytes,"quantdesk-market-csv-v1",d.DatasetVersion);
    public async Task<MarketResolvedDataset?> ResolveAsync(Guid owner,Guid project,MarketDatasetSelection selection,CancellationToken ct)
    {
        if(!MarketExecutionDatasetRules.Valid(selection)||!await Allowed(owner,ct)||
            !await db.ResearchProjects.AsNoTracking().AnyAsync(p=>p.Id==project&&p.OwnerUserId==owner&&p.DeletedAtUtc==null,ct)||
            !await db.DatasetAttachments.AsNoTracking().AnyAsync(a=>a.ProjectId==project&&a.DatasetId==selection.DatasetId&&
                a.DatasetVersion==selection.Version&&a.Alias==selection.Alias&&a.Format==DatasetFormat.Csv,ct))return null;
        try { var d=await store.FindAsync(owner,selection.DatasetId,selection.Version,market.DeutscheBoerseTermsAccepted,ct);
            return d is null?null:Bind(d,selection.Alias); }
        catch(DatasetFailure){return null;}
    }
    public async Task<WorkerMarketDataset?> ReadAsync(Guid owner,MarketResolvedDataset binding,CancellationToken ct)
    {
        if(!MarketExecutionDatasetRules.Valid([binding])||!await Allowed(owner,ct))return null;
        try {
        var p=await store.ReadAsync(owner,binding.DatasetId,binding.Version,market.DeutscheBoerseTermsAccepted,ct);
        if(p is null||Bind(p.Descriptor,binding.Alias)!=binding)return null;
        DatasetIdentity.ValidatePayload(p);
        var m=p.Descriptor.Manifest;
        return new(binding,new(m.Venue,m.Isin,m.From,m.To,m.Completeness,m.TradeCount),Convert.ToHexStringLower(p.Csv));
        }catch(DatasetFailure){return null;}
    }
}
