using System.IO.Compression;
using System.Text;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ResearchWorkspaceDomainTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static ResearchProject CreateProject()
    {
        return ResearchProject.Create(
            Guid.NewGuid(),
            "Options Research",
            ResearchProjectTemplate.Options,
            Now);
    }

    private static WorkspaceSnapshot CreateWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFolder(
                    "models",
                    null,
                    "models"),

                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.py",
                    "print('QuantDesk')"),

                WorkspaceNode.CreateFile(
                    "requirements",
                    null,
                    "requirements.txt",
                    "numpy\npandas\nscipy")
            });
    }

    // Test-only archive construction.
    // This is not the production Phase 4.5 archive service
    // and does not implement the final manifest contract.
    private static SourceArchive CreateTestArchive(
        ResearchProject project,
        WorkspaceSnapshot workspace,
        DateTime timestamp)
    {
        using var buffer = new MemoryStream();

        long expandedBytes = 0;

        var entryCount = 0;

        using (var zip = new ZipArchive(
                   buffer,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            var manifest = Encoding.UTF8.GetBytes(
                "{\"formatVersion\":\"1.0\"}");

            var manifestEntry = zip.CreateEntry(
                "manifest.json",
                CompressionLevel.NoCompression);

            using (var manifestStream =
                   manifestEntry.Open())
            {
                manifestStream.Write(manifest);
            }

            expandedBytes += manifest.LongLength;
            entryCount++;

            foreach (var node in workspace.Nodes)
            {
                var path =
                    "source/" + workspace.GetPath(node.Id);

                if (node.IsFolder)
                {
                    zip.CreateEntry(path + "/");

                    entryCount++;

                    continue;
                }

                var bytes = Encoding.UTF8.GetBytes(
                    node.Content!);

                var entry = zip.CreateEntry(
                    path,
                    CompressionLevel.NoCompression);

                using (var entryStream = entry.Open())
                {
                    entryStream.Write(bytes);
                }

                expandedBytes += bytes.LongLength;
                entryCount++;
            }
        }

        return SourceArchive.CreateFromValidatedArchive(
            project.Id,
            buffer.ToArray(),
            expandedBytes,
            entryCount,
            timestamp);
    }

    [Fact]
    public void CompleteResearchWorkspaceCanBeConstructed()
    {
        var project = CreateProject();

        var workspace = CreateWorkspace();

        var archive = CreateTestArchive(
            project,
            workspace,
            Now);

        var revision = project.CreateNextRevision(
            null,
            archive,
            Now);

        var configuration = RunConfiguration.Create(
            project,
            workspace,
            "Pricing Model",
            "main",
            Now,
            parametersJson:
                "{\"volatility\":0.25,\"seed\":42}");

        var dataset = DatasetAttachment.Create(
            project,
            "market:equities:aapl",
            "version-001",
            "aapl_prices",
            DatasetFormat.Csv,
            Now);

        Assert.Equal(project.Id, archive.ProjectId);

        Assert.Equal(project.Id, revision.ProjectId);

        Assert.Equal(project.Id, configuration.ProjectId);

        Assert.Equal(project.Id, dataset.ProjectId);

        Assert.Equal(
            revision.Id,
            project.CurrentRevisionId);

        Assert.Equal(
            archive.Id,
            revision.SourceArchiveId);

        Assert.Equal(
            1L,
            project.CurrentRevisionNumber);

        Assert.True(archive.VerifyIntegrity());

        Assert.True(
            configuration.HasValidEntryPoint(
                workspace));

        Assert.Equal(
            "main.py",
            configuration.ResolveEntryPointPath(
                workspace));

        Assert.Equal(
            "aapl_prices.csv",
            dataset.GetLogicalFileName());

        Assert.Single(
            RunConfigurationSetRules.Validate(
                project.Id,
                new[] { configuration }));

        Assert.Single(
            DatasetAttachmentSetRules.Validate(
                project.Id,
                new[] { dataset }));
    }

    [Fact]
    public void MovingSourcePreservesNamedRunConfiguration()
    {
        var project = CreateProject();

        var originalWorkspace = CreateWorkspace();

        var firstArchive = CreateTestArchive(
            project,
            originalWorkspace,
            Now);

        var firstRevision = project.CreateNextRevision(
            null,
            firstArchive,
            Now);

        var configuration = RunConfiguration.Create(
            project,
            originalWorkspace,
            "Pricing",
            "main",
            Now);

        var updatedWorkspace = WorkspaceSnapshot.Create(
            originalWorkspace.Nodes.Select(node =>
                node.Id == "main"
                    ? node
                        .Rename("pricing.py")
                        .MoveTo("models")
                    : node));

        var timestamp = Now.AddMinutes(1);

        var secondArchive = CreateTestArchive(
            project,
            updatedWorkspace,
            timestamp);

        var secondRevision = project.CreateNextRevision(
            firstRevision.Id,
            secondArchive,
            timestamp);

        Assert.Equal(
            "main",
            configuration.EntryPointFileId);

        Assert.Equal(
            "main.py",
            configuration.ResolveEntryPointPath(
                originalWorkspace));

        Assert.Equal(
            "models/pricing.py",
            configuration.ResolveEntryPointPath(
                updatedWorkspace));

        Assert.Equal(
            0L,
            configuration.Version);

        Assert.Equal(
            1L,
            firstRevision.RevisionNumber);

        Assert.Equal(
            2L,
            secondRevision.RevisionNumber);

        Assert.Equal(
            secondRevision.Id,
            project.CurrentRevisionId);

        Assert.NotEqual(
            firstArchive.Digest,
            secondArchive.Digest);
    }

    [Fact]
    public void DeletingEntryPointDoesNotDeleteConfiguration()
    {
        var project = CreateProject();

        var originalWorkspace = CreateWorkspace();

        var configuration = RunConfiguration.Create(
            project,
            originalWorkspace,
            "Main",
            "main",
            Now);

        var updatedWorkspace = WorkspaceSnapshot.Create(
            originalWorkspace.Nodes.Where(
                node => node.Id != "main"));

        Assert.True(
            configuration.HasValidEntryPoint(
                originalWorkspace));

        Assert.False(
            configuration.HasValidEntryPoint(
                updatedWorkspace));

        Assert.Single(
            RunConfigurationSetRules.Validate(
                project.Id,
                new[] { configuration }));

        Assert.Throws<KeyNotFoundException>(() =>
            configuration.ResolveEntryPointPath(
                updatedWorkspace));
    }

    [Fact]
    public void DatasetReplacementDoesNotModifySourceRevision()
    {
        var project = CreateProject();

        var workspace = CreateWorkspace();

        var archive = CreateTestArchive(
            project,
            workspace,
            Now);

        var revision = project.CreateNextRevision(
            null,
            archive,
            Now);

        var original = DatasetAttachment.Create(
            project,
            "dataset-001",
            "version-001",
            "prices",
            DatasetFormat.Parquet,
            Now);

        var replacement = DatasetAttachment.Create(
            project,
            "dataset-001",
            "version-002",
            "prices",
            DatasetFormat.Parquet,
            Now.AddMinutes(1));

        Assert.NotEqual(
            original.Id,
            replacement.Id);

        Assert.Equal(
            "version-001",
            original.DatasetVersion);

        Assert.Equal(
            "version-002",
            replacement.DatasetVersion);

        Assert.Equal(
            revision.Id,
            project.CurrentRevisionId);

        Assert.Equal(
            archive.Id,
            revision.SourceArchiveId);

        Assert.True(archive.VerifyIntegrity());

        Assert.Throws<ArgumentException>(() =>
            DatasetAttachmentSetRules.Validate(
                project.Id,
                new[] { original, replacement }));

        Assert.Single(
            DatasetAttachmentSetRules.Validate(
                project.Id,
                new[] { replacement }));
    }

    [Fact]
    public void StaleWorkspaceSavePreservesCurrentSource()
    {
        var project = CreateProject();

        var firstWorkspace = CreateWorkspace();

        var firstArchive = CreateTestArchive(
            project,
            firstWorkspace,
            Now);

        var firstRevision = project.CreateNextRevision(
            null,
            firstArchive,
            Now);

        var secondWorkspace = WorkspaceSnapshot.Create(
            firstWorkspace.Nodes.Select(node =>
                node.Id == "main"
                    ? node.WithContent("print(2)")
                    : node));

        var timestamp = Now.AddMinutes(1);

        var secondArchive = CreateTestArchive(
            project,
            secondWorkspace,
            timestamp);

        var secondRevision = project.CreateNextRevision(
            firstRevision.Id,
            secondArchive,
            timestamp);

        var currentVersion = project.Version;

        var staleTimestamp = Now.AddMinutes(2);

        var staleArchive = CreateTestArchive(
            project,
            firstWorkspace,
            staleTimestamp);

        Assert.Throws<WorkspaceRevisionConflictException>(() =>
            project.CreateNextRevision(
                firstRevision.Id,
                staleArchive,
                staleTimestamp));

        Assert.Equal(
            secondRevision.Id,
            project.CurrentRevisionId);

        Assert.Equal(
            2L,
            project.CurrentRevisionNumber);

        Assert.Equal(
            currentVersion,
            project.Version);

        Assert.True(
            secondArchive.VerifyIntegrity());
    }

    [Fact]
    public void DeletedProjectRejectsNewResearchMutations()
    {
        var project = CreateProject();

        var workspace = CreateWorkspace();

        var archive = CreateTestArchive(
            project,
            workspace,
            Now);

        var revision = project.CreateNextRevision(
            null,
            archive,
            Now);

        var configuration = RunConfiguration.Create(
            project,
            workspace,
            "Main",
            "main",
            Now);

        project.MarkDeleted(
            Now.AddMinutes(1));

        var timestamp = Now.AddMinutes(2);

        Assert.Throws<InvalidOperationException>(() =>
            project.Rename(
                "Renamed",
                timestamp));

        Assert.Throws<InvalidOperationException>(() =>
            project.CreateNextRevision(
                revision.Id,
                archive,
                timestamp));

        Assert.Throws<InvalidOperationException>(() =>
            configuration.Update(
                project,
                workspace,
                "Changed",
                "main",
                ResearchExecutionMode.Script,
                null,
                null,
                timestamp));

        Assert.Throws<InvalidOperationException>(() =>
            DatasetAttachment.Create(
                project,
                "dataset-001",
                "version-001",
                "prices",
                DatasetFormat.Csv,
                timestamp));

        Assert.Equal(
            revision.Id,
            project.CurrentRevisionId);

        Assert.True(archive.VerifyIntegrity());
    }
}