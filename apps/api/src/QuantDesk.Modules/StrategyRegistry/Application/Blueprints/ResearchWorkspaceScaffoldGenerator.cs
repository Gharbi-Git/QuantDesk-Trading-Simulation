
using System.Security.Cryptography;
using System.Text;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.Modules.StrategyRegistry.Application.Blueprints;

public sealed class ResearchWorkspaceScaffoldGenerator
    : IResearchWorkspaceScaffoldGenerator
{
    private readonly IResearchBlueprintCatalog _catalog;

    public ResearchWorkspaceScaffoldGenerator(
        IResearchBlueprintCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        _catalog = catalog;
    }

    public WorkspaceSnapshot Generate(
        ResearchBlueprintSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);

        var definition = _catalog.Find(
            selection.Identifier,
            selection.Version);

        if (definition is null)
        {
            throw new InvalidOperationException(
                "The selected research blueprint is unavailable.");
        }

        if (definition.Selection != selection)
        {
            throw new InvalidOperationException(
                "The blueprint catalog returned an inconsistent selection.");
        }

        var nodes = new List<WorkspaceNode>();

        var idsByPath =
            new Dictionary<string, string>(
                StringComparer.Ordinal);

        foreach (var item in definition.Nodes)
        {
            var separator =
                item.Path.LastIndexOf('/');

            var name = separator < 0
                ? item.Path
                : item.Path[(separator + 1)..];

            string? parentId = null;

            if (separator >= 0)
            {
                var parentPath =
                    item.Path[..separator];

                if (!idsByPath.TryGetValue(
                        parentPath,
                        out parentId))
                {
                    throw new InvalidOperationException(
                        $"Missing blueprint parent: {parentPath}");
                }
            }

            var id = CreateStableNodeId(
                selection,
                item.Path);

            var node = item.Kind switch
            {
                WorkspaceNodeKind.Folder =>
                    WorkspaceNode.CreateFolder(
                        id,
                        parentId,
                        name),

                WorkspaceNodeKind.File =>
                    WorkspaceNode.CreateFile(
                        id,
                        parentId,
                        name,
                        GenerateFileContent(
                            definition,
                            item)),

                _ => throw new InvalidOperationException(
                    "Unsupported blueprint node kind.")
            };

            if (!idsByPath.TryAdd(
                    item.Path,
                    id))
            {
                throw new InvalidOperationException(
                    "Duplicate blueprint node path.");
            }

            nodes.Add(node);
        }

        var workspace =
            WorkspaceSnapshot.Create(nodes);

        // The catalog preview and generated
        // workspace must describe the same paths.

        foreach (var item in definition.Nodes)
        {
            var id =
                idsByPath[item.Path];

            if (!string.Equals(
                    workspace.GetPath(id),
                    item.Path,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Generated workspace path differs from the blueprint.");
            }
        }

        ValidateSuggestedEntryPoint(
            definition,
            workspace,
            idsByPath);

        return workspace;
    }

    private static string CreateStableNodeId(
        ResearchBlueprintSelection selection,
        string path)
    {
        // Stable, workspace-local identity.
        //
        // NUL separators prevent ambiguity
        // between individual hash components.
        //
        // Do not use GetHashCode because its
        // output is not stable across processes.

        var input =
            "QD-BLUEPRINT-NODE/1\0" +
            selection.Identifier + "\0" +
            selection.Version + "\0" +
            path;

        var bytes =
            Encoding.UTF8.GetBytes(input);

        var digest =
            SHA256.HashData(bytes);

        return "bp-" +
            Convert.ToHexString(digest)
                .ToLowerInvariant();
    }

    private static string GenerateFileContent(
        ResearchBlueprintDefinition definition,
        ResearchBlueprintNodeDefinition item)
    {
        if (string.Equals(
                item.Path,
                "README.md",
                StringComparison.Ordinal))
        {
            return GenerateReadme(definition);
        }

        if (string.Equals(
                item.Path,
                "requirements.txt",
                StringComparison.Ordinal))
        {
            return
                "# Declare your research dependencies here.\n" +
                "# No third-party dependencies are required by this blueprint.\n" +
                "# Runtime dependencies are controlled by QuantDesk environment profiles.\n";
        }

        if (item.Path.EndsWith(
                ".py",
                StringComparison.Ordinal))
        {
            return GeneratePythonSource(
                definition,
                item);
        }

        // Fail explicitly if a future catalog
        // introduces an unsupported file type.

        throw new InvalidOperationException(
            $"Unsupported blueprint file: {item.Path}");
    }

    private static string GeneratePythonSource(
        ResearchBlueprintDefinition definition,
        ResearchBlueprintNodeDefinition item)
    {
        var documentation =
            new StringBuilder();

        documentation.Append(
            item.Description);

        documentation.Append("\n\n");

        documentation.Append(
            "Research blueprint: ");

        documentation.Append(
            definition.DisplayName);

        documentation.Append("\n");

        documentation.Append(
            "Implement your own mathematical and research logic here.");

        documentation.Append("\n");

        if (string.Equals(
                item.Path,
                definition.SuggestedEntryPoint,
                StringComparison.Ordinal))
        {
            documentation.Append(
                "\nSuggested research entry point.\n");

            documentation.Append(
                "This scaffold does not perform financial calculations.\n");
        }

        var escaped =
            documentation.ToString()
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r\n", "\n")
                .Replace("\r", "\n");

        // A module docstring is valid Python.
        // No imports, strategies or financial
        // assumptions are generated.

        return "\"\"\"\n" +
               escaped +
               "\"\"\"\n";
    }

    private static string GenerateReadme(
        ResearchBlueprintDefinition definition)
    {
        var text =
            new StringBuilder();

        // Explicit LF endings ensure deterministic
        // source content across Windows and Linux.

        text.Append("# ");
        text.Append(definition.DisplayName);
        text.Append("\n\n");

        text.Append(definition.Description);
        text.Append("\n\n");

        text.Append("Blueprint: `");
        text.Append(definition.Identifier);
        text.Append("`\n\n");

        text.Append("Blueprint version: `");
        text.Append(definition.Version);
        text.Append("`\n\n");

        text.Append(
            "This blueprint is an editable starting point. ");

        text.Append(
            "You may freely change the workspace structure.\n\n");

        text.Append(
            "## Recommended research applications\n\n");

        foreach (var application in
                 definition.RecommendedApplications)
        {
            text.Append("- ");
            text.Append(application);
            text.Append("\n");
        }

        text.Append("\n## Suggested methodology\n\n");

        for (var index = 0;
             index < definition.Methodology.Count;
             index++)
        {
            text.Append(
                (index + 1).ToString(
                    System.Globalization.CultureInfo.InvariantCulture));

            text.Append(". ");

            text.Append(
                definition.Methodology[index]);

            text.Append("\n");
        }

        text.Append("\n## Workspace responsibilities\n\n");

        foreach (var node in definition.Nodes)
        {
            text.Append("- `");
            text.Append(node.Path);

            if (node.Kind ==
                WorkspaceNodeKind.Folder)
            {
                text.Append("/");
            }

            text.Append("`: ");
            text.Append(node.Description);
            text.Append("\n");
        }

        text.Append("\n## Suggested entry point\n\n");

        if (definition.SuggestedEntryPoint is not null)
        {
            text.Append("`");

            text.Append(
                definition.SuggestedEntryPoint);

            text.Append("`\n\n");
        }
        else
        {
            text.Append(
                "No entry point is predefined.\n\n");
        }

        text.Append(
            "Generated Python files contain documentation only. ");

        text.Append(
            "Implement your research before interpreting execution results.\n\n");

        text.Append("## Research objective\n\n");
        text.Append("Describe the financial or mathematical question.\n\n");

        text.Append("## Hypothesis\n\n");
        text.Append("State a measurable and testable hypothesis.\n\n");

        text.Append("## Data requirements\n\n");
        text.Append("Specify instruments, frequency, date range and dataset versions.\n\n");

        text.Append("## Mathematical methodology\n\n");
        text.Append("Document mathematical assumptions, models and numerical methods.\n\n");

        text.Append("## Validation methodology\n\n");
        text.Append("Define correctness tests, metrics and appropriate out-of-sample checks.\n\n");

        text.Append("## Risk and limitations\n\n");
        text.Append("Identify uncertainty, research biases and relevant financial risks.\n\n");

        text.Append("## Reproducibility\n\n");
        text.Append("Record parameters, dataset versions, environment profiles and random seeds.\n\n");

        text.Append("## Platform integration\n\n");
        text.Append("- Market datasets are managed separately from source archives.\n");
        text.Append("- Dependencies are controlled by QuantDesk environment profiles.\n");
        text.Append("- Execution outputs belong to execution artifacts.\n");
        text.Append("- Blueprint selection does not determine execution mode.\n\n");

        text.Append("## Conclusions\n\n");
        text.Append("Document findings, interpretation and future research directions.\n");

        return text.ToString();
    }

    private static void ValidateSuggestedEntryPoint(
        ResearchBlueprintDefinition definition,
        WorkspaceSnapshot workspace,
        IReadOnlyDictionary<string, string> idsByPath)
    {
        if (definition.SuggestedEntryPoint is null)
        {
            return;
        }

        if (!idsByPath.TryGetValue(
                definition.SuggestedEntryPoint,
                out var id))
        {
            throw new InvalidOperationException(
                "The suggested blueprint entry point is missing.");
        }

        var node =
            workspace.GetNode(id);

        if (!node.IsPythonFile)
        {
            throw new InvalidOperationException(
                "The suggested blueprint entry point is not a Python file.");
        }
    }
}
