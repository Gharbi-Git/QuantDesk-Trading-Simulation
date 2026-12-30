using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Rules;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class RunConfigurationConfiguration
    : IEntityTypeConfiguration<RunConfiguration>
{
    public void Configure(
        EntityTypeBuilder<RunConfiguration> entity)
    {
        entity.ToTable("run_configurations", table =>
        {
            table.HasCheckConstraint(
                "ck_run_configurations_id",
                "id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_run_configurations_project",
                "project_id <> '00000000-0000-0000-0000-000000000000'::uuid");

            table.HasCheckConstraint(
                "ck_run_configurations_name",
                $"char_length(name) BETWEEN 1 AND {RunConfigurationRules.MaxNameLength}");

            table.HasCheckConstraint(
                "ck_run_configurations_normalized_name",
                "char_length(normalized_name) > 0");

            table.HasCheckConstraint(
                "ck_run_configurations_entry_point",
                """
                char_length(entry_point_file_id) BETWEEN 1 AND 128
                AND entry_point_file_id ~ '^[A-Za-z0-9_.:-]+$'
                """);

            table.HasCheckConstraint(
                "ck_run_configurations_mode",
                """
                mode IN (
                    'Script',
                    'Research',
                    'Model',
                    'Backtest',
                    'Simulation'
                )
                """);

            table.HasCheckConstraint(
                "ck_run_configurations_environment_profile",
                """
                environment_profile_id IS NULL
                OR (
                    char_length(environment_profile_id)
                        BETWEEN 1 AND 128
                    AND environment_profile_id
                        ~ '^[A-Za-z0-9_.:-]+$'
                )
                """);

            table.HasCheckConstraint(
                "ck_run_configurations_resource_profile",
                """
                resource_profile_id IS NULL
                OR (
                    char_length(resource_profile_id)
                        BETWEEN 1 AND 128
                    AND resource_profile_id
                        ~ '^[A-Za-z0-9_.:-]+$'
                )
                """);

            table.HasCheckConstraint(
                "ck_run_configurations_parameters_size",
                $"octet_length(parameters_json) BETWEEN 2 AND {ExecutionParameterRules.MaxDocumentBytes}");

            table.HasCheckConstraint(
                "ck_run_configurations_working_directory",
                "octet_length(working_directory) <= 512");

            table.HasCheckConstraint(
                "ck_run_configurations_version",
                "version >= 0");

            table.HasCheckConstraint(
                "ck_run_configurations_timestamps",
                "updated_at_utc >= created_at_utc");
        });

        entity.Property(configuration => configuration.WorkingDirectory)
            .HasColumnName("working_directory")
            .HasColumnType("text")
            .HasDefaultValue("")
            .IsRequired();

        entity.HasKey(configuration => configuration.Id);

        entity.Property(configuration => configuration.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        entity.Property(configuration => configuration.ProjectId)
            .HasColumnName("project_id")
            .IsRequired();

        entity.Property(configuration => configuration.Name)
            .HasColumnName("name")
            .HasMaxLength(RunConfigurationRules.MaxNameLength)
            .IsRequired();

        entity.Property(configuration => configuration.NormalizedName)
            .HasColumnName("normalized_name")
            .HasColumnType("text")
            .UseCollation("C")
            .IsRequired();

        entity.Property(configuration => configuration.EntryPointFileId)
            .HasColumnName("entry_point_file_id")
            .HasMaxLength(WorkspacePathRules.MaxIdentifierLength)
            .UseCollation("C")
            .IsRequired();

        entity.Property(configuration => configuration.Mode)
            .HasColumnName("mode")
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        entity.Property(configuration => configuration.EnvironmentProfileId)
            .HasColumnName("environment_profile_id")
            .HasMaxLength(WorkspacePathRules.MaxIdentifierLength)
            .UseCollation("C")
            .IsRequired(false);

        entity.Property(configuration => configuration.ResourceProfileId)
            .HasColumnName("resource_profile_id")
            .HasMaxLength(WorkspacePathRules.MaxIdentifierLength)
            .UseCollation("C")
            .IsRequired(false);

        // Preserve the exact validated JSON representation.
        // Do not convert parameters to PostgreSQL jsonb.

        entity.Property(configuration => configuration.ParametersJson)
            .HasColumnName("parameters_json")
            .HasColumnType("text")
            .IsRequired();

        entity.Property(configuration => configuration.Version)
            .HasColumnName("version")
            .IsConcurrencyToken()
            .IsRequired();

        entity.Property(configuration => configuration.CreatedAtUtc)
            .HasColumnName("created_at_utc")
            .HasColumnType("timestamp with time zone")
            .IsRequired();

        entity.Property(configuration => configuration.UpdatedAtUtc)
            .HasColumnName("updated_at_utc")
            .HasColumnType("timestamp with time zone")
            .IsRequired();

        entity.HasOne<ResearchProject>()
            .WithMany()
            .HasForeignKey(configuration => configuration.ProjectId)
            .OnDelete(DeleteBehavior.Restrict);

        // A configuration name must be unique
        // within its owning project.

        entity.HasIndex(configuration => new
            {
                configuration.ProjectId,
                configuration.NormalizedName
            })
            .HasDatabaseName(
                "ux_run_configurations_project_name")
            .IsUnique();

        // Multiple configurations may reference
        // the same stable Python file identifier.

        entity.HasIndex(configuration => new
            {
                configuration.ProjectId,
                configuration.EntryPointFileId
            })
            .HasDatabaseName(
                "ix_run_configurations_project_entry_point");
    }
}