using System.Text.Json;

namespace QuantDesk.Modules.StrategyRegistry.Application.Execution;

public sealed record MarketDatasetSelection(string DatasetId,string Version,string Alias,string Format);
public sealed record MarketResolvedDataset(string DatasetId,string Version,string Alias,string Format,
    string ContentRef,string ContentDigest,int SizeBytes,string SchemaRef,string ProvenanceRef);
public sealed record MarketDatasetScope(string Venue,string Isin,DateOnly From,DateOnly To,string Completeness,int TradeCount);
public sealed record WorkerMarketDataset(MarketResolvedDataset Binding,MarketDatasetScope? Scope,string? CsvHex);
public interface IMarketExecutionDatasetResolver
{
    Task<MarketResolvedDataset?> ResolveAsync(Guid owner,Guid project,MarketDatasetSelection selection,CancellationToken ct);
    Task<WorkerMarketDataset?> ReadAsync(Guid owner,MarketResolvedDataset binding,CancellationToken ct);
}
public static class MarketExecutionDatasetRules
{
    // The private 24 MiB bridge also carries up to 16 MiB of source hex.
    // 2 MiB total CSV = 4 MiB hex; reserve headroom for the immutable manifest and envelope.
    public const int MaxBytes=2*1024*1024;
    public const int MaxCount=4;
    public static bool Alias(string? alias)=>alias is {Length:>=1 and <=64} && alias[0] is >= 'a' and <= 'z' &&
        alias.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');
    public static bool Valid(MarketDatasetSelection s)=>s is not null && s.DatasetId is {Length:20} &&
        s.DatasetId.StartsWith("md-",StringComparison.Ordinal) && s.DatasetId.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') &&
        s.Version is {Length:64} && s.Version.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9') &&
        Alias(s.Alias)&&s.Format=="csv";
    public static bool Valid(IReadOnlyList<MarketResolvedDataset> values)=>values.Count is >=1 and <=MaxCount &&
        values.All(x=>x is not null && Valid(new MarketDatasetSelection(x.DatasetId,x.Version,x.Alias,x.Format))&&
            x.ContentRef==x.DatasetId&&ExecutionWire.Digest(x.ContentDigest)&&x.SizeBytes is >0 and <=MaxBytes &&
            x.SchemaRef=="quantdesk-market-csv-v1"&&x.ProvenanceRef==x.Version) &&
        values.Select(x=>x.Alias).Distinct(StringComparer.Ordinal).Count()==values.Count &&
        values.Sum(x=>(long)x.SizeBytes)<=MaxBytes;
    public static MarketResolvedDataset[] Read(JsonElement spec)
    {
        var values=spec.GetProperty("datasets").Deserialize<MarketResolvedDataset[]>(ExecutionWire.Json) ?? throw new JsonException();
        if(!Valid(values))throw new JsonException("Invalid market dataset binding.");
        return values;
    }
}
