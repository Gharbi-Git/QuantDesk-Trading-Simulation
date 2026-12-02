using System.Globalization;
using System.Text;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class UnicodeCaseFolding
{
    public const string UnicodeVersion = "16.0.0";

    private const string ResourceName =
        "QuantDesk.Unicode.CaseFolding-16.0.0.txt";

    private static readonly Lazy<IReadOnlyDictionary<int, string>>
        Mappings = new(LoadMappings);

    public static string Fold(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        WorkspacePathRules.GetUtf8ByteCount(value);

        var mappings = Mappings.Value;

        var result = new StringBuilder(value.Length);

        foreach (var rune in value.EnumerateRunes())
        {
            if (mappings.TryGetValue(
                    rune.Value,
                    out var replacement))
            {
                result.Append(replacement);
            }
            else
            {
                result.Append(rune.ToString());
            }
        }

        return result.ToString();
    }

    private static IReadOnlyDictionary<int, string>
        LoadMappings()
    {
        var assembly = typeof(UnicodeCaseFolding).Assembly;

        using var stream =
            assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                "The pinned Unicode case-folding table is missing.");

        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(false, true));

        var header = reader.ReadLine();

        if (header != $"# CaseFolding-{UnicodeVersion}.txt")
        {
            throw new InvalidOperationException(
                "Unexpected Unicode case-folding version.");
        }

        var mappings = new Dictionary<int, string>();

        var reachedEnd = false;

        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Trim() == "# EOF")
            {
                reachedEnd = true;
                continue;
            }

            var commentIndex = line.IndexOf('#');

            var data = commentIndex >= 0
                ? line[..commentIndex].Trim()
                : line.Trim();

            if (data.Length == 0)
            {
                continue;
            }

            var fields = data.Split(
                ';',
                StringSplitOptions.TrimEntries);

            if (fields.Length < 3)
            {
                throw new InvalidOperationException(
                    "Invalid Unicode case-folding entry.");
            }

            var status = fields[1];

            // Full default case folding uses C and F.
            // S is simple folding; T is Turkic-specific.
            if (status is "S" or "T")
            {
                continue;
            }

            if (status is not ("C" or "F"))
            {
                throw new InvalidOperationException(
                    "Unknown Unicode case-folding status.");
            }

            var source = int.Parse(
                fields[0],
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture);

            if (!Rune.IsValid(source))
            {
                throw new InvalidOperationException(
                    "Invalid Unicode source code point.");
            }

            var replacement = new StringBuilder();

            foreach (var token in fields[2].Split(
                         ' ',
                         StringSplitOptions.RemoveEmptyEntries))
            {
                var codePoint = int.Parse(
                    token,
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture);

                replacement.Append(
                    new Rune(codePoint).ToString());
            }

            if (replacement.Length == 0 ||
                !mappings.TryAdd(
                    source,
                    replacement.ToString()))
            {
                throw new InvalidOperationException(
                    "Invalid or duplicate case-folding mapping.");
            }
        }

        if (!reachedEnd || mappings.Count < 1000)
        {
            throw new InvalidOperationException(
                "The Unicode case-folding table is incomplete.");
        }

        return mappings;
    }
}