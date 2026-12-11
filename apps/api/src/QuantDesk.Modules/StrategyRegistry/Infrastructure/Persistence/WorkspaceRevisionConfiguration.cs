using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class WorkspaceRevisionConfiguration
    : IEntityTypeConfiguration<WorkspaceRevision>
{
    public void Configure(
        EntityTypeBuilder<WorkspaceRevision> entity)
    {
        entity.ToTable("workspace_revisions", table =>
        {
            table.HasCheckConstraint(
                "ck_workspace_revisions_id",
                "id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_workspace_revisions_project",
                "project_id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_workspace_revisions_archive",
                "source_archive_id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_workspace_revisions_number",
                "revision_number >= 1");
        });

        entity.HasKey(revision => revision.Id);
        entity.HasAlternateKey(revision => new { revision.ProjectId, revision.Id, revision.RevisionNumber, revision.SourceArchiveId })
            .HasName("ak_workspace_revisions_exact_source");

        entity.Property(revision => revision.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        entity.Property(revision => revision.ProjectId)
            .HasColumnName("project_id")
            .IsRequired();

        entity.Property(revision => revision.RevisionNumber)
            .HasColumnName("revision_number")
            .IsRequired();

        entity.Property(revision => revision.SourceArchiveId)
            .HasColumnName("source_archive_id")
            .IsRequired();

        entity.Property(revision => revision.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .HasColumnType("timestamp with time zone")
            .IsRequired();

        // Every revision belongs to an existing project.

        entity.HasOne<ResearchProject>()
            .WithMany()
            .HasForeignKey(revision => revision.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        // Composite archive relationship.
        //
        // The referenced archive must belong to
        // exactly the same project as this revision.

        entity.HasOne<SourceArchive>()
            .WithMany()
            .HasForeignKey(revision => new
            {
                revision.ProjectId,
                revision.SourceArchiveId
            })
            .HasPrincipalKey(archive => new
            {
                archive.ProjectId,
                archive.Id
            })
            .OnDelete(DeleteBehavior.Restrict);

        // Each revision number is unique within
        // its owning project.

        entity.HasIndex(revision => new
            {
                revision.ProjectId,
                revision.RevisionNumber
            })
            .HasDatabaseName(
                "ux_workspace_revisions_project_number")
            .IsUnique();

        entity.HasIndex(revision => new
            {
                revision.ProjectId,
                revision.SourceArchiveId
            })
            .HasDatabaseName(
                "ix_workspace_revisions_project_archive");

        // Required principal key for the project's
        // current-revision relationship.
        //
        // The project identifier, revision identifier
        // and revision number must all match.

        entity.HasAlternateKey(revision => new
            {
                revision.ProjectId,
                revision.Id,
                revision.RevisionNumber
            })
            .HasName(
                "ak_workspace_revisions_project_id_number");

        // Configure the reverse current-revision
        // relationship from ResearchProject.
        //
        // CurrentRevisionId is nullable to permit
        // initial project creation before revision one.

        entity.HasMany<ResearchProject>()
            .WithOne()
            .HasForeignKey(project => new
            {
                project.Id,
                project.CurrentRevisionId,
                project.CurrentRevisionNumber
            })
            .HasPrincipalKey(revision => new
            {
                revision.ProjectId,
                revision.Id,
                revision.RevisionNumber
            })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
    }
}