using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class DatasetAttachmentConfiguration
    : IEntityTypeConfiguration<DatasetAttachment>
{
    public void Configure(
        EntityTypeBuilder<DatasetAttachment> entity)
    {
        entity.ToTable("dataset_attachments", table =>
        {
            table.HasCheckConstraint(
                "ck_dataset_attachments_id",
                "id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_dataset_attachments_project",
                "project_id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_dataset_attachments_dataset_id",
                """
                char_length(dataset_id) BETWEEN 1 AND 128
                AND dataset_id ~ '^[A-Za-z0-9_.:-]+$'
                """);

            table.HasCheckConstraint(
                "ck_dataset_attachments_version",
                """
                char_length(dataset_version) BETWEEN 1 AND 128
                AND dataset_version ~ '^[A-Za-z0-9_.:-]+$'
                AND dataset_version <> 'latest'
                """);

            table.HasCheckConstraint(
                "ck_dataset_attachments_alias",
                """
                alias ~ '^[a-z][a-z0-9_]{0,63}$'
                """);

            table.HasCheckConstraint(
                "ck_dataset_attachments_format",
                "format IN ('Csv', 'Parquet')");
        });

        entity.HasKey(attachment => attachment.Id);

        entity.Property(attachment => attachment.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        entity.Property(attachment => attachment.ProjectId)
            .HasColumnName("project_id")
            .IsRequired();

        entity.Property(attachment => attachment.DatasetId)
            .HasColumnName("dataset_id")
            .HasMaxLength(WorkspacePathRules.MaxIdentifierLength)
            .UseCollation("C")
            .IsRequired();

        entity.Property(attachment => attachment.DatasetVersion)
            .HasColumnName("dataset_version")
            .HasMaxLength(WorkspacePathRules.MaxIdentifierLength)
            .UseCollation("C")
            .IsRequired();

        entity.Property(attachment => attachment.Alias)
            .HasColumnName("alias")
            .HasMaxLength(DatasetAttachmentRules.MaxAliasLength)
            .UseCollation("C")
            .IsRequired();

        entity.Property(attachment => attachment.Format)
            .HasColumnName("format")
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        entity.Property(attachment => attachment.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .HasColumnType("timestamp with time zone")
            .IsRequired();

        entity.HasOne<ResearchProject>()
            .WithMany()
            .HasForeignKey(attachment => attachment.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        // An alias identifies a dataset within
        // its owning research project.

        entity.HasIndex(attachment => new
            {
                attachment.ProjectId,
                attachment.Alias
            })
            .HasDatabaseName(
                "ux_dataset_attachments_project_alias")
            .IsUnique();

        // A dataset version may appear under
        // multiple aliases within a project.

        entity.HasIndex(attachment => new
            {
                attachment.ProjectId,
                attachment.DatasetId,
                attachment.DatasetVersion
            })
            .HasDatabaseName(
                "ix_dataset_attachments_project_dataset_version");
    }
}