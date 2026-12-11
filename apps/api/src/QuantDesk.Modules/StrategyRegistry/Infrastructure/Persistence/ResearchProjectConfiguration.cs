
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchProjectConfiguration
    : IEntityTypeConfiguration<ResearchProject>
{
    public void Configure(
        EntityTypeBuilder<ResearchProject> entity)
    {
        entity.ToTable("research_projects", table =>
        {
            table.HasCheckConstraint(
                "ck_research_projects_id",
                "id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_research_projects_owner",
                "owner_user_id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_research_projects_name",
                "char_length(name) BETWEEN 1 AND 80");

            table.HasCheckConstraint(
                "ck_research_projects_normalized_name",
                "char_length(normalized_name) > 0");

            table.HasCheckConstraint(
                "ck_research_projects_template",
                "template IN ('Blank', 'Momentum', 'Options', " +
                "'Exploratory', 'Modular', 'Experiment', 'Pipeline')");

            table.HasCheckConstraint(
                "ck_research_projects_blueprint_version",
                """
                (
                    blueprint_version IS NULL
                    AND template NOT IN (
                        'Exploratory',
                        'Modular',
                        'Experiment',
                        'Pipeline'
                    )
                )
                OR
                (
                    blueprint_version IS NOT NULL
                    AND blueprint_version = '1.0'
                    AND template IN (
                        'Blank',
                        'Exploratory',
                        'Modular',
                        'Experiment',
                        'Pipeline'
                    )
                )
                """);

            table.HasCheckConstraint(
                "ck_research_projects_version",
                "version >= 0");

            table.HasCheckConstraint(
                "ck_research_projects_revision_number",
                "current_revision_number >= 0");

            table.HasCheckConstraint(
                "ck_research_projects_revision_state",
                """
                (
                    current_revision_number = 0
                    AND current_revision_id IS NULL
                )
                OR
                (
                    current_revision_number > 0
                    AND current_revision_id IS NOT NULL
                    AND current_revision_id <>
                        '00000000-0000-0000-0000-000000000000'::uuid
                )
                """);

            table.HasCheckConstraint(
                "ck_research_projects_version_revision",
                "version >= current_revision_number");

            table.HasCheckConstraint(
                "ck_research_projects_timestamps",
                "updated_at_utc >= created_at_utc");

            table.HasCheckConstraint(
                "ck_research_projects_deleted_at",
                """
                deleted_at_utc IS NULL
                OR
                (
                    deleted_at_utc >= created_at_utc
                    AND deleted_at_utc <= updated_at_utc
                )
                """);
        });

        entity.HasKey(project => project.Id);
        entity.HasAlternateKey(project => new { project.Id, project.OwnerUserId }).HasName("ak_research_projects_id_owner");

        entity.Property(project => project.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        entity.Property(project => project.OwnerUserId)
            .HasColumnName("owner_user_id")
            .IsRequired();

        entity.Property(project => project.Name)
            .HasColumnName("name")
            .HasMaxLength(ResearchProjectNameRules.MaxLength)
            .IsRequired();

        entity.Property(project => project.NormalizedName)
            .HasColumnName("normalized_name")
            .HasColumnType("text")
            .UseCollation("C")
            .IsRequired();

        entity.Property(project => project.Template)
            .HasColumnName("template")
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        entity.Property(project => project.BlueprintVersion)
            .HasColumnName("blueprint_version")
            .HasMaxLength(32)
            .IsRequired(false);

        entity.Property(project => project.CurrentRevisionId)
            .HasColumnName("current_revision_id");

        entity.Property(project => project.CurrentRevisionNumber)
            .HasColumnName("current_revision_number")
            .IsRequired();

        entity.Property(project => project.Version)
            .HasColumnName("version")
            .IsConcurrencyToken()
            .IsRequired();

        entity.Property(project => project.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .HasColumnType("timestamp with time zone")
            .IsRequired();

        entity.Property(project => project.UpdatedAtUtc)
            .HasColumnName("updated_at_utc")
            .HasColumnType("timestamp with time zone")
            .IsRequired();

        entity.Property(project => project.DeletedAtUtc)
            .HasColumnName("deleted_at_utc")
            .HasColumnType("timestamp with time zone");

        // Calculated domain properties.
        // These must not become database columns.

        entity.Ignore(project => project.IsDeleted);

        entity.Ignore(project => project.HasRevision);

        // Ownership uses the existing internal
        // QuantDesk user identity.

        entity.HasOne<Utilisateur>()
            .WithMany()
            .HasForeignKey(project => project.OwnerUserId)
            .OnDelete(DeleteBehavior.Restrict);

        // Active project names must be unique per owner.
        // Soft-deleted projects do not reserve names.

        entity.HasIndex(project => new
            {
                project.OwnerUserId,
                project.NormalizedName
            })
            .HasDatabaseName(
                "ux_research_projects_owner_active_name")
            .IsUnique()
            .HasFilter("deleted_at_utc IS NULL");

        // Supports owner-scoped project listing,
        // ordered by recent activity.

        entity.HasIndex(project => new
            {
                project.OwnerUserId,
                project.UpdatedAtUtc,
                project.Id
            })
            .HasDatabaseName(
                "ix_research_projects_owner_updated")
            .HasFilter("deleted_at_utc IS NULL");

        // The composite current-revision foreign key
        // is introduced in Phase 4.3B together with
        // WorkspaceRevisionConfiguration.
    }
}
