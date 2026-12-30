
using System.Text.Json;
using QuantDesk.Modules.StrategyRegistry.Application.Abstractions;
using QuantDesk.Modules.StrategyRegistry.Application.Blueprints;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

namespace QuantDesk.UnitTests;

public sealed class ResearchWorkspaceScaffoldGeneratorTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly ResearchBlueprintCatalog _catalog =
        new();

    private ResearchWorkspaceScaffoldGenerator
        CreateGenerator()
    {
        return new ResearchWorkspaceScaffoldGenerator(
            _catalog);
    }

    private static ResearchBlueprintSelection
        Select(string identifier)
    {
        return ResearchBlueprintSelection.Create(
            identifier,
            "1.0");
    }

    private static void AssertSameWorkspace(
        WorkspaceSnapshot expected,
        WorkspaceSnapshot actual)
    {
        Assert.Equal(
            expected.Nodes.Count,
            actual.Nodes.Count);

        foreach (var node in expected.Nodes)
        {
            var restored =
                actual.GetNode(node.Id);

            Assert.Equal(
                node.ParentId,
                restored.ParentId);

            Assert.Equal(
                node.Name,
                restored.Name);

            Assert.Equal(
                node.Kind,
                restored.Kind);

            Assert.Equal(
                node.Content,
                restored.Content);

            Assert.Equal(
                expected.GetPath(node.Id),
                actual.GetPath(node.Id));
        }
    }

    private static WorkspaceNode GetNodeByPath(
        WorkspaceSnapshot workspace,
        string path)
    {
        return Assert.Single(
            workspace.Nodes,
            node =>
                string.Equals(
                    workspace.GetPath(node.Id),
                    path,
                    StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("blank", 0, 0)]
    [InlineData("exploratory", 4, 2)]
    [InlineData("modular", 4, 9)]
    [InlineData("experiment", 3, 7)]
    [InlineData("pipeline", 7, 3)]
    public void GeneratorMatchesCatalogStructure(
        string identifier,
        int fileCount,
        int folderCount)
    {
        var selection =
            Select(identifier);

        var definition =
            _catalog.Find(
                identifier,
                "1.0");

        Assert.NotNull(definition);

        var workspace =
            CreateGenerator().Generate(selection);

        Assert.Equal(
            fileCount + folderCount,
            workspace.Nodes.Count);

        Assert.Equal(
            fileCount,
            workspace.Nodes.Count(node => node.IsFile));

        Assert.Equal(
            folderCount,
            workspace.Nodes.Count(node => node.IsFolder));

        foreach (var item in definition!.Nodes)
        {
            var node = GetNodeByPath(
                workspace,
                item.Path);

            Assert.Equal(
                item.Kind,
                node.Kind);

            Assert.StartsWith(
                "bp-",
                node.Id);

            Assert.Equal(
                67,
                node.Id.Length);

            var separator =
                item.Path.LastIndexOf('/');

            if (separator < 0)
            {
                Assert.Null(node.ParentId);
            }
            else
            {
                var parent = GetNodeByPath(
                    workspace,
                    item.Path[..separator]);

                Assert.True(parent.IsFolder);

                Assert.Equal(
                    parent.Id,
                    node.ParentId);
            }
        }

        if (definition.SuggestedEntryPoint is not null)
        {
            var entry = GetNodeByPath(
                workspace,
                definition.SuggestedEntryPoint);

            Assert.True(entry.IsPythonFile);
        }
        else
        {
            Assert.Empty(workspace.Nodes);
        }
    }

    [Theory]
    [InlineData("blank")]
    [InlineData("exploratory")]
    [InlineData("modular")]
    [InlineData("experiment")]
    [InlineData("pipeline")]
    public void GenerationIsDeterministic(
        string identifier)
    {
        var first =
            CreateGenerator().Generate(
                Select(identifier));

        var second =
            new ResearchWorkspaceScaffoldGenerator(
                new ResearchBlueprintCatalog())
                .Generate(Select(identifier));

        Assert.NotSame(
            first,
            second);

        AssertSameWorkspace(
            first,
            second);

        Assert.Equal(
            first.Nodes.Select(node => node.Id),
            second.Nodes.Select(node => node.Id));

        Assert.All(
            first.Nodes.Where(node => node.IsFile),
            node => Assert.DoesNotContain(
                "\r",
                node.Content!));
    }

    [Theory]
    [InlineData("blank")]
    [InlineData("exploratory")]
    [InlineData("modular")]
    [InlineData("experiment")]
    [InlineData("pipeline")]
    public void GeneratedWorkspaceSurvivesArchiveRoundTrip(
        string identifier)
    {
        var workspace =
            CreateGenerator().Generate(
                Select(identifier));

        var archive =
            new ZipSourceArchiveWriter().Create(
                Guid.NewGuid(),
                workspace,
                Now);

        Assert.True(
            archive.VerifyIntegrity());

        Assert.Equal(
            "1.0",
            archive.FormatVersion);

        Assert.Equal(
            workspace.Nodes.Count + 1,
            archive.EntryCount);

        var restored =
            new ZipSourceArchiveReader()
                .Read(archive);

        AssertSameWorkspace(
            workspace,
            restored);
    }

    [Theory]
    [InlineData("exploratory")]
    [InlineData("modular")]
    [InlineData("experiment")]
    [InlineData("pipeline")]
    public void NonblankBlueprintContainsResearchGuidance(
        string identifier)
    {
        var workspace =
            CreateGenerator().Generate(
                Select(identifier));

        var definition =
            _catalog.Find(
                identifier,
                "1.0")!;

        var readme =
            GetNodeByPath(
                workspace,
                "README.md").Content!;

        Assert.Contains(
            definition.DisplayName,
            readme);

        Assert.Contains(
            "Blueprint version: `1.0`",
            readme);

        Assert.Contains(
            "## Research objective",
            readme);

        Assert.Contains(
            "## Hypothesis",
            readme);

        Assert.Contains(
            "## Data requirements",
            readme);

        Assert.Contains(
            "## Mathematical methodology",
            readme);

        Assert.Contains(
            "## Validation methodology",
            readme);

        Assert.Contains(
            "## Reproducibility",
            readme);

        Assert.Contains(
            "## Risk and limitations",
            readme);

        Assert.Contains(
            "## Conclusions",
            readme);

        Assert.Contains(
            definition.SuggestedEntryPoint!,
            readme);

        foreach (var step in definition.Methodology)
        {
            Assert.Contains(
                step,
                readme);
        }

        var requirements =
            GetNodeByPath(
                workspace,
                "requirements.txt").Content!;

        // Every nonempty line is a comment.
        // No third-party dependency is selected.

        foreach (var line in requirements.Split(
                     '\n',
                     StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.StartsWith(
                "#",
                line);
        }
    }

    [Fact]
    public void BlueprintIdentitySeparatesStableNodeIds()
    {
        var exploratory =
            CreateGenerator().Generate(
                Select("exploratory"));

        var modular =
            CreateGenerator().Generate(
                Select("modular"));

        var first = GetNodeByPath(
            exploratory,
            "README.md");

        var second = GetNodeByPath(
            modular,
            "README.md");

        Assert.NotEqual(
            first.Id,
            second.Id);
    }

    [Fact]
    public void GeneratedPythonContainsOnlyDocumentation()
    {
        var sources =
            new Dictionary<string, string>(
                StringComparer.Ordinal);

        foreach (var definition in
                 _catalog.ListActive())
        {
            var workspace =
                CreateGenerator().Generate(
                    definition.Selection);

            foreach (var node in
                     workspace.Nodes.Where(
                         candidate =>
                             candidate.IsPythonFile))
            {
                var content =
                    node.Content!;

                Assert.StartsWith(
                    "\"\"\"\n",
                    content);

                Assert.EndsWith(
                    "\"\"\"\n",
                    content);

                Assert.Contains(
                    "Implement your own mathematical",
                    content);

                sources.Add(
                    definition.Identifier + "/" +
                    workspace.GetPath(node.Id),
                    content);
            }
        }

        Assert.Equal(
            10,
            sources.Count);

        // Optional export for independent
        // Python syntax and AST validation.
        //
        // This is test-only filesystem access.

        var outputPath =
            Environment.GetEnvironmentVariable(
                "QD_BLUEPRINT_FIXTURE_OUTPUT");

        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            File.WriteAllText(
                outputPath,
                JsonSerializer.Serialize(
                    sources,
                    new JsonSerializerOptions
                    {
                        WriteIndented = true
                    }));
        }
    }

    [Fact]
    public void NullBlueprintSelectionIsRejected()
    {
        Assert.Throws<ArgumentNullException>(
            () => CreateGenerator().Generate(null!));
    }

    private sealed class EmptyCatalog
        : IResearchBlueprintCatalog
    {
        public IReadOnlyList<ResearchBlueprintDefinition>
            ListActive()
        {
            return Array.Empty<
                ResearchBlueprintDefinition>();
        }

        public ResearchBlueprintDefinition? Find(
            string? identifier,
            string? version)
        {
            return null;
        }
    }

    [Fact]
    public void MissingCatalogDefinitionIsRejected()
    {
        var generator =
            new ResearchWorkspaceScaffoldGenerator(
                new EmptyCatalog());

        Assert.Throws<InvalidOperationException>(
            () => generator.Generate(
                Select("modular")));
    }
}
