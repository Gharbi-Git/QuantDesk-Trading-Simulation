
using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class M03ConcurrencyTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private sealed record Seed(
        Guid UserId,
        Guid ProjectId,
        Guid RevisionId,
        Guid ArchiveId,
        Guid ConfigurationId);

    private static async Task<QuantDeskDbContext>
        OpenVerifiedContextAsync()
    {
        var context =
            M03PostgreSqlTestDatabase.CreateContext();

        try
        {
            // Keep an independent database connection
            // open for the lifetime of this context.

            await context.Database.OpenConnectionAsync();

            await M03PostgreSqlTestDatabase
                .VerifyDatabaseAsync(context);

            return context;
        }
        catch
        {
            await context.DisposeAsync();

            throw;
        }
    }

    private static WorkspaceSnapshot CreateWorkspace(
        string source = "print('initial')")
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.py",
                    source)
            });
    }

    private static SourceArchive CreateArchive(
        ResearchProject project,
        string source,
        DateTime timestamp)
    {
        using var buffer = new MemoryStream();

        var manifestBytes = Encoding.UTF8.GetBytes(
            "{\"formatVersion\":\"1.0\"}");

        var sourceBytes =
            Encoding.UTF8.GetBytes(source);

        using (var zip = new ZipArchive(
                   buffer,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            var manifest = zip.CreateEntry(
                "manifest.json",
                CompressionLevel.NoCompression);

            using (var stream = manifest.Open())
            {
                stream.Write(manifestBytes);
            }

            var entry = zip.CreateEntry(
                "source/main.py",
                CompressionLevel.NoCompression);

            using (var stream = entry.Open())
            {
                stream.Write(sourceBytes);
            }
        }

        return SourceArchive.CreateFromValidatedArchive(
            project.Id,
            buffer.ToArray(),
            manifestBytes.LongLength +
                sourceBytes.LongLength,
            2,
            timestamp);
    }

    private static async Task<Seed>
        CreateCommittedSeedAsync()
    {
        await using var context =
            await OpenVerifiedContextAsync();

        await using var transaction =
            await context.Database.BeginTransactionAsync();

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
            "M03 Concurrency Test");

        context.Utilisateurs.Add(user);

        await context.SaveChangesAsync();

        var project = ResearchProject.Create(
            user.Id,
            "Concurrency Research",
            ResearchProjectTemplate.Blank,
            Now);

        context.ResearchProjects.Add(project);

        await context.SaveChangesAsync();

        var archive = CreateArchive(
            project,
            "print('initial')",
            Now);

        context.SourceArchives.Add(archive);

        await context.SaveChangesAsync();

        var revision = project.CreateNextRevision(
            null,
            archive,
            Now);

        context.WorkspaceRevisions.Add(revision);

        await context.SaveChangesAsync();

        var configuration = RunConfiguration.Create(
            project,
            CreateWorkspace(),
            "Main",
            "main",
            Now);

        context.RunConfigurations.Add(configuration);

        await context.SaveChangesAsync();

        await transaction.CommitAsync();

        return new Seed(
            user.Id,
            project.Id,
            revision.Id,
            archive.Id,
            configuration.Id);
    }

    private static async Task CleanupAsync(
        Seed seed)
    {
        await using var context =
            await OpenVerifiedContextAsync();

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        // Only clean records belonging to this
        // test's randomly generated project and user.
        //
        // Clear the circular revision pointer before
        // deleting historical records.
        //
        // This is test cleanup, not a production
        // project deletion implementation.

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE research_projects
                SET current_revision_id = NULL,
                    current_revision_number = 0
                WHERE id = {seed.ProjectId}
                  AND owner_user_id = {seed.UserId}
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM run_configurations
                WHERE project_id = {seed.ProjectId}
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM dataset_attachments
                WHERE project_id = {seed.ProjectId}
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM workspace_revisions
                WHERE project_id = {seed.ProjectId}
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM source_archives
                WHERE project_id = {seed.ProjectId}
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM research_projects
                WHERE id = {seed.ProjectId}
                  AND owner_user_id = {seed.UserId}
                """);

        await context.Database
            .ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM utilisateurs
                WHERE id = {seed.UserId}
                """);

        await transaction.CommitAsync();

        Assert.False(
            await context.ResearchProjects.AnyAsync(
                item => item.Id == seed.ProjectId));

        Assert.False(
            await context.Utilisateurs.AnyAsync(
                item => item.Id == seed.UserId));
    }

    private static async Task WithCommittedSeedAsync(
        Func<Seed, Task> test)
    {
        var seed = await CreateCommittedSeedAsync();

        try
        {
            await test(seed);
        }
        finally
        {
            await CleanupAsync(seed);
        }
    }

    private static async Task<WorkspaceRevision>
        SaveNextRevisionAsync(
            QuantDeskDbContext context,
            ResearchProject project,
            Guid expectedRevisionId,
            SourceArchive archive,
            DateTime timestamp)
    {
        await using var transaction =
            await context.Database.BeginTransactionAsync();

        // Persist the candidate archive first.
        //
        // If the revision or project update fails,
        // transaction disposal rolls this back too.

        context.SourceArchives.Add(archive);

        await context.SaveChangesAsync();

        var revision = project.CreateNextRevision(
            expectedRevisionId,
            archive,
            timestamp);

        context.WorkspaceRevisions.Add(revision);

        await context.SaveChangesAsync();

        await transaction.CommitAsync();

        return revision;
    }

    [Fact]
    public async Task CommittedResearchGraphIsVisibleFromIndependentConnection()
    {
        await WithCommittedSeedAsync(async seed =>
        {
            await using var reader =
                await OpenVerifiedContextAsync();

            var project =
                await reader.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(
                        item => item.Id == seed.ProjectId);

            var revision =
                await reader.WorkspaceRevisions
                    .AsNoTracking()
                    .SingleAsync(
                        item => item.Id == seed.RevisionId);

            var archive =
                await reader.SourceArchives
                    .AsNoTracking()
                    .SingleAsync(
                        item => item.Id == seed.ArchiveId);

            var configuration =
                await reader.RunConfigurations
                    .AsNoTracking()
                    .SingleAsync(
                        item =>
                            item.Id == seed.ConfigurationId);

            Assert.Equal(
                seed.UserId,
                project.OwnerUserId);

            Assert.Equal(
                seed.RevisionId,
                project.CurrentRevisionId);

            Assert.Equal(
                1L,
                project.CurrentRevisionNumber);

            Assert.Equal(
                1L,
                project.Version);

            Assert.Equal(
                seed.ArchiveId,
                revision.SourceArchiveId);

            Assert.True(
                archive.VerifyIntegrity());

            Assert.Equal(
                seed.ProjectId,
                configuration.ProjectId);

            Assert.Equal(
                0L,
                configuration.Version);
        });
    }

    [Fact]
    public async Task StaleProjectUpdateCannotOverwriteCommittedUpdate()
    {
        await WithCommittedSeedAsync(async seed =>
        {
            await using var first =
                await OpenVerifiedContextAsync();

            await using var second =
                await OpenVerifiedContextAsync();

            // Both contexts load the same initial version.

            var firstProject =
                await first.ResearchProjects.SingleAsync(
                    item => item.Id == seed.ProjectId);

            var secondProject =
                await second.ResearchProjects.SingleAsync(
                    item => item.Id == seed.ProjectId);

            Assert.Equal(1L, firstProject.Version);

            Assert.Equal(
                firstProject.Version,
                secondProject.Version);

            firstProject.Rename(
                "Winning Research",
                Now.AddMinutes(1));

            secondProject.Rename(
                "Stale Research",
                Now.AddMinutes(2));

            // The first writer succeeds.

            await first.SaveChangesAsync();

            // The second writer still carries
            // the original version in its change tracker.

            await Assert.ThrowsAsync<
                DbUpdateConcurrencyException>(
                async () =>
                {
                    await second.SaveChangesAsync();
                });

            await using var reader =
                await OpenVerifiedContextAsync();

            var persisted =
                await reader.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(
                        item => item.Id == seed.ProjectId);

            Assert.Equal(
                "Winning Research",
                persisted.Name);

            Assert.Equal(
                "winning research",
                persisted.NormalizedName);

            Assert.Equal(2L, persisted.Version);

            Assert.Equal(
                seed.RevisionId,
                persisted.CurrentRevisionId);

            Assert.Equal(
                1L,
                persisted.CurrentRevisionNumber);
        });
    }

    [Fact]
    public async Task StaleConfigurationUpdateCannotOverwriteCommittedUpdate()
    {
        await WithCommittedSeedAsync(async seed =>
        {
            await using var first =
                await OpenVerifiedContextAsync();

            await using var second =
                await OpenVerifiedContextAsync();

            var firstProject =
                await first.ResearchProjects.SingleAsync(
                    item => item.Id == seed.ProjectId);

            var secondProject =
                await second.ResearchProjects.SingleAsync(
                    item => item.Id == seed.ProjectId);

            var firstConfiguration =
                await first.RunConfigurations.SingleAsync(
                    item =>
                        item.Id == seed.ConfigurationId);

            var secondConfiguration =
                await second.RunConfigurations.SingleAsync(
                    item =>
                        item.Id == seed.ConfigurationId);

            Assert.Equal(
                0L,
                firstConfiguration.Version);

            Assert.Equal(
                firstConfiguration.Version,
                secondConfiguration.Version);

            var workspace = CreateWorkspace();

            const string winningParameters =
                "{\"iterations\":1000}";

            const string staleParameters =
                "{\"iterations\":2000}";

            firstConfiguration.Update(
                firstProject,
                workspace,
                "Winning Configuration",
                "main",
                ResearchExecutionMode.Script,
                null,
                null,
                Now.AddMinutes(1),
                winningParameters);

            secondConfiguration.Update(
                secondProject,
                workspace,
                "Stale Configuration",
                "main",
                ResearchExecutionMode.Script,
                null,
                null,
                Now.AddMinutes(2),
                staleParameters);

            await first.SaveChangesAsync();

            await Assert.ThrowsAsync<
                DbUpdateConcurrencyException>(
                async () =>
                {
                    await second.SaveChangesAsync();
                });

            await using var reader =
                await OpenVerifiedContextAsync();

            var persisted =
                await reader.RunConfigurations
                    .AsNoTracking()
                    .SingleAsync(
                        item =>
                            item.Id == seed.ConfigurationId);

            Assert.Equal(
                "Winning Configuration",
                persisted.Name);

            Assert.Equal(
                winningParameters,
                persisted.ParametersJson);

            Assert.Equal(
                1L,
                persisted.Version);

            var persistedProject =
                await reader.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(
                        item => item.Id == seed.ProjectId);

            // Configuration changes do not create
            // new source revisions.

            Assert.Equal(
                seed.RevisionId,
                persistedProject.CurrentRevisionId);

            Assert.Equal(
                1L,
                persistedProject.CurrentRevisionNumber);
        });
    }

    [Fact]
    public async Task CompetingRevisionSavePreservesWinnerWithoutOrphanArchive()
    {
        await WithCommittedSeedAsync(async seed =>
        {
            await using var first =
                await OpenVerifiedContextAsync();

            await using var second =
                await OpenVerifiedContextAsync();

            var firstProject =
                await first.ResearchProjects.SingleAsync(
                    item => item.Id == seed.ProjectId);

            var secondProject =
                await second.ResearchProjects.SingleAsync(
                    item => item.Id == seed.ProjectId);

            Assert.Equal(
                seed.RevisionId,
                firstProject.CurrentRevisionId);

            Assert.Equal(
                seed.RevisionId,
                secondProject.CurrentRevisionId);

            Assert.Equal(
                firstProject.Version,
                secondProject.Version);

            var firstTimestamp =
                Now.AddMinutes(1);

            var secondTimestamp =
                Now.AddMinutes(2);

            var winningArchive = CreateArchive(
                firstProject,
                "print('winning revision')",
                firstTimestamp);

            var losingArchive = CreateArchive(
                secondProject,
                "print('stale revision')",
                secondTimestamp);

            var winningRevision =
                await SaveNextRevisionAsync(
                    first,
                    firstProject,
                    seed.RevisionId,
                    winningArchive,
                    firstTimestamp);

            Assert.Equal(
                2L,
                winningRevision.RevisionNumber);

            // Depending on EF statement ordering,
            // the losing writer may encounter either:
            //
            // 1. Project version concurrency conflict.
            // 2. Unique project/revision number conflict.
            //
            // Both are valid database rejection paths.

            var failure =
                await Assert.ThrowsAnyAsync<DbUpdateException>(
                    async () =>
                    {
                        await SaveNextRevisionAsync(
                            second,
                            secondProject,
                            seed.RevisionId,
                            losingArchive,
                            secondTimestamp);
                    });

            if (failure is not DbUpdateConcurrencyException)
            {
                var postgresException =
                    Assert.IsType<PostgresException>(
                        failure.InnerException);

                Assert.Equal(
                    "23505",
                    postgresException.SqlState);

                Assert.Equal(
                    "ux_workspace_revisions_project_number",
                    postgresException.ConstraintName);
            }

            await using var reader =
                await OpenVerifiedContextAsync();

            var persistedProject =
                await reader.ResearchProjects
                    .AsNoTracking()
                    .SingleAsync(
                        item => item.Id == seed.ProjectId);

            Assert.Equal(
                winningRevision.Id,
                persistedProject.CurrentRevisionId);

            Assert.Equal(
                2L,
                persistedProject.CurrentRevisionNumber);

            Assert.Equal(
                2L,
                persistedProject.Version);

            var revisions =
                await reader.WorkspaceRevisions
                    .AsNoTracking()
                    .Where(
                        item =>
                            item.ProjectId == seed.ProjectId)
                    .OrderBy(item => item.RevisionNumber)
                    .ToListAsync();

            Assert.Equal(2, revisions.Count);

            Assert.Equal(
                seed.RevisionId,
                revisions[0].Id);

            Assert.Equal(
                winningRevision.Id,
                revisions[1].Id);

            var archives =
                await reader.SourceArchives
                    .AsNoTracking()
                    .Where(
                        item =>
                            item.ProjectId == seed.ProjectId)
                    .ToListAsync();

            Assert.Equal(2, archives.Count);

            Assert.Contains(
                archives,
                item => item.Id == seed.ArchiveId);

            Assert.Contains(
                archives,
                item => item.Id == winningArchive.Id);

            Assert.DoesNotContain(
                archives,
                item => item.Id == losingArchive.Id);

            Assert.All(
                archives,
                item => Assert.True(
                    item.VerifyIntegrity()));

            Assert.False(
                await reader.WorkspaceRevisions.AnyAsync(
                    item =>
                        item.SourceArchiveId ==
                        losingArchive.Id));
        });
    }
}
