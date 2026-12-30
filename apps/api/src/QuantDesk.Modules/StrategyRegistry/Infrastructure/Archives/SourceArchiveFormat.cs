using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

internal static class SourceArchiveFormat
{
    public const string Version =
        SourceArchive.CurrentFormatVersion;

    public const string ManifestPath = "manifest.json";

    public const string SourcePrefix = "source/";

    public const string FileKind = "file";
    public const string BinaryKind = "binary";

    public const string FolderKind = "folder";

    public const int MaxManifestBytes =
        1024 * 1024;

    public static readonly DateTimeOffset EntryTimestamp =
        new(
            2000,
            1,
            1,
            0,
            0,
            0,
            TimeSpan.Zero);

    public static readonly UTF8Encoding StrictUtf8 =
        new(
            encoderShouldEmitUTF8Identifier: false,
            throwOnInvalidBytes: true);
}