
using System.Buffers.Binary;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

internal static class ZipSourceArchiveStructure
{
    private const uint LocalHeaderSignature = 0x04034B50;

    private const uint CentralHeaderSignature = 0x02014B50;

    private const uint EndSignature = 0x06054B50;

    private const int LocalHeaderSize = 30;

    private const int CentralHeaderSize = 46;

    private const int EndRecordSize = 22;

    private const ushort Utf8Flag = 0x0800;

    private const ushort StoredMethod = 0;

    private const ushort DeflateMethod = 8;

    private static readonly uint[] CrcTable =
        CreateCrcTable();

    public static IReadOnlyDictionary<string, uint> Validate(
        byte[] bytes,
        int expectedEntryCount, bool portableProjectZip = false)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        Require(
            bytes.Length >= EndRecordSize &&
            bytes.LongLength <=
                WorkspaceLimits.MaxCompressedArchiveBytes,
            "Invalid ZIP binary size.");

        Require(
            expectedEntryCount >= 1 &&
            expectedEntryCount <=
                WorkspaceLimits.MaxArchiveEntries,
            "Invalid expected ZIP entry count.");

        // QuantDesk archives have no archive comment.
        //
        // The EOCD record must therefore occupy
        // exactly the final 22 bytes.

        var endOffset =
            bytes.Length - EndRecordSize;

        Require(
            ReadUInt32(bytes, endOffset) == EndSignature,
            "Missing or invalid ZIP end record.");

        Require(
            ReadUInt16(bytes, endOffset + 4) == 0 &&
            ReadUInt16(bytes, endOffset + 6) == 0,
            "Multi-volume ZIP archives are unsupported.");

        var diskEntryCount =
            ReadUInt16(bytes, endOffset + 8);

        var totalEntryCount =
            ReadUInt16(bytes, endOffset + 10);

        Require(
            diskEntryCount == totalEntryCount &&
            totalEntryCount == expectedEntryCount &&
            totalEntryCount <=
                WorkspaceLimits.MaxArchiveEntries,
            "Invalid ZIP directory entry count.");

        Require(
            ReadUInt16(bytes, endOffset + 20) == 0,
            "ZIP archive comments are unsupported.");

        var centralSize = ToInt32(
            ReadUInt32(bytes, endOffset + 12));

        var centralOffset = ToInt32(
            ReadUInt32(bytes, endOffset + 16));

        Require(
            centralOffset <= endOffset &&
            centralSize == endOffset - centralOffset,
            "Invalid ZIP central directory bounds.");

        var checksums =
            new Dictionary<string, uint>(
                StringComparer.Ordinal);

        var position = centralOffset;

        var nextLocalOffset = 0;

