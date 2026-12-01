
using System.Text.Json;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;
using Xunit;

namespace QuantDesk.UnitTests;

public sealed class ZipSourceArchiveCompatibilityTests
{
    private static readonly DateTime Now =
        new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly Guid ProjectId =
        Guid.Parse(
            "11111111-1111-4111-8111-111111111111");

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        };

    private sealed record FixtureMetadata(
        string FormatVersion,
        string Digest,
        long CompressedSizeBytes,
        long UncompressedSizeBytes,
        int EntryCount);

    private static WorkspaceSnapshot CreateWorkspace(
        string fixtureName)
    {
        return fixtureName switch
        {
            "portable" => WorkspaceSnapshot.Create(
                new[]
                {
                    WorkspaceNode.CreateFile(
                        "main",
                        null,
                        "main.py",
                        "print('QuantDesk')\n"),

                    WorkspaceNode.CreateFolder(
                        "models",
                        null,
                        "models"),

                    WorkspaceNode.CreateFile(
                        "analysis",
                        "models",
                        "analyse_\u00E9.py",
                        "# Analyse financi\u00E8re \u2014 "
                        + "\u0394, \u03C3, \u20AC\r\n"
                        + "message = '\u4F60\u597D'\r\n"),

                    WorkspaceNode.CreateFolder(
                        "empty-folder",
                        "models",
                        "empty_folder"),

                    WorkspaceNode.CreateFile(
                        "empty-file",
                        null,
                        "empty.py",
                        string.Empty),

                    WorkspaceNode.CreateFile(
                        "requirements",
                        null,
                        "requirements.txt",
                        "numpy\n")
                }),

            "compressible" => WorkspaceSnapshot.Create(
                new[]
                {
                    WorkspaceNode.CreateFile(
                        "repetitive",
                        null,
                        "repetitive.py",
                        new string(
                            'x',
                            128 * 1024))
                }),

            _ => throw new ArgumentOutOfRangeException(
                nameof(fixtureName))
        };
    }

    private static void AssertSameWorkspace(
        WorkspaceSnapshot expected,
        WorkspaceSnapshot actual)
    {
        Assert.Equal(
            expected.Nodes.Count,
            actual.Nodes.Count);

        foreach (var expectedNode in expected.Nodes)
        {
            var actualNode =
                actual.GetNode(expectedNode.Id);

            Assert.Equal(
                expectedNode.Id,
                actualNode.Id);

            Assert.Equal(
                expectedNode.ParentId,
                actualNode.ParentId);

            Assert.Equal(
                expectedNode.Name,
                actualNode.Name);

            Assert.Equal(
                expectedNode.Kind,
                actualNode.Kind);

            Assert.Equal(
                expectedNode.Content,
                actualNode.Content);

            Assert.Equal(
                expected.GetPath(expectedNode.Id),
                actual.GetPath(actualNode.Id));
        }
    }

    private static void ExportFixture(
        string directory,
        string fixtureName,
        SourceArchive archive)
    {
        Directory.CreateDirectory(directory);

        var archivePath = Path.Combine(
            directory,
            fixtureName + ".zip");

        var metadataPath = Path.Combine(
            directory,
            fixtureName + ".json");

        File.WriteAllBytes(
            archivePath,
            archive.GetVerifiedContent());

        var metadata = new FixtureMetadata(
            archive.FormatVersion,
            archive.Digest,
            archive.CompressedSizeBytes,
            archive.UncompressedSizeBytes,
            archive.EntryCount);

        File.WriteAllText(
            metadataPath,
            JsonSerializer.Serialize(
                metadata,
                JsonOptions));
    }

    private static SourceArchive ImportFixture(
        string directory,
        string fixtureName)
    {
        var archivePath = Path.Combine(
            directory,
            fixtureName + ".zip");

        var metadataPath = Path.Combine(
            directory,
            fixtureName + ".json");

        Assert.True(
            File.Exists(archivePath),
            $"Missing fixture archive: {archivePath}");

        Assert.True(
            File.Exists(metadataPath),
            $"Missing fixture metadata: {metadataPath}");

        var metadata =
            JsonSerializer.Deserialize<FixtureMetadata>(
                File.ReadAllText(metadataPath),
                JsonOptions);

        Assert.NotNull(metadata);

        var bytes = File.ReadAllBytes(archivePath);

        Assert.Equal(
            metadata!.CompressedSizeBytes,
            bytes.LongLength);

        var archive =
            SourceArchive.CreateFromValidatedArchive(
                ProjectId,
                bytes,
                metadata.UncompressedSizeBytes,
                metadata.EntryCount,
                Now);

        // Compare against the digest supplied by
        // the original fixture-producing runtime.

        Assert.Equal(
            metadata.Digest,
            archive.Digest);

        Assert.Equal(
            metadata.FormatVersion,
            archive.FormatVersion);

        Assert.True(archive.VerifyIntegrity());

        return archive;
    }

    [Theory]
    [InlineData("portable")]
    [InlineData("compressible")]
    public void ReferenceWorkspaceIsPortable(
        string fixtureName)
    {
        var workspace =
            CreateWorkspace(fixtureName);

        var writer =
            new ZipSourceArchiveWriter();

        var reader =
            new ZipSourceArchiveReader();

        // Always verify local archive generation
        // and workspace reconstruction.

        var localArchive = writer.Create(
            ProjectId,
            workspace,
            Now);

        AssertSameWorkspace(
            workspace,
            reader.Read(localArchive));

        // Same-runtime generation must be
        // deterministic.

        var repeated = writer.Create(
            ProjectId,
            workspace,
            Now.AddMinutes(1));

        Assert.Equal(
            localArchive.Digest,
            repeated.Digest);

        Assert.Equal(
            localArchive.GetVerifiedContent(),
            repeated.GetVerifiedContent());

        // Export is explicitly enabled using
        // an environment variable.
        //
        // Normal unit tests do not write fixture
        // files into the repository.

        var outputDirectory =
            Environment.GetEnvironmentVariable(
                "QD_ARCHIVE_FIXTURE_OUTPUT");

        if (!string.IsNullOrWhiteSpace(
                outputDirectory))
        {
            ExportFixture(
                outputDirectory,
                fixtureName,
                localArchive);
        }

        // When an input directory is supplied,
        // its fixtures are mandatory.

        var inputDirectory =
            Environment.GetEnvironmentVariable(
                "QD_ARCHIVE_FIXTURE_INPUT");

        if (!string.IsNullOrWhiteSpace(
                inputDirectory))
        {
            var foreignArchive = ImportFixture(
                inputDirectory,
                fixtureName);

            var reconstructed =
                reader.Read(foreignArchive);

            AssertSameWorkspace(
                workspace,
                reconstructed);
        }
    }
}
