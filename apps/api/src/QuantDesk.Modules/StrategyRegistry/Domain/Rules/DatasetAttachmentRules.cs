using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class DatasetAttachmentRules
{
    public const int MaxAliasLength = 64;

    public const int MaxDatasetsPerExecution = 32;

    public const int MaxAttachmentsPerProject = 32;

    public static string ValidateDatasetId(
        string? datasetId)
    {
        return WorkspacePathRules.ValidateIdentifier(
            datasetId);
    }

    public static string ValidateDatasetVersion(
        string? version)
    {
        var validatedVersion =
            WorkspacePathRules.ValidateIdentifier(version);

        if (string.Equals(
                validatedVersion,
                "latest",
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "An explicit immutable dataset version is required.",
                nameof(version));
        }

        return validatedVersion;
    }

    public static string ValidateAlias(
        string? alias)
    {
        if (string.IsNullOrEmpty(alias) ||
            alias.Length > MaxAliasLength)
        {
            throw new ArgumentException(
                $"Dataset aliases must contain 1 to {MaxAliasLength} characters.",
                nameof(alias));
        }

        if (alias[0] is < 'a' or > 'z')
        {
            throw new ArgumentException(
                "A dataset alias must begin with a lowercase ASCII letter.",
                nameof(alias));
        }

        foreach (var character in alias)
        {
            var allowed =
                character is >= 'a' and <= 'z' ||
                character is >= '0' and <= '9' ||
                character == '_';

            if (!allowed)
            {
                throw new ArgumentException(
                    "Dataset aliases may contain only lowercase ASCII letters, digits and underscores.",
                    nameof(alias));
            }
        }

        return alias;
    }

    public static DatasetFormat ValidateFormat(
        DatasetFormat format)
    {
        if (!Enum.IsDefined(format))
        {
            throw new ArgumentOutOfRangeException(
                nameof(format),
                "Unsupported dataset format.");
        }

        return format;
    }

    public static string GetWireFormat(
        DatasetFormat format)
    {
        return format switch
        {
            DatasetFormat.Csv => "csv",

            DatasetFormat.Parquet => "parquet",

            _ => throw new ArgumentOutOfRangeException(
                nameof(format))
        };
    }

    public static string GetLogicalFileName(
        string alias,
        DatasetFormat format)
    {
        var validatedAlias = ValidateAlias(alias);

        var extension = GetWireFormat(format);

        return $"{validatedAlias}.{extension}";
    }
}