        for (var index = 0;
             index < totalEntryCount;
             index++)
        {
            Require(
                position <= endOffset - CentralHeaderSize,
                "Truncated ZIP central directory.");

            Require(
                ReadUInt32(bytes, position) ==
                    CentralHeaderSignature,
                "Invalid central directory signature.");

            var requiredVersion =
                ReadUInt16(bytes, position + 6);

            var flags =
                ReadUInt16(bytes, position + 8);

            var method =
                ReadUInt16(bytes, position + 10);

            var modificationTime =
                ReadUInt32(bytes, position + 12);

            var crc =
                ReadUInt32(bytes, position + 16);

            var compressedSize = ToInt32(
                ReadUInt32(bytes, position + 20));

            var expandedSize = ToInt32(
                ReadUInt32(bytes, position + 24));

            var nameLength =
                ReadUInt16(bytes, position + 28);

            var extraLength =
                ReadUInt16(bytes, position + 30);

            var commentLength =
                ReadUInt16(bytes, position + 32);

            var diskNumber =
                ReadUInt16(bytes, position + 34);

            var externalAttributes =
                ReadUInt32(bytes, position + 38);

            var localOffset = ToInt32(
                ReadUInt32(bytes, position + 42));

            Require(
                requiredVersion >= 10 &&
                requiredVersion <= 20,
                "Unsupported ZIP extraction version.");

            // Only the UTF-8 flag is permitted.
            //
            // This excludes encryption, data
            // descriptors and other unsupported flags.

            Require(
                (flags & ~Utf8Flag) == 0,
                "Unsupported ZIP general-purpose flags.");

            Require(
                method == StoredMethod ||
                method == DeflateMethod,
                "Unsupported ZIP compression method.");

            Require(
                method != StoredMethod ||
                compressedSize == expandedSize,
                "Invalid stored entry sizes.");

            Require(
                diskNumber == 0,
                "Multi-volume ZIP entries are unsupported.");

            Require(
                extraLength == 0 &&
                commentLength == 0,
                "ZIP extra fields and comments are unsupported.");

            Require(
                externalAttributes == 0 || (portableProjectZip &&
                    (((externalAttributes >> 16) & 0xF000) is 0 or 0x4000 or 0x8000) &&
                    (externalAttributes & 0x0000FF00) == 0),
                "Unsupported ZIP external attributes.");

            Require(
                nameLength > 0 &&
                nameLength <=
                    endOffset -
                    position -
                    CentralHeaderSize,
                "Invalid ZIP entry name length.");

            var nameBytes = Slice(
                bytes,
                position + CentralHeaderSize,
                nameLength);

            if ((flags & Utf8Flag) == 0)
            {
                // Without the UTF-8 flag, only
                // unambiguous ASCII names are accepted.

                foreach (var value in nameBytes)
                {
                    Require(
                        value <= 0x7F,
                        "Non-ASCII ZIP name without UTF-8 flag.");
                }
            }

            var name =
                SourceArchiveFormat.StrictUtf8
                    .GetString(nameBytes);

            Require(
                !name.Contains('\0'),
                "ZIP entry names cannot contain NUL.");

            Require(
                checksums.TryAdd(name, crc),
                "Duplicate ZIP entry name.");

            // QuantDesk archives use contiguous local
            // records in central directory order.
            //
            // This rejects overlapping entries, hidden
            // prefixes and unexpected gaps.

            Require(
                localOffset == nextLocalOffset &&
                localOffset <=
                    centralOffset - LocalHeaderSize,
                "Invalid ZIP local record offset.");

            Require(
                ReadUInt32(bytes, localOffset) ==
                    LocalHeaderSignature,
                "Invalid ZIP local header signature.");

            Require(
                ReadUInt16(bytes, localOffset + 4) ==
                    requiredVersion,
                "ZIP extraction versions do not match.");

            Require(
                ReadUInt16(bytes, localOffset + 6) ==
                    flags,
                "ZIP flags do not match.");

            Require(
                ReadUInt16(bytes, localOffset + 8) ==
                    method,
                "ZIP compression methods do not match.");

            Require(
                ReadUInt32(bytes, localOffset + 10) ==
                    modificationTime,
                "ZIP entry timestamps do not match.");

            Require(
                ReadUInt32(bytes, localOffset + 14) ==
                    crc,
                "ZIP CRC fields do not match.");

            Require(
                ReadUInt32(bytes, localOffset + 18) ==
                    (uint)compressedSize &&
                ReadUInt32(bytes, localOffset + 22) ==
                    (uint)expandedSize,
                "ZIP entry size fields do not match.");

            var localNameLength =
                ReadUInt16(bytes, localOffset + 26);

            var localExtraLength =
                ReadUInt16(bytes, localOffset + 28);

            Require(
                localNameLength == nameLength &&
                localExtraLength == 0,
                "Invalid ZIP local header lengths.");

            var localNameOffset =
                localOffset + LocalHeaderSize;

            Require(
                localNameLength <=
                    centralOffset - localNameOffset,
                "ZIP local filename exceeds its bounds.");

            var localNameBytes = Slice(
                bytes,
                localNameOffset,
                localNameLength);

            Require(
                localNameBytes.SequenceEqual(nameBytes),
                "ZIP local and central filenames do not match.");

            var dataOffset =
                localNameOffset + localNameLength;

            Require(
                compressedSize <=
                    centralOffset - dataOffset,
                "Compressed ZIP entry exceeds its bounds.");

            nextLocalOffset =
                dataOffset + compressedSize;

            position +=
                CentralHeaderSize + nameLength;
        }

        Require(
            position == endOffset,
            "Unexpected central directory content.");

        Require(
            nextLocalOffset == centralOffset,
            "Unexpected bytes between ZIP local records and directory.");

        return checksums;
    }

    public static uint ComputeCrc32(
        ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;

        foreach (var value in bytes)
        {
            var index = (int)(
                (crc ^ value) & 0xFF);

            crc =
                CrcTable[index] ^
                (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] CreateCrcTable()
    {
        const uint polynomial = 0xEDB88320;

        var table = new uint[256];

        for (var index = 0;
             index < table.Length;
             index++)
        {
            var value = (uint)index;

            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) != 0
                    ? polynomial ^ (value >> 1)
                    : value >> 1;
            }

            table[index] = value;
        }

        return table;
    }

    private static ushort ReadUInt16(
        byte[] bytes,
        int offset)
    {
        return BinaryPrimitives
            .ReadUInt16LittleEndian(
                Slice(bytes, offset, 2));
    }

    private static uint ReadUInt32(
        byte[] bytes,
        int offset)
    {
        return BinaryPrimitives
            .ReadUInt32LittleEndian(
                Slice(bytes, offset, 4));
    }

    private static ReadOnlySpan<byte> Slice(
        byte[] bytes,
        int offset,
        int length)
    {
        Require(
            offset >= 0 &&
            length >= 0 &&
            offset <= bytes.Length &&
            length <= bytes.Length - offset,
            "ZIP binary field exceeds its bounds.");

        return bytes.AsSpan(offset, length);
    }

    private static int ToInt32(uint value)
    {
        Require(
            value <= int.MaxValue,
            "ZIP64 or oversized ZIP fields are unsupported.");

        return (int)value;
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }
}
