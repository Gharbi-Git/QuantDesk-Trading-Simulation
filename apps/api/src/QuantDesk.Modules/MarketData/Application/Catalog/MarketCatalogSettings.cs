namespace QuantDesk.Modules.MarketData.Application.Catalog;

public sealed class MarketCatalogSettings
{
    public bool Enabled { get; set; }
    public bool ReferenceRightsConfirmed { get; set; }
    public bool ImportsEnabled { get; set; }
    // Imports are global catalog mutations: separately nominate operators, not all pilot readers.
    public string[] ImportOperatorIds { get; set; } = [];
    public int MaxImportBytes { get; set; } = 32 * 1024 * 1024;
    public int MaxImportRows { get; set; } = 100_000;

    public void Validate()
    {
        if (MaxImportBytes is < 1024 or > 64 * 1024 * 1024 || MaxImportRows is < 1 or > 200_000)
            throw new InvalidOperationException("Invalid MarketCatalog limits.");
        if (Enabled && !ReferenceRightsConfirmed)
            throw new InvalidOperationException("MarketCatalog requires reference data rights confirmation.");
        if (ImportsEnabled && (!Enabled || ImportOperatorIds.Length == 0 ||
            ImportOperatorIds.Any(s => !Guid.TryParse(s, out var id) || id == Guid.Empty)))
            throw new InvalidOperationException("MarketCatalog imports require explicit operator IDs.");
    }
}
