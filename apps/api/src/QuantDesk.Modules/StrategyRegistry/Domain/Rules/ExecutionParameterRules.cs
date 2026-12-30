using System.Text;
using System.Text.Json;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class ExecutionParameterRules
{
    public const string EmptyParameters = "{}";

    public const int MaxDocumentBytes = 64 * 1024;

    public const int MaxDepth = 16;

    public const int MaxNodes = 2048;

    public const int MaxContainerItems = 128;

    public const int MaxPropertyNameBytes = 128;

    public const int MaxStringBytes = 8 * 1024;

    private static readonly UTF8Encoding StrictUtf8 =
        new(false, true);

    public static string Validate(string? json)
    {
        // Null here represents an omitted parameter document,
        // not an explicit JSON null value.
        json ??= EmptyParameters;

        if (WorkspacePathRules.GetUtf8ByteCount(json) >
            MaxDocumentBytes)
        {
            throw new ArgumentException(
                "The parameter document exceeds 64 KiB.",
                nameof(json));
        }

        var bytes = StrictUtf8.GetBytes(json);

        try
        {
            var reader = new Utf8JsonReader(
                bytes,
                new JsonReaderOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = MaxDepth + 1
                });

            if (!reader.Read() ||
                reader.TokenType != JsonTokenType.StartObject)
            {
                throw new ArgumentException(
                    "Execution parameters must be a JSON object.",
                    nameof(json));
            }

            var nodeCount = 0;
            var compactBytes = 0;

            ReadValue(
                ref reader,
                0,
                ref nodeCount,
                ref compactBytes);

            if (reader.Read())
            {
                throw new ArgumentException(
                    "Unexpected content after the parameter object.",
                    nameof(json));
            }

            // Preserve the original validated representation.
            // No lossy numeric or string conversion is performed.
            return json;
        }
        catch (JsonException exception)
        {
            throw new ArgumentException(
                "Invalid execution parameter JSON.",
                nameof(json),
                exception);
        }
        catch (InvalidOperationException exception)
        {
            throw new ArgumentException(
                "Invalid execution parameter encoding.",
                nameof(json),
                exception);
        }
    }

    private static void ReadValue(
        ref Utf8JsonReader reader,
        int depth,
        ref int nodeCount,
        ref int compactBytes)
    {
        if (depth > MaxDepth)
        {
            throw new ArgumentException(
                "The parameter document exceeds its maximum depth.");
        }

        nodeCount++;

        if (nodeCount > MaxNodes)
        {
            throw new ArgumentException(
                "The parameter document exceeds its maximum node count.");
        }

        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                ReadObject(
                    ref reader,
                    depth,
                    ref nodeCount,
                    ref compactBytes);
                break;

            case JsonTokenType.StartArray:
                ReadArray(
                    ref reader,
                    depth,
                    ref nodeCount,
                    ref compactBytes);
                break;

            case JsonTokenType.String:
            {
                var value = ReadString(ref reader);

                if (WorkspacePathRules.GetUtf8ByteCount(value) >
                    MaxStringBytes)
                {
                    throw new ArgumentException(
                        "A parameter string exceeds its byte limit.");
                }

                AddBytes(
                    ref compactBytes,
                    GetCompactStringBytes(value));

                break;
            }

            case JsonTokenType.Number:
            {
                if (reader.ValueSpan.Length >
                    QecNumberRules.MaxTokenLength)
                {
                    throw new ArgumentException(
                        "The parameter number exceeds its token limit.");
                }

                var token = Encoding.ASCII.GetString(
                    reader.ValueSpan);

                QecNumberRules.Validate(token);

                AddBytes(
                    ref compactBytes,
                    QecNumberRules.GetCompactByteCount(token));

                break;
            }

            case JsonTokenType.True:
                AddBytes(ref compactBytes, 4);
                break;

            case JsonTokenType.False:
                AddBytes(ref compactBytes, 5);
                break;

            case JsonTokenType.Null:
                AddBytes(ref compactBytes, 4);
                break;

            default:
                throw new ArgumentException(
                    "Unsupported execution parameter value.");
        }
    }

    private static void ReadObject(
        ref Utf8JsonReader reader,
        int depth,
        ref int nodeCount,
        ref int compactBytes)
    {
        var keys = new HashSet<string>(
            StringComparer.Ordinal);

        AddBytes(ref compactBytes, 2);

        while (reader.Read())
        {
            if (reader.TokenType ==
                JsonTokenType.EndObject)
            {
                return;
            }

            if (reader.TokenType !=
                JsonTokenType.PropertyName)
            {
                throw new ArgumentException(
                    "Invalid parameter object.");
            }

            if (keys.Count >= MaxContainerItems)
            {
                throw new ArgumentException(
                    "A parameter object contains too many properties.");
            }

            var key = ReadString(ref reader);

            if (WorkspacePathRules.GetUtf8ByteCount(key) >
                MaxPropertyNameBytes)
            {
                throw new ArgumentException(
                    "A parameter property name exceeds its byte limit.");
            }

            if (!keys.Add(key))
            {
                throw new ArgumentException(
                    "Duplicate parameter property names are forbidden.");
            }

            if (keys.Count > 1)
            {
                AddBytes(ref compactBytes, 1);
            }

            AddBytes(
                ref compactBytes,
                GetCompactStringBytes(key) + 1);

            if (!reader.Read())
            {
                throw new ArgumentException(
                    "Missing parameter property value.");
            }

            ReadValue(
                ref reader,
                depth + 1,
                ref nodeCount,
                ref compactBytes);
        }

        throw new ArgumentException(
            "Incomplete parameter object.");
    }

    private static void ReadArray(
        ref Utf8JsonReader reader,
        int depth,
        ref int nodeCount,
        ref int compactBytes)
    {
        var count = 0;

        AddBytes(ref compactBytes, 2);

        while (reader.Read())
        {
            if (reader.TokenType ==
                JsonTokenType.EndArray)
            {
                return;
            }

            count++;

            if (count > MaxContainerItems)
            {
                throw new ArgumentException(
                    "A parameter array contains too many elements.");
            }

            if (count > 1)
            {
                AddBytes(ref compactBytes, 1);
            }

            ReadValue(
                ref reader,
                depth + 1,
                ref nodeCount,
                ref compactBytes);
        }

        throw new ArgumentException(
            "Incomplete parameter array.");
    }

    private static string ReadString(
        ref Utf8JsonReader reader)
    {
        // Explicitly reject unpaired escaped surrogates,
        // rather than accepting replacement characters.
        if (reader.ValueIsEscaped)
        {
            ValidateEscapedScalars(
                reader.ValueSpan);
        }

        var value = reader.GetString()
            ?? throw new ArgumentException(
                "Invalid parameter string.");

        WorkspacePathRules.GetUtf8ByteCount(value);

        return value;
    }

    private static void ValidateEscapedScalars(
        ReadOnlySpan<byte> raw)
    {
        for (var index = 0;
             index < raw.Length;
             index++)
        {
            if (raw[index] != (byte)'\\')
            {
                continue;
            }

            index++;

            if (index >= raw.Length)
            {
                throw new ArgumentException(
                    "Incomplete JSON escape.");
            }

            if (raw[index] != (byte)'u')
            {
                continue;
            }

            if (index + 4 >= raw.Length)
            {
                throw new ArgumentException(
                    "Incomplete Unicode escape.");
            }

            var code = ParseHex(
                raw.Slice(index + 1, 4));

            index += 4;

            if (code is >= 0xD800 and <= 0xDBFF)
            {
                if (index + 6 >= raw.Length ||
                    raw[index + 1] != (byte)'\\' ||
                    raw[index + 2] != (byte)'u')
                {
                    throw new ArgumentException(
                        "Unpaired Unicode high surrogate.");
                }

                var low = ParseHex(
                    raw.Slice(index + 3, 4));

                if (low is < 0xDC00 or > 0xDFFF)
                {
                    throw new ArgumentException(
                        "Invalid Unicode surrogate pair.");
                }

                index += 6;
            }
            else if (code is >= 0xDC00 and <= 0xDFFF)
            {
                throw new ArgumentException(
                    "Unpaired Unicode low surrogate.");
            }
        }
    }

    private static int ParseHex(
        ReadOnlySpan<byte> bytes)
    {
        var result = 0;

        foreach (var value in bytes)
        {
            var digit = value switch
            {
                >= (byte)'0' and <= (byte)'9'
                    => value - (byte)'0',

                >= (byte)'a' and <= (byte)'f'
                    => value - (byte)'a' + 10,

                >= (byte)'A' and <= (byte)'F'
                    => value - (byte)'A' + 10,

                _ => throw new ArgumentException(
                    "Invalid Unicode escape.")
            };

            result = result * 16 + digit;
        }

        return result;
    }

    private static int GetCompactStringBytes(
        string value)
    {
        var bytes =
            WorkspacePathRules.GetUtf8ByteCount(value) + 2;

        foreach (var character in value)
        {
            if (character is '"' or '\\')
            {
                bytes++;
            }
            else if (character < '\u0020')
            {
                bytes += character is
                    '\b' or '\f' or '\n' or '\r' or '\t'
                        ? 1
                        : 5;
            }
        }

        return bytes;
    }

    private static void AddBytes(
        ref int total,
        int bytes)
    {
        total = checked(total + bytes);

        if (total > MaxDocumentBytes)
        {
            throw new ArgumentException(
                "The compact parameter document exceeds 64 KiB.");
        }
    }
}