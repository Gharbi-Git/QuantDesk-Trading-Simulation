using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ResearchPersistenceTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private static Utilisateur CreateUser()
    {
        var tag = Guid.NewGuid().ToString("N");

        var user = new Utilisateur
        {
            Id = Guid.NewGuid(),

            KeycloakSubject = $"m03-test-{tag}",

            Username = $"m03_test_{tag}",

            Email = $"m03_{tag}@example.invalid",

            CreatedAtUtc = Now
        };

        user.UpdateDisplayName(
            "M03 Integration Test User");

        return user;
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
                    "pricing",
                    "models",
                    "pricing.py",
                    "def price():\n    return 100.0\n")
            });
    }

    // Test-only archive builder.
    //
    // Production ZIP manifest construction and
    // validation will be implemented in Phase 4.5.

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

            using (var stream = manifestEntry.Open())
            {
                stream.Write(manifest);
            }

            expandedBytes += manifest.LongLength;

            entryCount++;

            foreach (var node in workspace.Nodes)
            {
                var path =
                    "source/" +
                    workspace.GetPath(node.Id);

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

                using (var stream = entry.Open())
                {
                    stream.Write(bytes);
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

    private static async Task<ResearchProject>
        InsertProjectAsync(
            QuantDeskDbContext context,
            Utilisateur user,
            string name = "Options Research")
    {
        var project = ResearchProject.Create(
            user.Id,
            name,
            ResearchProjectTemplate.Options,
            Now);

        context.ResearchProjects.Add(project);

        await context.SaveChangesAsync();

        return project;
    }

    [Fact]
    public async Task ProjectCanBePersistedAndReloaded()
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var user = CreateUser();

        context.Utilisateurs.Add(user);

        await context.SaveChangesAsync();

        var project = await InsertProjectAsync(
            context,
            user);

        var projectId = project.Id;

        context.ChangeTracker.Clear();

        var loaded = await context.ResearchProjects
            .AsNoTracking()
            .SingleAsync(item => item.Id == projectId);

        Assert.Equal(projectId, loaded.Id);

        Assert.Equal(user.Id, loaded.OwnerUserId);

        Assert.Equal(
            "Options Research",
            loaded.Name);

        Assert.Equal(
            "options research",
            loaded.NormalizedName);

        Assert.Equal(
            ResearchProjectTemplate.Options,
            loaded.Template);

        Assert.Null(loaded.CurrentRevisionId);

        Assert.Equal(
            0L,
            loaded.CurrentRevisionNumber);

        Assert.Equal(0L, loaded.Version);

        Assert.Equal(Now, loaded.CreatedAtUtc);

        Assert.Equal(Now, loaded.UpdatedAtUtc);

        Assert.Equal(
            DateTimeKind.Utc,
            loaded.CreatedAtUtc.Kind);

        Assert.False(loaded.IsDeleted);

        Assert.False(loaded.HasRevision);

        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task CompleteResearchGraphSurvivesDatabaseRoundTrip()
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var user = CreateUser();

        context.Utilisateurs.Add(user);

        await context.SaveChangesAsync();

        // Stage 1: create the project without a revision.

        var project = await InsertProjectAsync(
            context,
            user);

        var workspace = CreateWorkspace();

        var timestamp = Now.AddMinutes(1);

        // Stage 2: persist the archive.

        var archive = CreateTestArchive(
            project,
            workspace,
            timestamp);

        var expectedBytes =
            archive.GetVerifiedContent();

        var expectedDigest =
            archive.Digest;

        context.SourceArchives.Add(archive);

        await context.SaveChangesAsync();

        // Stage 3: create the revision and update
        // the project's current revision pointer.

        var revision = project.CreateNextRevision(
            null,
            archive,
            timestamp);

        context.WorkspaceRevisions.Add(revision);

        await context.SaveChangesAsync();

        // Stage 4: persist execution preferences
        // and an immutable dataset attachment.

        const string parameters =
            """
            {
                "volatility": 0.2500,
                "iterations": 100000,
                "seed": 42,
                "delimiter": "\u0000"
            }
            """;

        var configuration = RunConfiguration.Create(
            project,
            workspace,
            "Option Pricing",
            "pricing",
            timestamp,
            ResearchExecutionMode.Script,
            "python-standard",
            "standard",
            parameters);

        var attachment = DatasetAttachment.Create(
            project,
            "market:equities:aapl",
            "version-003",
            "aapl_prices",
            DatasetFormat.Parquet,
            timestamp);

        context.RunConfigurations.Add(
            configuration);

        context.DatasetAttachments.Add(
            attachment);

        await context.SaveChangesAsync();

        var projectId = project.Id;

        var archiveId = archive.Id;

        var revisionId = revision.Id;

        var configurationId = configuration.Id;

        var attachmentId = attachment.Id;

        // Force actual database materialization.
        // Do not reuse tracked entities.

        context.ChangeTracker.Clear();

        var loadedProject =
            await context.ResearchProjects
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == projectId);

        var loadedArchive =
            await context.SourceArchives
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == archiveId);

        var loadedRevision =
            await context.WorkspaceRevisions
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == revisionId);

        var loadedConfiguration =
            await context.RunConfigurations
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == configurationId);

        var loadedAttachment =
            await context.DatasetAttachments
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == attachmentId);

        // Project and current revision.

        Assert.Equal(
            user.Id,
            loadedProject.OwnerUserId);

        Assert.Equal(
            revisionId,
            loadedProject.CurrentRevisionId);

        Assert.Equal(
            1L,
            loadedProject.CurrentRevisionNumber);

        Assert.Equal(
            1L,
            loadedProject.Version);

        Assert.True(
            loadedProject.HasRevision);

        // Exact binary archive round-trip.

        Assert.Equal(
            projectId,
            loadedArchive.ProjectId);

        Assert.Equal(
            expectedDigest,
            loadedArchive.Digest);

        Assert.Equal(
            expectedBytes,
            loadedArchive.GetVerifiedContent());

        Assert.Equal(
            expectedBytes.LongLength,
            loadedArchive.CompressedSizeBytes);

        Assert.Equal(
            archive.UncompressedSizeBytes,
            loadedArchive.UncompressedSizeBytes);

        Assert.Equal(
            archive.EntryCount,
            loadedArchive.EntryCount);

        Assert.True(
            loadedArchive.VerifyIntegrity());

        // Revision relationships.

        Assert.Equal(
            projectId,
            loadedRevision.ProjectId);

        Assert.Equal(
            archiveId,
            loadedRevision.SourceArchiveId);

        Assert.Equal(
            1L,
            loadedRevision.RevisionNumber);

        Assert.Equal(
            timestamp,
            loadedRevision.CreatedAtUtc);

        // Configuration round-trip.

        Assert.Equal(
            projectId,
            loadedConfiguration.ProjectId);

        Assert.Equal(
            "Option Pricing",
            loadedConfiguration.Name);

        Assert.Equal(
            "pricing",
            loadedConfiguration.EntryPointFileId);

        Assert.Equal(
            ResearchExecutionMode.Script,
            loadedConfiguration.Mode);

        Assert.Equal(
            "python-standard",
            loadedConfiguration.EnvironmentProfileId);

        Assert.Equal(
            "standard",
            loadedConfiguration.ResourceProfileId);

        // Preserve original whitespace, numeric
        // lexemes and escaped Unicode exactly.

        Assert.Equal(
            parameters,
            loadedConfiguration.ParametersJson);

        Assert.Equal(
            0L,
            loadedConfiguration.Version);

        Assert.Equal(
            "models/pricing.py",
            loadedConfiguration.ResolveEntryPointPath(
                workspace));

        // Dataset reference round-trip.

        Assert.Equal(
            projectId,
            loadedAttachment.ProjectId);

        Assert.Equal(
            "market:equities:aapl",
            loadedAttachment.DatasetId);

        Assert.Equal(
            "version-003",
            loadedAttachment.DatasetVersion);

        Assert.Equal(
            "aapl_prices",
            loadedAttachment.Alias);

        Assert.Equal(
            DatasetFormat.Parquet,
            loadedAttachment.Format);

        Assert.Equal(
            "aapl_prices.parquet",
            loadedAttachment.GetLogicalFileName());

        // Roll back every stage of the transaction.

        await transaction.RollbackAsync();

        // A new context must not observe any
        // partially persisted research records.

        await using var reader =
            M03PostgreSqlTestDatabase.CreateContext();

        Assert.False(
            await reader.ResearchProjects.AnyAsync(
                item => item.Id == projectId));

        Assert.False(
            await reader.SourceArchives.AnyAsync(
                item => item.Id == archiveId));

        Assert.False(
            await reader.WorkspaceRevisions.AnyAsync(
                item => item.Id == revisionId));

        Assert.False(
            await reader.RunConfigurations.AnyAsync(
                item => item.Id == configurationId));

        Assert.False(
            await reader.DatasetAttachments.AnyAsync(
                item => item.Id == attachmentId));

        Assert.False(
            await reader.Utilisateurs.AnyAsync(
                item => item.Id == user.Id));
    }

    [Fact]
    public async Task SoftDeletedProjectReleasesItsName()
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        var user = CreateUser();

        context.Utilisateurs.Add(user);

        await context.SaveChangesAsync();

        var original = await InsertProjectAsync(
            context,
            user,
            "Momentum Research");

        var workspace = CreateWorkspace();

        var timestamp = Now.AddMinutes(1);

        var archive = CreateTestArchive(
            original,
            workspace,
            timestamp);

        context.SourceArchives.Add(archive);

        await context.SaveChangesAsync();

        var revision = original.CreateNextRevision(
            null,
            archive,
            timestamp);

        context.WorkspaceRevisions.Add(revision);

        await context.SaveChangesAsync();

        var deletedAt = Now.AddMinutes(2);

        original.MarkDeleted(deletedAt);

        await context.SaveChangesAsync();

        var replacement = ResearchProject.Create(
            user.Id,
            "MOMENTUM RESEARCH",
            ResearchProjectTemplate.Momentum,
            Now.AddMinutes(3));

        context.ResearchProjects.Add(replacement);

        await context.SaveChangesAsync();

        context.ChangeTracker.Clear();

        var projects = await context.ResearchProjects
            .AsNoTracking()
            .Where(item => item.OwnerUserId == user.Id)
            .ToListAsync();

        Assert.Equal(2, projects.Count);

        var deleted = Assert.Single(
            projects,
            item => item.Id == original.Id);

        var active = Assert.Single(
            projects,
            item => item.Id == replacement.Id);

        Assert.True(deleted.IsDeleted);

        Assert.Equal(
            deletedAt,
            deleted.DeletedAtUtc);

        Assert.Equal(
            revision.Id,
            deleted.CurrentRevisionId);

        Assert.Equal(
            1L,
            deleted.CurrentRevisionNumber);

        Assert.False(active.IsDeleted);

        Assert.Equal(
            deleted.NormalizedName,
            active.NormalizedName);

        var preservedArchive =
            await context.SourceArchives
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == archive.Id);

        Assert.True(
            preservedArchive.VerifyIntegrity());

        Assert.True(
            await context.WorkspaceRevisions.AnyAsync(
                item => item.Id == revision.Id));

        await transaction.RollbackAsync();
    }
}