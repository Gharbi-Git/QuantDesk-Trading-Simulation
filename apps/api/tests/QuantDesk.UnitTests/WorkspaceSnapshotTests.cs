using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class WorkspaceSnapshotTests
{
    private static WorkspaceNode File(
        string id,
        string? parentId = null,
        string name = "main.py",
        string content = "")
    {
        return WorkspaceNode.CreateFile(
            id,
            parentId,
            name,
            content);
    }

    private static WorkspaceNode Folder(
        string id,
        string? parentId = null,
        string name = "models")
    {
        return WorkspaceNode.CreateFolder(
            id,
            parentId,
            name);
    }

    [Fact]
    public void EmptyWorkspaceIsSupported()
    {
        var snapshot = WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());

        Assert.Empty(snapshot.Nodes);
        Assert.Equal(0, snapshot.NodeCount);
        Assert.Equal(0, snapshot.FileCount);
        Assert.Equal(0, snapshot.FolderCount);
        Assert.Equal(0L, snapshot.TotalContentBytes);
    }

    [Fact]
    public void WorkspacePreservesNodesAndContent()
    {
        var nodes = new[]
        {
            Folder("models"),

            File(
                "pricing",
                "models",
                "pricing.py",
                "print(1)"),

            File(
                "main",
                null,
                "main.py",
                "print(2)")
        };

        var snapshot =
            WorkspaceSnapshot.Create(nodes);

        Assert.Equal(3, snapshot.NodeCount);
        Assert.Equal(2, snapshot.FileCount);
        Assert.Equal(1, snapshot.FolderCount);

        Assert.Equal(
            "print(1)",
            snapshot.GetNode("pricing").Content);

        Assert.Equal(
            "models/pricing.py",
            snapshot.GetPath("pricing"));
    }

    [Fact]
    public void RootFilePathIsResolved()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[] { File("main") });

        Assert.Equal(
            "main.py",
            snapshot.GetPath("main"));
    }

    [Fact]
    public void NestedPathsAreResolved()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                Folder("src", null, "src"),

                Folder(
                    "models",
                    "src",
                    "models"),

                File(
                    "pricing",
                    "models",
                    "pricing.py")
            });

        Assert.Equal(
            "src/models/pricing.py",
            snapshot.GetPath("pricing"));

        Assert.Equal(
            "src/models",
            snapshot.GetPath("models"));
    }

    [Fact]
    public void InputNodeOrderDoesNotAffectPathResolution()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                File(
                    "main",
                    "models",
                    "main.py"),

                Folder(
                    "models",
                    null,
                    "models")
            });

        Assert.Equal(
            "models/main.py",
            snapshot.GetPath("main"));
    }

    [Fact]
    public void EmptyFoldersArePreserved()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                Folder("empty", null, "empty")
            });

        Assert.Equal(1, snapshot.FolderCount);
        Assert.Equal(0, snapshot.FileCount);

        Assert.True(
            snapshot.GetNode("empty").IsFolder);
    }

    [Fact]
    public void DuplicateIdentifiersAreRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new[]
                {
                    File("duplicate"),
                    Folder("duplicate")
                }));
    }

    [Fact]
    public void NodeIdentifiersAreCaseSensitive()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                File("main", null, "first.py"),
                File("MAIN", null, "second.py")
            });

        Assert.Equal(2, snapshot.NodeCount);

        Assert.Equal(
            "first.py",
            snapshot.GetPath("main"));

        Assert.Equal(
            "second.py",
            snapshot.GetPath("MAIN"));
    }

    [Fact]
    public void MissingParentIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new[]
                {
                    File("main", "missing")
                }));
    }

    [Fact]
    public void ParentMustBeFolder()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new[]
                {
                    File("parent"),

                    File(
                        "child",
                        "parent",
                        "child.py")
                }));
    }

    [Fact]
    public void TwoNodeCycleIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new[]
                {
                    Folder("a", "b", "a"),
                    Folder("b", "a", "b")
                }));
    }

    [Fact]
    public void ThreeNodeCycleIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new[]
                {
                    Folder("a", "b", "a"),
                    Folder("b", "c", "b"),
                    Folder("c", "a", "c")
                }));
    }

    [Theory]
    [InlineData("main.py", "main.py")]
    [InlineData("Main.py", "main.py")]
    [InlineData("Stra\u00DFe.py", "STRASSE.py")]
    [InlineData("\u03A3.py", "\u03C2.py")]
    [InlineData("\uFB01le.py", "file.py")]
    [InlineData("\u017F.py", "s.py")]
    public void SiblingNameCollisionsAreRejected(
        string first,
        string second)
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new[]
                {
                    File("a", null, first),
                    File("b", null, second)
                }));
    }

    [Fact]
    public void FileAndFolderCannotShareSiblingName()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new[]
                {
                    Folder(
                        "folder",
                        null,
                        "models"),

                    File(
                        "file",
                        null,
                        "MODELS")
                }));
    }

    [Fact]
    public void NestedSiblingCollisionsAreRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new[]
                {
                    Folder("models"),

                    File(
                        "a",
                        "models",
                        "pricing.py"),

                    File(
                        "b",
                        "models",
                        "PRICING.py")
                }));
    }

    [Fact]
    public void SameFilenameInDifferentFoldersIsAllowed()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                Folder("a", null, "a"),
                Folder("b", null, "b"),

                File("file-a", "a"),
                File("file-b", "b")
            });

        Assert.Equal(
            "a/main.py",
            snapshot.GetPath("file-a"));

        Assert.Equal(
            "b/main.py",
            snapshot.GetPath("file-b"));
    }

    [Fact]
    public void PythonEntryPointResolvesStableFileId()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                Folder("models"),

                File(
                    "pricing",
                    "models",
                    "pricing.PY")
            });

        Assert.Equal(
            "models/pricing.PY",
            snapshot.ResolvePythonEntryPoint(
                "pricing"));
    }

    [Fact]
    public void NonPythonEntryPointIsRejected()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                File(
                    "readme",
                    null,
                    "README.md")
            });

        Assert.Throws<InvalidOperationException>(() =>
            snapshot.ResolvePythonEntryPoint(
                "readme"));
    }

    [Fact]
    public void FolderCannotBePythonEntryPoint()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                Folder(
                    "folder",
                    null,
                    "models.py")
            });

        Assert.Throws<InvalidOperationException>(() =>
            snapshot.ResolvePythonEntryPoint(
                "folder"));
    }

    [Fact]
    public void MissingEntryPointIsRejected()
    {
        var snapshot = WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());

        Assert.Throws<KeyNotFoundException>(() =>
            snapshot.ResolvePythonEntryPoint(
                "missing"));
    }

    [Fact]
    public void MissingNodePathIsRejected()
    {
        var snapshot = WorkspaceSnapshot.Create(
            Array.Empty<WorkspaceNode>());

        Assert.Throws<KeyNotFoundException>(() =>
            snapshot.GetPath("missing"));
    }

    [Fact]
    public void NodeExistenceCanBeChecked()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[] { File("main") });

        Assert.True(
            snapshot.ContainsNode("main"));

        Assert.False(
            snapshot.ContainsNode("missing"));
    }

    [Fact]
    public void SnapshotIsIndependentOfInputCollection()
    {
        var input = new List<WorkspaceNode>
        {
            File("main")
        };

        var snapshot =
            WorkspaceSnapshot.Create(input);

        input.Clear();

        Assert.Equal(1, snapshot.NodeCount);

        Assert.True(
            snapshot.ContainsNode("main"));
    }

    [Fact]
    public void SnapshotCollectionCannotBeModified()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[] { File("main") });

        var collection =
            Assert.IsAssignableFrom<IList<WorkspaceNode>>(
                snapshot.Nodes);

        Assert.Throws<NotSupportedException>(() =>
            collection.Add(File("another")));
    }

    [Fact]
    public void RenamingFileDoesNotChangeOriginalSnapshot()
    {
        var original = File("main");

        var first = WorkspaceSnapshot.Create(
            new[] { original });

        var second = WorkspaceSnapshot.Create(
            new[]
            {
                original.Rename("pricing.py")
            });

        Assert.Equal(
            "main.py",
            first.ResolvePythonEntryPoint("main"));

        Assert.Equal(
            "pricing.py",
            second.ResolvePythonEntryPoint("main"));
    }

    [Fact]
    public void MovingFilePreservesEntryPointIdentity()
    {
        var original = File("pricing");

        var first = WorkspaceSnapshot.Create(
            new[] { original });

        var second = WorkspaceSnapshot.Create(
            new[]
            {
                Folder("models"),
                original.MoveTo("models")
            });

        Assert.Equal(
            "main.py",
            first.ResolvePythonEntryPoint(
                "pricing"));

        Assert.Equal(
            "models/main.py",
            second.ResolvePythonEntryPoint(
                "pricing"));
    }

    [Fact]
    public void TotalContentSizeUsesUtf8Bytes()
    {
        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                File(
                    "a",
                    null,
                    "a.py",
                    "\u00E9"),

                File(
                    "b",
                    null,
                    "b.py",
                    "\U0001F600")
            });

        Assert.Equal(
            6L,
            snapshot.TotalContentBytes);
    }

    [Fact]
    public void MaximumNodeCountIsAccepted()
    {
        var nodes = Enumerable.Range(
                0,
                WorkspaceLimits.MaxNodes)
            .Select(index =>
                Folder(
                    $"folder-{index}",
                    null,
                    $"folder-{index}"));

        var snapshot =
            WorkspaceSnapshot.Create(nodes);

        Assert.Equal(
            WorkspaceLimits.MaxNodes,
            snapshot.NodeCount);
    }

    [Fact]
    public void ExcessiveNodeCountIsRejected()
    {
        var nodes = Enumerable.Range(
                0,
                WorkspaceLimits.MaxNodes + 1)
            .Select(index =>
                Folder(
                    $"folder-{index}",
                    null,
                    $"folder-{index}"));

        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(nodes));
    }

    [Fact]
    public void MaximumFileSizeIsAccepted()
    {
        var content = new string(
            'a',
            WorkspaceLimits.MaxFileBytes);

        var snapshot = WorkspaceSnapshot.Create(
            new[]
            {
                File(
                    "main",
                    null,
                    "main.py",
                    content)
            });

        Assert.Equal(
            (long)WorkspaceLimits.MaxFileBytes,
            snapshot.TotalContentBytes);
    }

    [Fact]
    public void OversizedFileIsRejected()
    {
        var content = new string(
            'a',
            WorkspaceLimits.MaxFileBytes + 1);

        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new[]
                {
                    File(
                        "main",
                        null,
                        "main.py",
                        content)
                }));
    }

    [Fact]
    public void AggregateSourceLimitIsEnforced()
    {
        var content = new string(
            'a',
            WorkspaceLimits.MaxFileBytes);

        var nodes = Enumerable.Range(0, 17)
            .Select(index =>
                File(
                    $"file-{index}",
                    null,
                    $"file-{index}.py",
                    content));

        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(nodes));
    }

    [Fact]
    public void MaximumHierarchyDepthIsAccepted()
    {
        var nodes = CreateFolderChain(16);

        var snapshot =
            WorkspaceSnapshot.Create(nodes);

        Assert.Equal(
            16,
            snapshot.GetPath("node-15")
                .Split('/').Length);
    }

    [Fact]
    public void ExcessiveHierarchyDepthIsRejected()
    {
        var nodes = CreateFolderChain(17);

        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(nodes));
    }

    [Fact]
    public void ExcessiveCompletePathLengthIsRejected()
    {
        var name = new string('a', 110);

        var nodes = Enumerable.Range(0, 5)
            .Select(index =>
                Folder(
                    $"node-{index}",

                    index == 0
                        ? null
                        : $"node-{index - 1}",

                    name));

        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(nodes));
    }

    [Fact]
    public void NullNodeIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceSnapshot.Create(
                new WorkspaceNode[] { null! }));
    }

    private static IEnumerable<WorkspaceNode>
        CreateFolderChain(int count)
    {
        return Enumerable.Range(0, count)
            .Select(index =>
                Folder(
                    $"node-{index}",

                    index == 0
                        ? null
                        : $"node-{index - 1}",

                    $"folder-{index}"));
    }
}