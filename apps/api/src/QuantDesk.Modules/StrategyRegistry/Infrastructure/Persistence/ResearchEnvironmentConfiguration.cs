using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchEnvironmentIdentityConfiguration : IEntityTypeConfiguration<ResearchEnvironmentIdentity>
{
    public void Configure(EntityTypeBuilder<ResearchEnvironmentIdentity> e)
    {
        e.ToTable("research_environment_identities", t => t.HasCheckConstraint("ck_research_environment_identity", "digest ~ '^sha256:[0-9a-f]{64}$' AND runtime_image_id ~ '^sha256:[0-9a-f]{64}$'"));
        e.HasKey(x => x.Digest).HasName("pk_research_environment_identities");
        e.Property(x => x.Digest).HasColumnName("digest").HasMaxLength(71).UseCollation("C").ValueGeneratedNever();
        e.Property(x => x.EnvironmentId).HasColumnName("environment_id").HasMaxLength(128).UseCollation("C");
        e.Property(x => x.Version).HasColumnName("version").HasMaxLength(128).UseCollation("C");
        e.Property(x => x.ProfileId).HasColumnName("profile_id").HasMaxLength(128).UseCollation("C");
        e.Property(x => x.PythonVersion).HasColumnName("python_version").HasMaxLength(64).UseCollation("C");
        e.Property(x => x.RuntimeImageId).HasColumnName("runtime_image_id").HasMaxLength(71).UseCollation("C");
        e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
        e.HasIndex(x => new { x.EnvironmentId, x.Version }).IsUnique().HasDatabaseName("ux_research_environment_version");
    }
}

public sealed class ResearchEnvironmentPreflightConfiguration : IEntityTypeConfiguration<ResearchEnvironmentPreflight>
{
    public void Configure(EntityTypeBuilder<ResearchEnvironmentPreflight> e)
    {
        e.ToTable("research_environment_preflights", t => t.HasCheckConstraint("ck_research_environment_preflight", "payload_hash ~ '^[0-9a-f]{64}$' AND decision IN ('READY','PREPARE','WAIT')"));
        e.HasKey(x => new { x.WorkerId, x.ClaimId }).HasName("pk_research_environment_preflights");
        e.Property(x => x.WorkerId).HasColumnName("worker_id").HasMaxLength(128).UseCollation("C").ValueGeneratedNever();
        e.Property(x => x.ClaimId).HasColumnName("claim_id").HasMaxLength(128).UseCollation("C").ValueGeneratedNever();
        e.Property(x => x.Digest).HasColumnName("digest").HasMaxLength(71).UseCollation("C");
        e.Property(x => x.PayloadHash).HasColumnName("payload_hash").HasMaxLength(64).UseCollation("C");
        e.Property(x => x.Decision).HasColumnName("decision").HasMaxLength(16).UseCollation("C");
        e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
        e.Property(x => x.Current).HasColumnName("is_current");
        e.HasIndex(x => x.WorkerId).IsUnique().HasFilter("is_current").HasDatabaseName("ux_research_environment_current");
        e.HasIndex(x => x.Digest).HasDatabaseName("ix_research_environment_digest");
        e.HasOne<ResearchExecutionWorker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_environment_worker");
        e.HasOne<ResearchEnvironmentIdentity>().WithMany().HasForeignKey(x => x.Digest).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_environment_identity");
    }
}
