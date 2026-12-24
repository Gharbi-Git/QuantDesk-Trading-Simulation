using System.Security.Cryptography;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Entities;

public sealed class SourceArchive
{
    public const string CurrentFormatVersion = "1.0";
    public const string NativeFormatVersion = "2.0";
    public static bool IsSupportedFormat(string version) =>
        version is CurrentFormatVersion or NativeFormatVersion;

    private byte[] _content = Array.Empty<byte>();

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public string FormatVersion { get; private set; } =
        string.Empty;

    public string Digest { get; private set; } =
        string.Empty;

    public long CompressedSizeBytes { get; private set; }

    public long UncompressedSizeBytes { get; private set; }

    public int EntryCount { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    private SourceArchive() { }

    /// <summary>
    /// Creates an immutable archive from bytes produced by
    /// the trusted workspace archive service.
    ///
    /// The caller must validate the actual ZIP structure,
    /// manifest, entry types and expanded sizes before calling
    /// this factory.
    ///
    /// This factory enforces aggregate metadata constraints
    /// and computes the digest from the exact stored bytes.
    /// </summary>
    public static SourceArchive CreateFromValidatedArchive(
        Guid projectId,
        byte[] content,
        long uncompressedSizeBytes,
        int entryCount,
        DateTime utcNow, string formatVersion = CurrentFormatVersion)
    {
        if (!IsSupportedFormat(formatVersion)) throw new ArgumentException("Unsupported archive format.", nameof(formatVersion));
        if (projectId == Guid.Empty)
        {
            throw new ArgumentException(
                "A project identifier is required.",
                nameof(projectId));
        }

        ArgumentNullException.ThrowIfNull(content);

        if (utcNow.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException(
                "The timestamp must be UTC.",
                nameof(utcNow));
        }

        ValidateSizes(
            content.LongLength,
            uncompressedSizeBytes,
            entryCount);

        // Never retain a mutable reference supplied
        // by the caller.
        var ownedContent = (byte[])content.Clone();

        return new SourceArchive
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            FormatVersion = formatVersion,
            Digest = CalculateDigest(ownedContent),
            CompressedSizeBytes = ownedContent.LongLength,
            UncompressedSizeBytes = uncompressedSizeBytes,
            EntryCount = entryCount,
            CreatedAtUtc = utcNow,
            _content = ownedContent
        };
    }

    /// <summary>
    /// Checks the stored binary content against its
    /// recorded digest and aggregate metadata.
    ///
    /// This is not a ZIP structure or manifest validator.
    /// </summary>
    public bool VerifyIntegrity()
    {
        if (Id == Guid.Empty ||
            ProjectId == Guid.Empty ||
            CreatedAtUtc.Kind != DateTimeKind.Utc ||
            !IsSupportedFormat(FormatVersion) ||
            _content is null ||
            _content.LongLength != CompressedSizeBytes)
        {
            return false;
        }

        try
        {
            ValidateSizes(
                CompressedSizeBytes,
                UncompressedSizeBytes,
                EntryCount);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return string.Equals(
            Digest,
            CalculateDigest(_content),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns an independent copy of the archive bytes.
    /// Never exposes the internal mutable array.
    /// </summary>
    public byte[] GetVerifiedContent()
    {
        if (!VerifyIntegrity())
        {
            throw new InvalidDataException(
                "Source archive integrity verification failed.");
        }

        return (byte[])_content.Clone();
    }

    public static string CalculateDigest(
        ReadOnlySpan<byte> content)
    {
        var hash = SHA256.HashData(content);

        return "sha256:" +
            Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void ValidateSizes(
        long compressedSizeBytes,
        long uncompressedSizeBytes,
        int entryCount)
    {
        if (compressedSizeBytes is < 1 or
            > WorkspaceLimits.MaxCompressedArchiveBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(compressedSizeBytes),
                "Compressed archive size is outside its permitted limits.");
        }

        // Our archive format always contains a manifest,
        // even when the logical workspace is empty.
        if (uncompressedSizeBytes is < 1 or
            > WorkspaceLimits.MaxExpandedArchiveBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(uncompressedSizeBytes),
                "Expanded archive size is outside its permitted limits.");
        }

        if (entryCount is < 1 or
            > WorkspaceLimits.MaxArchiveEntries)
        {
            throw new ArgumentOutOfRangeException(
                nameof(entryCount),
                "Archive entry count is outside its permitted limits.");
        }

        var maximumExpandedSize = checked(
            compressedSizeBytes *
            WorkspaceLimits.MaxCompressionRatio);

        if (uncompressedSizeBytes > maximumExpandedSize)
        {
            throw new ArgumentException(
                "The archive exceeds its maximum compression ratio.",
                nameof(uncompressedSizeBytes));
        }
    }
}