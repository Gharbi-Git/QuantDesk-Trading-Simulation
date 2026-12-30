namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class WorkspaceLimits
{
    public const int KiB = 1024;

    public const int MiB = 1024 * KiB;

    public const int MaxArchiveEntries = 512;

    // Reserve one archive entry for manifest.json.
    public const int MaxNodes = MaxArchiveEntries - 1;

    public const int MaxFileBytes = 2 * MiB;

    public const int MaxSourceContentBytes = 32 * MiB;

    public const int MaxCompressedArchiveBytes = 8 * MiB;

    public const int MaxExpandedArchiveBytes = 32 * MiB;

    public const int MaxCompressionRatio = 100;
}