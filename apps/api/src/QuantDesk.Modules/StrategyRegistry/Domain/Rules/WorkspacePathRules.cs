using System.Text;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class WorkspacePathRules
{
    public const int MaxIdentifierLength = 128;
    public const int MaxNameLength = 120;
    public const int MaxSegmentBytes = 128;
    public const int MaxPathBytes = 512;
    public const int MaxPathDepth = 16;

    private const string ForbiddenCharacters =
        "<>:\"/\\|?*";

    private static readonly UTF8Encoding StrictUtf8 =
        new(false, true);

    private static readonly HashSet<string> ReservedNames =
        CreateReservedNames();

    public static string ValidateIdentifier(string? value)
    {
        if (string.IsNullOrEmpty(value) ||
            value.Length > MaxIdentifierLength)
        {
            throw new ArgumentException(
                "Invalid workspace node identifier.",
                nameof(value));
        }

        foreach (var character in value)
        {
            var allowed =
                character is >= 'A' and <= 'Z' ||
                character is >= 'a' and <= 'z' ||
                character is >= '0' and <= '9' ||
                character is '_' or '-' or '.' or ':';

            if (!allowed)
            {
                throw new ArgumentException(
                    "The identifier contains invalid characters.",
                    nameof(value));
            }
        }

        return value;
    }

    public static string ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            name.Length > MaxNameLength)
        {
            throw new ArgumentException(
                $"Workspace names must contain 1 to {MaxNameLength} characters.",
                nameof(name));
        }

        if (!string.Equals(
                name,
                name.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Workspace names cannot contain surrounding whitespace.",
                nameof(name));
        }

        if (name is "." or ".." ||
            name.EndsWith('.') ||
            name.EndsWith(' '))
        {
            throw new ArgumentException(
                "Invalid workspace name.",
                nameof(name));
        }

        foreach (var character in name)
        {
            if (character < '\u0020' ||
                character == '\u007F' ||
                ForbiddenCharacters.Contains(character))
            {
                throw new ArgumentException(
                    "The workspace name contains forbidden characters.",
                    nameof(name));
            }
        }

        if (GetUtf8ByteCount(name) > MaxSegmentBytes)
        {
            throw new ArgumentException(
                "The workspace name exceeds its UTF-8 byte limit.",
                nameof(name));
        }

        if (!name.IsNormalized(NormalizationForm.FormC))
        {
            throw new ArgumentException(
                "Workspace names must use Unicode NFC normalization.",
                nameof(name));
        }

        var baseName = name.Split('.')[0].TrimEnd(' ');

        if (ReservedNames.Contains(baseName))
        {
            throw new ArgumentException(
                "The workspace name is reserved.",
                nameof(name));
        }

        return name;
    }

    public static string ValidateRelativePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw new ArgumentException(
                "A relative path is required.",
                nameof(path));
        }

        if (GetUtf8ByteCount(path) > MaxPathBytes)
        {
            throw new ArgumentException(
                "The relative path exceeds its UTF-8 byte limit.",
                nameof(path));
        }

        var segments = path.Split('/');

        if (segments.Length > MaxPathDepth)
        {
            throw new ArgumentException(
                "The workspace path exceeds its maximum depth.",
                nameof(path));
        }

        foreach (var segment in segments)
        {
            ValidateName(segment);
        }

        return path;
    }

    public static int GetUtf8ByteCount(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        try
        {
            return StrictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException(
                "The text contains invalid Unicode characters.",
                nameof(value),
                exception);
        }
    }

    private static HashSet<string> CreateReservedNames()
    {
        var names = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            "CON",
            "PRN",
            "AUX",
            "NUL",
            "CONIN$",
            "CONOUT$"
        };

        foreach (var digit in "123456789\u00B9\u00B2\u00B3")
        {
            names.Add($"COM{digit}");
            names.Add($"LPT{digit}");
        }

        return names;
    }
}