
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ZipSourceArchiveStructureTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static SourceArchive CreateValidArchive()
    {
        var workspace = WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.py",
                    "print('QuantDesk')\n"),

                WorkspaceNode.CreateFolder(
                    "models",
                    null,
                    "models"),

                WorkspaceNode.CreateFile(
                    "pricing",
                    "models",
                    "pricing.py",
                    "def price():\n    return 100.0\n")
            });

        return new ZipSourceArchiveWriter().Create(
            Guid.NewGuid(),
            workspace,
            Now);
    }

    private static ushort ReadUInt16(
        byte[] bytes,
        int offset)
    {
        return BinaryPrimitives
            .ReadUInt16LittleEndian(
                bytes.AsSpan(offset, 2));
    }

    private static uint ReadUInt32(
        byte[] bytes,
        int offset)
    {
        return BinaryPrimitives
            .ReadUInt32LittleEndian(
                bytes.AsSpan(offset, 4));
    }

    private static void WriteUInt16(
        byte[] bytes,
        int offset,
        ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(
            bytes.AsSpan(offset, 2),
            value);
    }

    private static void WriteUInt32(
        byte[] bytes,
        int offset,
        uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.AsSpan(offset, 4),
            value);
    }

    private static byte[] MutateArchive(
        byte[] bytes,
        string scenario)
    {
        var end =
            bytes.Length - 22;

        var central = checked(
            (int)ReadUInt32(bytes, end + 16));

        var local = checked(
            (int)ReadUInt32(bytes, central + 42));

        switch (scenario)
        {
            case "trailing-byte":
                Array.Resize(
                    ref bytes,
                    bytes.Length + 1);

                return bytes;

            case "prefix-byte":
                return new byte[] { 0 }
                    .Concat(bytes)
                    .ToArray();

            case "end-signature":
                WriteUInt32(
                    bytes,
                    end,
                    0);

                break;

            case "multi-disk":
                WriteUInt16(
                    bytes,
                    end + 4,
                    1);

                break;

            case "zip64-count":
                WriteUInt16(
                    bytes,
                    end + 8,
                    ushort.MaxValue);

                WriteUInt16(
                    bytes,
                    end + 10,
                    ushort.MaxValue);

                break;

            case "central-signature":
                WriteUInt32(
                    bytes,
                    central,
                    0);

                break;

            case "central-size":
                var centralSize =
                    ReadUInt32(bytes, end + 12);

                WriteUInt32(
                    bytes,
                    end + 12,
                    centralSize + 1);

                break;

            case "local-signature":
                WriteUInt32(
                    bytes,
                    local,
                    0);

                break;

            case "local-name":
                bytes[local + 30] = (byte)'x';

                break;

            case "local-crc":
                var localCrc =
                    ReadUInt32(bytes, local + 14);

                WriteUInt32(
                    bytes,
                    local + 14,
                    localCrc ^ 1u);

                break;

            case "matching-bad-crc":
                var invalidCrc =
                    ReadUInt32(bytes, central + 16)
                    ^ 1u;

                // Both headers agree, but neither
                // describes the actual content CRC.

                WriteUInt32(
                    bytes,
                    central + 16,
                    invalidCrc);

                WriteUInt32(
                    bytes,
                    local + 14,
                    invalidCrc);

                break;

            case "encryption":
                var encryptionFlags = (ushort)(
                    ReadUInt16(bytes, central + 8)
                    | 0x0001);

                WriteUInt16(
                    bytes,
                    central + 8,
                    encryptionFlags);

                WriteUInt16(
                    bytes,
                    local + 6,
                    encryptionFlags);

                break;

            case "data-descriptor":
                var descriptorFlags = (ushort)(
                    ReadUInt16(bytes, central + 8)
                    | 0x0008);

                WriteUInt16(
                    bytes,
                    central + 8,
                    descriptorFlags);

                WriteUInt16(
                    bytes,
                    local + 6,
                    descriptorFlags);

                break;

            case "unsupported-method":
                WriteUInt16(
                    bytes,
                    central + 10,
                    99);

                WriteUInt16(
                    bytes,
                    local + 8,
                    99);

                break;

            case "local-extra":
                WriteUInt16(
                    bytes,
                    local + 28,
                    1);

                break;

            case "central-extra":
                WriteUInt16(
                    bytes,
                    central + 30,
                    1);

                break;

            case "central-comment":
                WriteUInt16(
                    bytes,
                    central + 32,
                    1);

                break;

            case "external-attributes":
                // Unix symbolic link representation.

                WriteUInt32(
                    bytes,
                    central + 38,
                    0xA1FF0000u);

                break;

            case "local-offset":
                WriteUInt32(
                    bytes,
                    central + 42,
                    1);

                break;

            case "invalid-utf8-name":
                bytes[central + 46] = 0xFF;

                bytes[local + 30] = 0xFF;

                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(scenario),
                    scenario,
                    "Unknown ZIP mutation.");
        }

        return bytes;
    }

    [Fact]
    public void ProductionArchivePassesStructuralValidation()
    {
        var original = CreateValidArchive();

        var reconstructed =
            new ZipSourceArchiveReader()
                .Read(original);

        Assert.Equal(
            3,
            reconstructed.Nodes.Count);

        Assert.Equal(
            "models/pricing.py",
            reconstructed.GetPath("pricing"));

        Assert.Equal(
            "def price():\n    return 100.0\n",
            reconstructed.GetNode("pricing").Content);
    }

    [Theory]
    [InlineData("trailing-byte")]
    [InlineData("prefix-byte")]
    [InlineData("end-signature")]
    [InlineData("multi-disk")]
    [InlineData("zip64-count")]
    [InlineData("central-signature")]
    [InlineData("central-size")]
    [InlineData("local-signature")]
    [InlineData("local-name")]
    [InlineData("local-crc")]
    [InlineData("matching-bad-crc")]
    [InlineData("encryption")]
    [InlineData("data-descriptor")]
    [InlineData("unsupported-method")]
    [InlineData("local-extra")]
    [InlineData("central-extra")]
    [InlineData("central-comment")]
    [InlineData("external-attributes")]
    [InlineData("local-offset")]
    [InlineData("invalid-utf8-name")]
    public void MalformedZipIsRejectedDespiteValidSha256(
        string scenario)
    {
        var original = CreateValidArchive();

        var mutatedBytes = MutateArchive(
            original.GetVerifiedContent(),
            scenario);

        var malformed =
            SourceArchive.CreateFromValidatedArchive(
                original.ProjectId,
                mutatedBytes,
                original.UncompressedSizeBytes,
                original.EntryCount,
                Now);

        // The archive entity has calculated a new
        // SHA-256 digest for the modified bytes.

        Assert.True(malformed.VerifyIntegrity());

        Assert.NotEqual(
            original.Digest,
            malformed.Digest);

        var reader =
            new ZipSourceArchiveReader();

        Assert.Throws<InvalidDataException>(
            () => reader.Read(malformed));
    }

    [Fact]
    public void StoredEntryContentCorruptionIsRejected()
    {
        // Leading whitespace lets us modify the
        // source bytes without invalidating JSON.

        var manifestBytes =
            Encoding.UTF8.GetBytes(
                " {\"formatVersion\":\"1.0\",\"nodes\":[]}");

        using var buffer = new MemoryStream();

        using (var zip = new ZipArchive(
                   buffer,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            var entry = zip.CreateEntry(
                "manifest.json",
                CompressionLevel.NoCompression);

            entry.LastWriteTime =
                new DateTimeOffset(
                    2000,
                    1,
                    1,
                    0,
                    0,
                    0,
                    TimeSpan.Zero);

            entry.ExternalAttributes = 0;

            using var stream = entry.Open();

            stream.Write(manifestBytes);
        }

        var bytes = buffer.ToArray();

        Assert.Equal(
            (ushort)0,
            ReadUInt16(bytes, 8));

        var nameLength =
            ReadUInt16(bytes, 26);

        var extraLength =
            ReadUInt16(bytes, 28);

        var dataOffset =
            30 + nameLength + extraLength;

        // Replace the first space with a tab.
        //
        // The JSON remains valid, but the ZIP
        // CRC32 no longer matches its contents.

        Assert.Equal(
            (byte)' ',
            bytes[dataOffset]);

        bytes[dataOffset] = (byte)'\t';

        var corrupted =
            SourceArchive.CreateFromValidatedArchive(
                Guid.NewGuid(),
                bytes,
                manifestBytes.LongLength,
                1,
                Now);

        Assert.True(corrupted.VerifyIntegrity());

        Assert.Throws<InvalidDataException>(
            () => new ZipSourceArchiveReader()
                .Read(corrupted));
    }
}
