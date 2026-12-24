using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class SourceArchiveConfiguration
    : IEntityTypeConfiguration<SourceArchive>
{
    public void Configure(
        EntityTypeBuilder<SourceArchive> entity)
    {
        entity.ToTable("source_archives", table =>
        {
            table.HasCheckConstraint(
                "ck_source_archives_id",
                "id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_source_archives_project",
                "project_id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_source_archives_format_version",
                "format_version IN ('1.0', '2.0')");

            table.HasCheckConstraint(
                "ck_source_archives_digest",
                """
                char_length(digest) = 71
                AND digest ~ '^sha256:[0-9a-f]{64}$'
                """);

            table.HasCheckConstraint(
                "ck_source_archives_compressed_size",
                $"compressed_size_bytes BETWEEN 1 AND {WorkspaceLimits.MaxCompressedArchiveBytes}");

            table.HasCheckConstraint(
                "ck_source_archives_expanded_size",
                $"uncompressed_size_bytes BETWEEN 1 AND {WorkspaceLimits.MaxExpandedArchiveBytes}");

            table.HasCheckConstraint(
                "ck_source_archives_entry_count",
                $"entry_count BETWEEN 1 AND {WorkspaceLimits.MaxArchiveEntries}");

            table.HasCheckConstraint(
                "ck_source_archives_compression_ratio",
                $"""
                uncompressed_size_bytes::numeric
                <= compressed_size_bytes::numeric
                   * {WorkspaceLimits.MaxCompressionRatio}
                """);

            table.HasCheckConstraint(
                "ck_source_archives_content_length",
                "octet_length(content) = compressed_size_bytes");
        });

        entity.HasKey(archive => archive.Id);

        entity.Property(archive => archive.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        entity.Property(archive => archive.ProjectId)
            .HasColumnName("project_id")
            .IsRequired();

        entity.Property(archive => archive.FormatVersion)
            .HasColumnName("format_version")
            .HasMaxLength(16)
            .IsRequired();

        entity.Property(archive => archive.Digest)
            .HasColumnName("digest")
            .HasMaxLength(71)
            .UseCollation("C")
            .IsRequired();

        entity.Property(archive => archive.CompressedSizeBytes)
            .HasColumnName("compressed_size_bytes")
            .IsRequired();

        entity.Property(archive => archive.UncompressedSizeBytes)
            .HasColumnName("uncompressed_size_bytes")
            .IsRequired();

        entity.Property(archive => archive.EntryCount)
            .HasColumnName("entry_count")
            .IsRequired();

        entity.Property(archive => archive.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .HasColumnType("timestamp with time zone")
            .IsRequired();

        // Explicit field-only persistence.
        //
        // The domain does not expose its internal
        // mutable byte array through a public property.

        entity.Property<byte[]>("_content")
            .HasField("_content")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("content")
            .HasColumnType("bytea")
            .IsRequired();

        entity.HasOne<ResearchProject>()
            .WithMany()
            .HasForeignKey(archive => archive.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        // Required principal key for same-project
        // archive references from WorkspaceRevision.

        entity.HasAlternateKey(archive => new
            {
                archive.ProjectId,
                archive.Id
            })
            .HasName("ak_source_archives_project_id");

        // Nonunique intentionally.
        //
        // Identical archive content may occur in
        // independent records within the same project.

        entity.HasIndex(archive => new
            {
                archive.ProjectId,
                archive.Digest
            })
            .HasDatabaseName(
                "ix_source_archives_project_digest");

        entity.HasIndex(archive => new
            {
                archive.ProjectId,
                archive.CreatedAtUtc
            })
            .HasDatabaseName(
                "ix_source_archives_project_created");
    }
}