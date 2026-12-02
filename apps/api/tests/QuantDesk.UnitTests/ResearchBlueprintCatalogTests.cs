
using QuantDesk.Modules.StrategyRegistry.Application.Blueprints;
using QuantDesk.Modules.StrategyRegistry.Application.Contracts;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;

namespace QuantDesk.UnitTests;

public sealed class ResearchBlueprintCatalogTests
{
    private readonly ResearchBlueprintCatalog _catalog =
        new();

    [Fact]
    public void CatalogContainsExactlyFiveActiveBlueprints()
    {
        var definitions = _catalog.ListActive();

        Assert.Equal(
            5,
            definitions.Count);

        Assert.Equal(
            new[]
            {
                "blank",
                "exploratory",
                "modular",
                "experiment",
                "pipeline"
            },
            definitions
                .Select(definition => definition.Identifier)
                .ToArray());

        Assert.All(
            definitions,
            definition =>
            {
                Assert.Equal(
                    "1.0",
                    definition.Version);

                Assert.True(
                    ResearchBlueprintRules.IsSelectable(
                        definition.Selection.Template));

                Assert.False(
                    string.IsNullOrWhiteSpace(
                        definition.DisplayName));

                Assert.False(
                    string.IsNullOrWhiteSpace(
                        definition.Description));

                Assert.NotEmpty(
                    definition.RecommendedApplications);

                Assert.NotEmpty(
                    definition.Methodology);
            });
    }

    [Theory]
    [InlineData(
        "blank",
        ResearchBlueprintComplexity.Unrestricted)]

    [InlineData(
        "exploratory",
        ResearchBlueprintComplexity.Lightweight)]

    [InlineData(
        "modular",
        ResearchBlueprintComplexity.Intermediate)]

    [InlineData(
        "experiment",
        ResearchBlueprintComplexity.Advanced)]

    [InlineData(
        "pipeline",
        ResearchBlueprintComplexity.Advanced)]
    public void BlueprintCanBeResolvedByExactVersion(
        string identifier,
        ResearchBlueprintComplexity complexity)
    {
        var definition =
            _catalog.Find(
                identifier,
                "1.0");

        Assert.NotNull(definition);

        Assert.Equal(
            identifier,
            definition!.Identifier);

        Assert.Equal(
            "1.0",
            definition.Version);

        Assert.Equal(
            complexity,
            definition.Complexity);
    }

    [Theory]
    [InlineData("momentum", "1.0")]
    [InlineData("options", "1.0")]
    [InlineData("unknown", "1.0")]
    [InlineData("MODULAR", "1.0")]
    [InlineData("modular ", "1.0")]
    [InlineData("modular", "2.0")]
    [InlineData("modular", "1")]
    [InlineData("modular", null)]
    [InlineData(null, "1.0")]
    [InlineData("", "1.0")]
    public void UnsupportedSelectionsAreNotResolved(
        string? identifier,
        string? version)
    {
        Assert.Null(
            _catalog.Find(
                identifier,
                version));
    }

    [Theory]
    [InlineData(
        "blank",
        "",
        null)]

    [InlineData(
        "exploratory",
        "README.md|research/|research/explore.py|"
        + "research/hypothesis.py|utils/|requirements.txt",
        "research/explore.py")]

    [InlineData(
        "modular",
        "README.md|main.py|config/|src/|src/__init__.py|"
        + "src/data/|src/models/|src/signals/|"
        + "src/portfolio/|src/risk/|src/evaluation/|"
        + "tests/|requirements.txt",
        "main.py")]

    [InlineData(
        "experiment",
        "README.md|experiments/|experiments/experiment_001.py|"
        + "configs/|src/|src/models/|src/metrics/|"
        + "src/validation/|tests/|requirements.txt",
        "experiments/experiment_001.py")]

    [InlineData(
        "pipeline",
        "README.md|pipeline.py|stages/|stages/prepare.py|"
        + "stages/features.py|stages/fit.py|"
        + "stages/evaluate.py|configs/|tests/|requirements.txt",
        "pipeline.py")]
    public void BlueprintStructureMatchesSpecification(
        string identifier,
        string expectedPaths,
        string? expectedEntryPoint)
    {
        var definition =
            _catalog.Find(
                identifier,
                "1.0");

        Assert.NotNull(definition);

        var expected =
            expectedPaths.Split(
                '|',
                StringSplitOptions.RemoveEmptyEntries);

        var actual =
            definition!.Nodes
                .Select(node =>
                    node.Kind == WorkspaceNodeKind.Folder
                        ? node.Path + "/"
                        : node.Path)
                .ToArray();

        Assert.Equal(
            expected,
            actual);

        Assert.Equal(
            expectedEntryPoint,
            definition.SuggestedEntryPoint);
    }

