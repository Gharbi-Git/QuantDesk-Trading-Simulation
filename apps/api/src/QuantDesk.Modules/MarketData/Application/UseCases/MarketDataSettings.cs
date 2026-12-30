namespace QuantDesk.Modules.MarketData.Application.UseCases;

public sealed class MarketDataSettings
{
    public bool Enabled { get; set; }
    public bool UsageRightsConfirmed { get; set; }
    public bool DeutscheBoerseTermsAccepted { get; set; }
    public string SparceroApiKey { get; set; } = "";
    public string ArchiveRoot { get; set; } = "market-data-cache";
    public string[] AllowedOwnerIds { get; set; } = [];
    public int MaxParallel { get; set; } = 4;
    public int RefreshSeconds { get; set; } = 60;
    public int HistoricalRefreshHours { get; set; } = 24;
    public int MaxResponseBytes { get; set; } = 32 * 1024 * 1024;
    // Expanded daily venue data is streamed; this is a work limit,
    // not a memory allocation or an increase to MaxResponseBytes.
    public int DirectMaxDailyDecompressedBytes { get; set; } = 256 * 1024 * 1024;
    public int MaxTrades { get; set; } = 200_000;
    public int DirectMaxMinuteFiles { get; set; } = 5;
    public int MaxPending { get; set; } = 64;
    public void Validate()
    {
        if (MaxParallel is < 1 or > 8 || RefreshSeconds is < 15 or > 3600 ||
            HistoricalRefreshHours is < 1 or > 168 || MaxResponseBytes is < 1024 or > 64 * 1024 * 1024 ||
            DirectMaxDailyDecompressedBytes is < 1024 or > 512 * 1024 * 1024 ||
            MaxTrades is < 1 or > 500_000 || DirectMaxMinuteFiles is < 1 or > 15 ||
            MaxPending is < 1 or > 128 || string.IsNullOrWhiteSpace(ArchiveRoot))
            throw new InvalidOperationException("Invalid MarketData limits.");
        if (Enabled && (!UsageRightsConfirmed || AllowedOwnerIds.Length == 0 ||
            AllowedOwnerIds.Any(s => !Guid.TryParse(s, out var id) || id == Guid.Empty)))
            throw new InvalidOperationException("MarketData requires verified rights and explicit pilot user IDs.");
        if (Enabled && string.IsNullOrWhiteSpace(SparceroApiKey) && !DeutscheBoerseTermsAccepted)
            throw new InvalidOperationException("Configure at least one permitted provider.");
    }
}
