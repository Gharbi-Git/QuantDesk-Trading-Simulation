using System.IO.Compression;
using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class SourceArchiveTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static SourceArchive CreateArchive()
    {
        var sample = CreateSampleZip();

        return SourceArchive.CreateFromValidatedArchive(
            Guid.NewGuid(),
            sample.Content,
            sample.ExpandedSize,
            sample.EntryCount,
            Now);
    }

    private static (
        byte[] Content,
        long ExpandedSize,
        int EntryCount) CreateSampleZip()
    {
        const string manifest =
            "{\"formatVersion\":\"1.0\"}";

        using var stream = new MemoryStream();

        using (var zip = new ZipArchive(
                   stream,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            var entry = zip.CreateEntry(
                "manifest.json",
                CompressionLevel.NoCompression);

            using var entryStream = entry.Open();

            var bytes = Encoding.UTF8.GetBytes(manifest);

            entryStream.Write(bytes);
        }

        return (
            stream.ToArray(),
            Encoding.UTF8.GetByteCount(manifest),
            1);
    }

    [Fact]
    public void ArchiveInitializesMetadataCorrectly()
    {
        var projectId = Guid.NewGuid();

        var sample = CreateSampleZip();

        var archive =
            SourceArchive.CreateFromValidatedArchive(
                projectId,
                sample.Content,
                sample.ExpandedSize,
                sample.EntryCount,
                Now);

        Assert.NotEqual(Guid.Empty, archive.Id);

        Assert.Equal(projectId, archive.ProjectId);

        Assert.Equal("1.0", archive.FormatVersion);

        Assert.Equal(
            sample.Content.LongLength,
            archive.CompressedSizeBytes);

        Assert.Equal(
            sample.ExpandedSize,
            archive.UncompressedSizeBytes);

        Assert.Equal(
            sample.EntryCount,
            archive.EntryCount);

        Assert.Equal(Now, archive.CreatedAtUtc);

        Assert.Equal(
            SourceArchive.CalculateDigest(sample.Content),
            archive.Digest);

        Assert.True(archive.VerifyIntegrity());
    }

    [Fact]
    public void ArchivesHaveIndependentIdentities()
    {
        var first = CreateArchive();

        var second = CreateArchive();

        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public void ArchiveRejectsEmptyProjectIdentity()
    {
        var sample = CreateSampleZip();

        Assert.Throws<ArgumentException>(() =>
            SourceArchive.CreateFromValidatedArchive(
                Guid.Empty,
                sample.Content,
                sample.ExpandedSize,
                sample.EntryCount,
                Now));
    }

    [Fact]
    public void ArchiveRejectsNullContent()
    {
        Assert.Throws<ArgumentNullException>(() =>
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                null!,
                10,
                1,
                Now));
    }

    [Fact]
    public void ArchiveRejectsEmptyContent()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                Array.Empty<byte>(),
                10,
                1,
                Now));
    }

    [Fact]
    public void ArchiveRejectsNonUtcTimestamp()
    {
        var sample = CreateSampleZip();

        var timestamp = DateTime.SpecifyKind(
            Now,
            DateTimeKind.Unspecified);

        Assert.Throws<ArgumentException>(() =>
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                sample.Content,
                sample.ExpandedSize,
                sample.EntryCount,
                timestamp));
    }

    [Fact]
    public void InputArrayCannotModifyStoredArchive()
    {
        var sample = CreateSampleZip();

        var expectedContent =
            (byte[])sample.Content.Clone();

        var archive =
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                sample.Content,
                sample.ExpandedSize,
                sample.EntryCount,
                Now);

        sample.Content[0] ^= 0xFF;

        Assert.Equal(
            expectedContent,
            archive.GetVerifiedContent());

        Assert.True(archive.VerifyIntegrity());
    }

    [Fact]
    public void ReturnedArrayCannotModifyStoredArchive()
    {
        var archive = CreateArchive();

        var original = archive.GetVerifiedContent();

        var returned = archive.GetVerifiedContent();

        returned[0] ^= 0xFF;

        Assert.Equal(
            original,
            archive.GetVerifiedContent());

        Assert.True(archive.VerifyIntegrity());
    }

    [Fact]
    public void EachContentReadReturnsIndependentArray()
    {
        var archive = CreateArchive();

        var first = archive.GetVerifiedContent();

        var second = archive.GetVerifiedContent();

        Assert.NotSame(first, second);

        Assert.Equal(first, second);
    }

    [Fact]
    public void DigestMatchesKnownSha256TestVector()
    {
        var bytes = Encoding.UTF8.GetBytes("abc");

        var digest =
            SourceArchive.CalculateDigest(bytes);

        Assert.Equal(
            "sha256:ba7816bf8f01cfea414140de5dae2223" +
            "b00361a396177a9cb410ff61f20015ad",
            digest);
    }

    [Fact]
    public void DigestUsesQecRepresentation()
    {
        var archive = CreateArchive();

        Assert.StartsWith(
            "sha256:",
            archive.Digest);

        Assert.Equal(
            71,
            archive.Digest.Length);

        Assert.Matches(
            @"^sha256:[a-f0-9]{64}\z",
            archive.Digest);
    }

    [Fact]
    public void IdenticalBytesProduceIdenticalDigests()
    {
        var bytes = Encoding.UTF8.GetBytes(
            "QuantDesk");

        var copy = (byte[])bytes.Clone();

        Assert.Equal(
            SourceArchive.CalculateDigest(bytes),
            SourceArchive.CalculateDigest(copy));
    }

    [Fact]
    public void ModifiedBytesProduceDifferentDigest()
    {
        var bytes = Encoding.UTF8.GetBytes(
            "QuantDesk");

        var modified = (byte[])bytes.Clone();

        modified[0] ^= 0xFF;

        Assert.NotEqual(
            SourceArchive.CalculateDigest(bytes),
            SourceArchive.CalculateDigest(modified));
    }

    // The following tests exercise aggregate domain
    // boundaries using synthetic byte arrays.
    //
    // They do not assert that these bytes represent
    // structurally valid ZIP archives.

    [Fact]
    public void MaximumCompressedSizeIsAccepted()
    {
        var content = new byte[
            WorkspaceLimits.MaxCompressedArchiveBytes];

        var archive =
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                content,
                content.LongLength,
                1,
                Now);

        Assert.Equal(
            (long)WorkspaceLimits.MaxCompressedArchiveBytes,
            archive.CompressedSizeBytes);
    }

    [Fact]
    public void ExcessiveCompressedSizeIsRejected()
    {
        var content = new byte[
            WorkspaceLimits.MaxCompressedArchiveBytes + 1];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                content,
                100,
                1,
                Now));
    }

    [Fact]
    public void MaximumExpandedSizeIsAccepted()
    {
        var content = new byte[WorkspaceLimits.MiB];

        var archive =
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                content,
                WorkspaceLimits.MaxExpandedArchiveBytes,
                1,
                Now);

        Assert.Equal(
            (long)WorkspaceLimits.MaxExpandedArchiveBytes,
            archive.UncompressedSizeBytes);
    }

    [Fact]
    public void ExcessiveExpandedSizeIsRejected()
    {
        var content = new byte[WorkspaceLimits.MiB];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                content,
                WorkspaceLimits.MaxExpandedArchiveBytes + 1L,
                1,
                Now));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void NonPositiveExpandedSizeIsRejected(
        long expandedSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                new byte[100],
                expandedSize,
                1,
                Now));
    }

    [Fact]
    public void MaximumEntryCountIsAccepted()
    {
        var archive =
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                new byte[10000],
                10000,
                WorkspaceLimits.MaxArchiveEntries,
                Now);

        Assert.Equal(
            WorkspaceLimits.MaxArchiveEntries,
            archive.EntryCount);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(513)]
    public void InvalidEntryCountIsRejected(
        int entryCount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                new byte[100],
                100,
                entryCount,
                Now));
    }

    [Fact]
    public void MaximumCompressionRatioIsAccepted()
    {
        var content = new byte[1000];

        var archive =
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                content,
                100000,
                1,
                Now);

        Assert.Equal(
            100000L,
            archive.UncompressedSizeBytes);

        Assert.True(archive.VerifyIntegrity());
    }

    [Fact]
    public void ExcessiveCompressionRatioIsRejected()
    {
        var content = new byte[1000];

        Assert.Throws<ArgumentException>(() =>
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                content,
                100001,
                1,
                Now));
    }

    [Fact]
    public void ArchiveCanBeReadAfterCreation()
    {
        var archive = CreateArchive();

        var content = archive.GetVerifiedContent();

        using var stream = new MemoryStream(content);

        using var zip = new ZipArchive(
            stream,
            ZipArchiveMode.Read);

        var entry = zip.GetEntry("manifest.json");

        Assert.NotNull(entry);

        using var reader = new StreamReader(
            entry!.Open());

        Assert.Equal(
            "{\"formatVersion\":\"1.0\"}",
            reader.ReadToEnd());
    }

    [Fact]
    public void ArchiveMetadataHasNoPublicSetters()
    {
        var properties =
            typeof(SourceArchive).GetProperties();

        Assert.All(
            properties,
            property => Assert.False(
                property.SetMethod?.IsPublic ?? false));
    }

    [Fact]
    public void ArchiveDoesNotExposeBinaryArrayProperty()
    {
        var properties =
            typeof(SourceArchive).GetProperties();

        Assert.DoesNotContain(
            properties,
            property =>
                property.PropertyType == typeof(byte[]));
    }
}