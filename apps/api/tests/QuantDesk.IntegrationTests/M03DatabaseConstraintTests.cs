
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

public sealed class M03DatabaseConstraintTests
{
    private static readonly DateTime Now =
        new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    private sealed record ResearchGraph(
        ResearchProject Project,
        SourceArchive Archive,
        WorkspaceRevision Revision,
        RunConfiguration Configuration,
        DatasetAttachment Attachment);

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
            $"M03 Test {tag[..8]}");

        return user;
    }

    private static WorkspaceSnapshot CreateWorkspace()
    {
        return WorkspaceSnapshot.Create(
            new[]
            {
                WorkspaceNode.CreateFile(
                    "main",
                    null,
                    "main.py",
                    "print('QuantDesk')")
            });
    }

    // Synthetic archive for persistence testing.
    // Not the production archive service.

    private static SourceArchive CreateArchive(
        ResearchProject project)
    {
        using var buffer = new MemoryStream();

        var manifest = Encoding.UTF8.GetBytes(
            "{\"formatVersion\":\"1.0\"}");

        var source = Encoding.UTF8.GetBytes(
            "print('QuantDesk')");

        using (var zip = new ZipArchive(
                   buffer,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            var manifestEntry = zip.CreateEntry(
                "manifest.json",
                CompressionLevel.NoCompression);

            using (var stream = manifestEntry.Open())
            {
                stream.Write(manifest);
            }

            var sourceEntry = zip.CreateEntry(
                "source/main.py",
                CompressionLevel.NoCompression);

            using (var stream = sourceEntry.Open())
            {
                stream.Write(source);
            }
        }

        return SourceArchive.CreateFromValidatedArchive(
            project.Id,
            buffer.ToArray(),
            manifest.LongLength + source.LongLength,
            2,
            Now);
    }

    private static async Task<ResearchGraph>
        InsertResearchGraphAsync(
            QuantDeskDbContext context,
            Utilisateur user)
    {
        var project = ResearchProject.Create(
            user.Id,
            "Constraint Research",
            ResearchProjectTemplate.Blank,
            Now);

        context.ResearchProjects.Add(project);

        await context.SaveChangesAsync();

        var workspace = CreateWorkspace();

        var archive = CreateArchive(project);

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
            workspace,
            "Main",
            "main",
            Now);

        var attachment = DatasetAttachment.Create(
            project,
            "market:equities:aapl",
            "version-001",
            "prices",
            DatasetFormat.Csv,
            Now);

        context.RunConfigurations.Add(configuration);

        context.DatasetAttachments.Add(attachment);

        await context.SaveChangesAsync();

        return new ResearchGraph(
            project,
            archive,
            revision,
            configuration,
            attachment);
    }

    private static FormattableString CreateInvalidCommand(
        string scenario,
        ResearchGraph first,
        ResearchGraph second)
    {
        return scenario switch
        {
            // ----------------------------------------
            // Unique constraints
            // ----------------------------------------

            "duplicate-project-name" =>
                $"""
                INSERT INTO research_projects (
                    id,
                    owner_user_id,
                    name,
                    normalized_name,
                    template,
                    current_revision_number,
                    version,
                    created_at_utc,
                    updated_at_utc
                )
                SELECT
                    {Guid.NewGuid()},
                    owner_user_id,
                    name,
                    normalized_name,
                    template,
                    0,
                    0,
                    created_at_utc,
                    updated_at_utc
                FROM research_projects
                WHERE id = {first.Project.Id}
                """,

            "duplicate-revision-number" =>
                $"""
                INSERT INTO workspace_revisions (
                    id,
                    project_id,
                    revision_number,
                    source_archive_id,
                    created_at_utc
                )
                SELECT
                    {Guid.NewGuid()},
                    project_id,
                    revision_number,
                    source_archive_id,
                    created_at_utc
                FROM workspace_revisions
                WHERE id = {first.Revision.Id}
                """,

            "duplicate-configuration-name" =>
                $"""
                INSERT INTO run_configurations (
                    id,
                    project_id,
                    name,
                    normalized_name,
                    entry_point_file_id,
                    mode,
                    environment_profile_id,
                    resource_profile_id,
                    parameters_json,
                    version,
                    created_at_utc,
                    updated_at_utc
                )
                SELECT
                    {Guid.NewGuid()},
                    project_id,
                    name,
                    normalized_name,
                    entry_point_file_id,
                    mode,
                    environment_profile_id,
                    resource_profile_id,
                    parameters_json,
                    version,
                    created_at_utc,
                    updated_at_utc
                FROM run_configurations
                WHERE id = {first.Configuration.Id}
                """,

            "duplicate-dataset-alias" =>
                $"""
                INSERT INTO dataset_attachments (
                    id,
                    project_id,
                    dataset_id,
                    dataset_version,
                    alias,
                    format,
                    created_at_utc
                )
                SELECT
                    {Guid.NewGuid()},
                    project_id,
                    dataset_id,
                    dataset_version,
                    alias,
                    format,
                    created_at_utc
                FROM dataset_attachments
                WHERE id = {first.Attachment.Id}
                """,

            // ----------------------------------------
            // Composite foreign keys
            // ----------------------------------------

            "cross-project-archive" =>
                $"""
                UPDATE workspace_revisions
                SET source_archive_id = {second.Archive.Id}
                WHERE id = {first.Revision.Id}
                """,

            "cross-project-current-revision" =>
                $"""
                UPDATE research_projects
                SET current_revision_id = {second.Revision.Id}
                WHERE id = {first.Project.Id}
                """,

            "incorrect-current-revision-number" =>
                $"""
                UPDATE research_projects
                SET current_revision_number = 2,
                    version = 2
                WHERE id = {first.Project.Id}
                """,

            // ----------------------------------------
            // Check constraints
            // ----------------------------------------

            "invalid-archive-content-length" =>
                $"""
                UPDATE source_archives
                SET content = decode('00', 'hex')
                WHERE id = {first.Archive.Id}
                """,

            "invalid-dataset-alias" =>
                $"""
                UPDATE dataset_attachments
                SET alias = 'INVALID_ALIAS'
                WHERE id = {first.Attachment.Id}
                """,

            "inconsistent-revision-pointer" =>
                $"""
                UPDATE research_projects
                SET current_revision_id = NULL
                WHERE id = {first.Project.Id}
                """,

            "latest-dataset-version" =>
                $"""
                UPDATE dataset_attachments
                SET dataset_version = 'latest'
                WHERE id = {first.Attachment.Id}
                """,

            "oversized-parameters" =>
    $"""
    UPDATE run_configurations
    SET parameters_json =
        repeat(' ', 65535) || chr(123) || chr(125)
    WHERE id = {first.Configuration.Id}
    """,

            // ----------------------------------------
            // Ownership and deletion restrictions
            // ----------------------------------------

            "nonexistent-project-owner" =>
                $"""
                UPDATE research_projects
                SET owner_user_id = {Guid.NewGuid()}
                WHERE id = {first.Project.Id}
                """,

            "delete-referenced-archive" =>
                $"""
                DELETE FROM source_archives
                WHERE id = {first.Archive.Id}
                """,

            // ----------------------------------------
            // Archive digest representation
            // ----------------------------------------

            "invalid-archive-digest" =>
                $"""
                UPDATE source_archives
                SET digest = 'sha256:' || repeat('g', 64)
                WHERE id = {first.Archive.Id}
                """,

            _ => throw new ArgumentOutOfRangeException(
                nameof(scenario),
                scenario,
                "Unknown database constraint scenario.")
        };
    }

    [Theory]

    // Unique constraint violations.

    [InlineData(
        "duplicate-project-name",
        "23505",
        "ux_research_projects_owner_active_name")]

    [InlineData(
        "duplicate-revision-number",
        "23505",
        "ux_workspace_revisions_project_number")]

    [InlineData(
        "duplicate-configuration-name",
        "23505",
        "ux_run_configurations_project_name")]

    [InlineData(
        "duplicate-dataset-alias",
        "23505",
        "ux_dataset_attachments_project_alias")]

    // Foreign key violations.

    [InlineData(
        "cross-project-archive",
        "23503",
        "FK_workspace_revisions_source_archives_project_id_source_archi~")]

    [InlineData(
        "cross-project-current-revision",
        "23503",
        "FK_research_projects_workspace_revisions_id_current_revision_i~")]

    [InlineData(
        "incorrect-current-revision-number",
        "23503",
        "FK_research_projects_workspace_revisions_id_current_revision_i~")]

    // Check constraint violations.

    [InlineData(
        "invalid-archive-content-length",
        "23514",
        "ck_source_archives_content_length")]

    [InlineData(
        "invalid-dataset-alias",
        "23514",
        "ck_dataset_attachments_alias")]

    [InlineData(
        "inconsistent-revision-pointer",
        "23514",
        "ck_research_projects_revision_state")]

    [InlineData(
        "latest-dataset-version",
        "23514",
        "ck_dataset_attachments_version")]

    [InlineData(
        "oversized-parameters",
        "23514",
        "ck_run_configurations_parameters_size")]

    // Ownership and deletion restrictions.

    [InlineData(
        "nonexistent-project-owner",
        "23503",
        "FK_research_projects_utilisateurs_owner_user_id")]

    [InlineData(
    "delete-referenced-archive",
    "23001",
    "FK_workspace_revisions_source_archives_project_id_source_archi~")]

    // Digest representation.

    [InlineData(
        "invalid-archive-digest",
        "23514",
        "ck_source_archives_digest")]

    public async Task PostgreSqlRejectsInvalidOperation(
        string scenario,
        string expectedSqlState,
        string expectedConstraint)
    {
        await using var context =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(context);

        await using var transaction =
            await context.Database.BeginTransactionAsync();

        // Create two independent internal users.

        var firstUser = CreateUser();

        var secondUser = CreateUser();

        context.Utilisateurs.AddRange(
            firstUser,
            secondUser);

        await context.SaveChangesAsync();

        // Each user owns a complete research graph.
        //
        // Both projects intentionally use the same
        // name to verify owner-scoped name uniqueness.

        var first = await InsertResearchGraphAsync(
            context,
            firstUser);

        var second = await InsertResearchGraphAsync(
            context,
            secondUser);

        Assert.NotEqual(
            first.Project.Id,
            second.Project.Id);

        Assert.NotEqual(
            first.Project.OwnerUserId,
            second.Project.OwnerUserId);

        Assert.Equal(
            first.Project.NormalizedName,
            second.Project.NormalizedName);

        // Construct an intentionally invalid SQL
        // operation, bypassing all domain validators.

        var command = CreateInvalidCommand(
            scenario,
            first,
            second);

        // The SQL is parameterized by EF Core.
        // PostgreSQL must reject the write itself.

        var exception =
            await Assert.ThrowsAsync<PostgresException>(
                async () =>
                {
                    await context.Database
                        .ExecuteSqlInterpolatedAsync(command);
                });

        Assert.Equal(
            expectedSqlState,
            exception.SqlState);

        Assert.Equal(
            expectedConstraint,
            exception.ConstraintName);

        // PostgreSQL marks the transaction as failed
        // after a constraint violation.
        //
        // Roll back before issuing any more commands.

        await transaction.RollbackAsync();

        // Verify from an independent context that
        // neither research graph was committed.

        await using var reader =
            M03PostgreSqlTestDatabase.CreateContext();

        await M03PostgreSqlTestDatabase
            .VerifyDatabaseAsync(reader);

        Assert.False(
            await reader.ResearchProjects.AnyAsync(
                project =>
                    project.Id == first.Project.Id ||
                    project.Id == second.Project.Id));

        Assert.False(
            await reader.SourceArchives.AnyAsync(
                archive =>
                    archive.Id == first.Archive.Id ||
                    archive.Id == second.Archive.Id));

        Assert.False(
            await reader.WorkspaceRevisions.AnyAsync(
                revision =>
                    revision.Id == first.Revision.Id ||
                    revision.Id == second.Revision.Id));

        Assert.False(
            await reader.RunConfigurations.AnyAsync(
                configuration =>
                    configuration.Id ==
                        first.Configuration.Id ||
                    configuration.Id ==
                        second.Configuration.Id));

        Assert.False(
            await reader.DatasetAttachments.AnyAsync(
                attachment =>
                    attachment.Id == first.Attachment.Id ||
                    attachment.Id == second.Attachment.Id));

        Assert.False(
            await reader.Utilisateurs.AnyAsync(
                user =>
                    user.Id == firstUser.Id ||
                    user.Id == secondUser.Id));
    }
}