    [Theory]
    [InlineData("blank")]
    [InlineData("exploratory")]
    [InlineData("modular")]
    [InlineData("experiment")]
    [InlineData("pipeline")]
    public void BlueprintStructureSatisfiesWorkspaceDomainRules(
        string identifier)
    {
        var definition =
            _catalog.Find(
                identifier,
                "1.0");

        Assert.NotNull(definition);

        var nodes = new List<WorkspaceNode>();

        var idsByPath =
            new Dictionary<string, string>(
                StringComparer.Ordinal);

        foreach (var item in definition!.Nodes)
        {
            Assert.False(
                string.IsNullOrWhiteSpace(
                    item.Description));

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

                Assert.True(
                    idsByPath.TryGetValue(
                        parentPath,
                        out parentId),
                    $"Missing parent folder: {parentPath}");
            }

            var id =
                $"node-{nodes.Count}";

            var node = item.Kind switch
            {
                WorkspaceNodeKind.File =>
                    WorkspaceNode.CreateFile(
                        id,
                        parentId,
                        name,
                        string.Empty),

                WorkspaceNodeKind.Folder =>
                    WorkspaceNode.CreateFolder(
                        id,
                        parentId,
                        name),

                _ => throw new InvalidOperationException(
                    "Unknown blueprint node kind.")
            };

            Assert.True(
                idsByPath.TryAdd(
                    item.Path,
                    id));

            nodes.Add(node);
        }

        // Exercise the real workspace domain
        // rather than implementing separate rules.

        var workspace =
            WorkspaceSnapshot.Create(nodes);

        Assert.Equal(
            definition.Nodes.Count,
            workspace.Nodes.Count);

        foreach (var item in definition.Nodes)
        {
            var id =
                idsByPath[item.Path];

            Assert.Equal(
                item.Path,
                workspace.GetPath(id));
        }

        if (definition.SuggestedEntryPoint is not null)
        {
            var entryPointId =
                idsByPath[definition.SuggestedEntryPoint];

            var entryPoint =
                workspace.GetNode(entryPointId);

            Assert.True(entryPoint.IsFile);

            Assert.True(entryPoint.IsPythonFile);
        }
        else
        {
            Assert.Equal(
                "blank",
                definition.Identifier);
        }

        if (identifier != "blank")
        {
            Assert.Contains(
                "README.md",
                idsByPath.Keys);

            Assert.Contains(
                "requirements.txt",
                idsByPath.Keys);
        }
    }

    [Fact]
    public void CatalogCollectionsCannotBeModified()
    {
        var definitions =
            _catalog.ListActive();

        var modular =
            _catalog.Find(
                "modular",
                "1.0");

        Assert.NotNull(modular);

        Assert.Throws<NotSupportedException>(
            () =>
                ((IList<ResearchBlueprintDefinition>)
                    definitions).Clear());

        Assert.Throws<NotSupportedException>(
            () =>
                ((IList<ResearchBlueprintNodeDefinition>)
                    modular!.Nodes).Clear());

        Assert.Throws<NotSupportedException>(
            () =>
                ((IList<string>)
                    modular!.Methodology).Clear());

        Assert.Throws<NotSupportedException>(
            () =>
                ((IList<string>)
                    modular!.RecommendedApplications).Clear());

        Assert.Equal(
            5,
            _catalog.ListActive().Count);

        Assert.Equal(
            13,
            modular!.Nodes.Count);
    }

    [Fact]
    public void CatalogDefinitionsAreSharedAndStable()
    {
        var anotherCatalog =
            new ResearchBlueprintCatalog();

        Assert.Same(
            _catalog.ListActive(),
            anotherCatalog.ListActive());

        Assert.Same(
            _catalog.Find("modular", "1.0"),
            anotherCatalog.Find("modular", "1.0"));
    }
}
