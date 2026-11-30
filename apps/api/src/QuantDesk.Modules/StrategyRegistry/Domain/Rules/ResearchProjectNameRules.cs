using System.Text;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class ResearchProjectNameRules
{
    public const int MaxLength = 80;

    private const string ForbiddenCharacters =
        "<>:\"/\\|?*";

    public static string Validate(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            throw new ArgumentException(
                "A project name is required.",
                nameof(rawName));
        }

        var name = rawName.Trim()
            .Normalize(NormalizationForm.FormC);

        if (name.Length is < 1 or > MaxLength)
        {
            throw new ArgumentException(
                $"Project names must contain 1 to {MaxLength} characters.",
                nameof(rawName));
        }

        foreach (var character in name)
        {
            if (character <= '\u001F' ||
                ForbiddenCharacters.Contains(character))
            {
                throw new ArgumentException(
                    "The project name contains invalid characters.",
                    nameof(rawName));
            }
        }

        return name;
    }

    public static string Normalize(string? rawName)
    {
        return Validate(rawName)
            .ToLowerInvariant()
            .Normalize(NormalizationForm.FormC);
    }
}