using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class WorkspaceNodeTests
{
    [Fact]
    public void CreateFilePreservesIdentityAndContent()
    {
        var node = WorkspaceNode.CreateFile(
            "main",
            null,
            "main.py",
            "print('QuantDesk')");

        Assert.Equal("main", node.Id);
        Assert.Null(node.ParentId);
        Assert.Equal("main.py", node.Name);
        Assert.Equal(
            WorkspaceNodeKind.File,
            node.Kind);

        Assert.Equal(
            "print('QuantDesk')",
            node.Content);

        Assert.True(node.IsFile);
        Assert.False(node.IsFolder);
        Assert.True(node.IsPythonFile);
    }

    [Fact]
    public void CreateFolderHasNoContent()
    {
        var node = WorkspaceNode.CreateFolder(
            "models",
            null,
            "models");

        Assert.Equal("models", node.Id);
        Assert.True(node.IsFolder);
        Assert.False(node.IsFile);
        Assert.False(node.IsPythonFile);
        Assert.Null(node.Content);
    }

    [Fact]
    public void EmptyFileIsSupported()
    {
        var node = WorkspaceNode.CreateFile(
            "main",
            null,
            "main.py",
            string.Empty);

        Assert.Equal(string.Empty, node.Content);
    }

    [Fact]
    public void FileContentIsNotNormalized()
    {
        var content = "Cafe\u0301\r\n";

        var node = WorkspaceNode.CreateFile(
            "main",
            null,
            "main.py",
            content);

        Assert.Equal(content, node.Content);
    }

    [Fact]
    public void NullFileContentIsRejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            WorkspaceNode.CreateFile(
                "main",
                null,
                "main.py",
                null!));
    }

    [Theory]
    [InlineData("main.py", true)]
    [InlineData("main.PY", true)]
    [InlineData("main.Py", true)]
    [InlineData("main.py.txt", false)]
    [InlineData("README.md", false)]
    [InlineData("requirements.txt", false)]
    public void PythonExtensionIsDetected(
        string name,
        bool expected)
    {
        var node = WorkspaceNode.CreateFile(
            "file-001",
            null,
            name,
            "");

        Assert.Equal(expected, node.IsPythonFile);
    }

    [Fact]
    public void FolderWithPythonSuffixIsNotPythonFile()
    {
        var node = WorkspaceNode.CreateFolder(
            "folder",
            null,
            "models.py");

        Assert.False(node.IsPythonFile);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("requirements")]
    [InlineData("file-001")]
    [InlineData("node:123")]
    [InlineData("file_123")]
    [InlineData("node.123")]
    [InlineData("0c23d6e1-16c6-4af6-bcd2-123456789abc")]
    public void ValidIdentifiersArePreserved(string id)
    {
        var node = WorkspaceNode.CreateFile(
            id,
            null,
            "main.py",
            "");

        Assert.Equal(id, node.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("file 001")]
    [InlineData("file/001")]
    [InlineData("file\\001")]
    [InlineData("file\n001")]
    [InlineData("fichier-é")]
    public void InvalidIdentifiersAreRejected(string id)
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceNode.CreateFile(
                id,
                null,
                "main.py",
                ""));
    }

    [Fact]
    public void IdentifierLengthIsBounded()
    {
        var valid = new string('a', 128);
        var invalid = new string('a', 129);

        Assert.Equal(
            valid,
            WorkspacePathRules.ValidateIdentifier(valid));

        Assert.Throws<ArgumentException>(() =>
            WorkspacePathRules.ValidateIdentifier(invalid));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../main.py")]
    [InlineData("folder/main.py")]
    [InlineData("folder\\main.py")]
    [InlineData("C:main.py")]
    [InlineData("main.py ")]
    [InlineData(" main.py")]
    [InlineData("main.")]
    [InlineData("main?.py")]
    [InlineData("main*.py")]
    [InlineData("main|.py")]
    [InlineData("main<.py")]
    [InlineData("main>.py")]
    [InlineData("main\".py")]
    [InlineData("main\n.py")]
    [InlineData("main\u007F.py")]
    public void UnsafeNamesAreRejected(string name)
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceNode.CreateFile(
                "main",
                null,
                name,
                ""));
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("con.txt")]
    [InlineData("PRN")]
    [InlineData("AUX.py")]
    [InlineData("NUL")]
    [InlineData("COM1")]
    [InlineData("LPT9.txt")]
    [InlineData("CONIN$")]
    [InlineData("CONOUT$")]
    [InlineData("COM\u00B9.py")]
    [InlineData("LPT\u00B2")]
    [InlineData("CON .txt")]
    public void ReservedNamesAreRejected(string name)
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceNode.CreateFolder(
                "folder",
                null,
                name));
    }

    [Theory]
    [InlineData("main.py")]
    [InlineData("README.md")]
    [InlineData("pricing model.py")]
    [InlineData(".gitignore")]
    [InlineData("Caf\u00E9.py")]
    [InlineData("COM10.py")]
    public void ValidNamesArePreserved(string name)
    {
        var node = WorkspaceNode.CreateFile(
            "main",
            null,
            name,
            "");

        Assert.Equal(name, node.Name);
    }

    [Fact]
    public void NonNfcNameIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceNode.CreateFile(
                "main",
                null,
                "Cafe\u0301.py",
                ""));
    }

    [Fact]
    public void InvalidUnicodeContentIsRejected()
    {
        var content = new string('\uD800', 1);

        Assert.Throws<ArgumentException>(() =>
            WorkspaceNode.CreateFile(
                "main",
                null,
                "main.py",
                content));
    }

    [Fact]
    public void NameLengthIsBounded()
    {
        var valid = new string('a', 120);
        var invalid = new string('a', 121);

        Assert.Equal(
            valid,
            WorkspacePathRules.ValidateName(valid));

        Assert.Throws<ArgumentException>(() =>
            WorkspacePathRules.ValidateName(invalid));
    }

    [Fact]
    public void NameUtf8ByteLengthIsBounded()
    {
        var valid = new string('\u00E9', 64);
        var invalid = new string('\u00E9', 65);

        Assert.Equal(
            valid,
            WorkspacePathRules.ValidateName(valid));

        Assert.Throws<ArgumentException>(() =>
            WorkspacePathRules.ValidateName(invalid));
    }

    [Fact]
    public void RenamePreservesStableIdentity()
    {
        var original = WorkspaceNode.CreateFile(
            "file-001",
            null,
            "main.py",
            "print(1)");

        var renamed = original.Rename("pricing.py");

        Assert.Equal(original.Id, renamed.Id);
        Assert.Equal(original.Content, renamed.Content);
        Assert.Equal(original.Kind, renamed.Kind);
        Assert.Equal("pricing.py", renamed.Name);

        Assert.Equal("main.py", original.Name);
        Assert.NotSame(original, renamed);
    }

    [Fact]
    public void MovePreservesStableIdentity()
    {
        var original = WorkspaceNode.CreateFile(
            "file-001",
            null,
            "main.py",
            "print(1)");

        var moved = original.MoveTo("models");

        Assert.Equal(original.Id, moved.Id);
        Assert.Equal("models", moved.ParentId);
        Assert.Equal(original.Name, moved.Name);
        Assert.Equal(original.Content, moved.Content);
        Assert.Null(original.ParentId);
    }

    [Fact]
    public void NodeCanMoveBackToRoot()
    {
        var node = WorkspaceNode.CreateFile(
            "file-001",
            "models",
            "main.py",
            "");

        var moved = node.MoveTo(null);

        Assert.Null(moved.ParentId);
        Assert.Equal("file-001", moved.Id);
    }

    [Fact]
    public void ContentUpdatePreservesOriginalNode()
    {
        var original = WorkspaceNode.CreateFile(
            "main",
            null,
            "main.py",
            "print(1)");

        var updated = original.WithContent(
            "print(2)");

        Assert.Equal(original.Id, updated.Id);
        Assert.Equal("print(1)", original.Content);
        Assert.Equal("print(2)", updated.Content);
        Assert.NotSame(original, updated);
    }

    [Fact]
    public void FolderCannotReceiveContent()
    {
        var folder = WorkspaceNode.CreateFolder(
            "models",
            null,
            "models");

        Assert.Throws<InvalidOperationException>(() =>
            folder.WithContent("print(1)"));
    }

    [Fact]
    public void NodeCannotBeItsOwnParent()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceNode.CreateFolder(
                "models",
                "models",
                "models"));
    }

    [Fact]
    public void NodeCannotMoveIntoItself()
    {
        var node = WorkspaceNode.CreateFolder(
            "models",
            null,
            "models");

        Assert.Throws<ArgumentException>(() =>
            node.MoveTo("models"));
    }

    [Fact]
    public void InvalidParentIdentifierIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspaceNode.CreateFile(
                "main",
                "",
                "main.py",
                ""));
    }

    [Theory]
    [InlineData("main.py")]
    [InlineData("src/pricing.py")]
    [InlineData("src/models/options.py")]
    [InlineData("models/Caf\u00E9.py")]
    public void ValidRelativePathsArePreserved(
        string path)
    {
        Assert.Equal(
            path,
            WorkspacePathRules.ValidateRelativePath(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/main.py")]
    [InlineData("../main.py")]
    [InlineData("src/../main.py")]
    [InlineData("src/./main.py")]
    [InlineData("src//main.py")]
    [InlineData("src/")]
    [InlineData("C:/main.py")]
    [InlineData("src\\main.py")]
    public void UnsafeRelativePathsAreRejected(
        string path)
    {
        Assert.Throws<ArgumentException>(() =>
            WorkspacePathRules.ValidateRelativePath(path));
    }

    [Fact]
    public void RelativePathDepthIsBounded()
    {
        var valid = string.Join(
            "/",
            Enumerable.Repeat("a", 16));

        var invalid = string.Join(
            "/",
            Enumerable.Repeat("a", 17));

        Assert.Equal(
            valid,
            WorkspacePathRules.ValidateRelativePath(valid));

        Assert.Throws<ArgumentException>(() =>
            WorkspacePathRules.ValidateRelativePath(invalid));
    }

    [Fact]
    public void RelativePathByteLengthIsBounded()
    {
        var valid = string.Join(
            "/",
            Enumerable.Repeat(new string('a', 100), 5));

        var invalid = string.Join(
            "/",
            Enumerable.Repeat(new string('a', 103), 5));

        Assert.Equal(
            valid,
            WorkspacePathRules.ValidateRelativePath(valid));

        Assert.Throws<ArgumentException>(() =>
            WorkspacePathRules.ValidateRelativePath(invalid));
    }
}