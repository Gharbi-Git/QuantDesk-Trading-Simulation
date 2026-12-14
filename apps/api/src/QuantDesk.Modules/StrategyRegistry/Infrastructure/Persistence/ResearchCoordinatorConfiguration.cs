using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchExecutionWorkerConfiguration : IEntityTypeConfiguration<ResearchExecutionWorker>
{
    public void Configure(EntityTypeBuilder<ResearchExecutionWorker> e)
    {
        e.ToTable("research_execution_workers", t =>
        {
            t.HasCheckConstraint("ck_research_worker_registration", "id ~ '^[A-Za-z0-9_.:-]{1,128}$' AND host_id ~ '^[A-Za-z0-9_.:-]{1,128}$' AND token_sha256 ~ '^[0-9a-f]{64}$' AND max_slots BETWEEN 1 AND 32");
        });
        e.HasKey(x => x.Id).HasName("pk_research_execution_workers");
        e.Property(x => x.Enabled).HasColumnName("enabled");
        e.Property(x => x.HostId).HasColumnName("host_id").HasMaxLength(128).UseCollation("C");
        e.Property(x => x.Id).HasColumnName("id").HasMaxLength(128).UseCollation("C").ValueGeneratedNever();
        e.Property(x => x.MaxSlots).HasColumnName("max_slots");
        e.Property(x => x.TokenSha256).HasColumnName("token_sha256").HasMaxLength(64).UseCollation("C");
        e.HasIndex(x => x.HostId).IsUnique().HasDatabaseName("ux_research_worker_host");
        e.HasIndex(x => x.TokenSha256).IsUnique().HasDatabaseName("ux_research_worker_token");
    }
}

public sealed class ResearchExecutionAttemptConfiguration : IEntityTypeConfiguration<ResearchExecutionAttempt>
{
    public void Configure(EntityTypeBuilder<ResearchExecutionAttempt> e)
    {
        e.ToTable("research_execution_attempts", t =>
        {
            t.HasCheckConstraint("ck_research_attempt_deadline", "preparation_deadline_utc > claimed_at_utc AND absolute_deadline_utc >= preparation_deadline_utc AND lease_expires_at_utc > claimed_at_utc AND (cleanup_deadline_utc IS NULL OR cleanup_deadline_utc >= claimed_at_utc)");
            t.HasCheckConstraint("ck_research_attempt_fence", "((NOT quarantined AND fence_generation = 1 AND fenced_at_utc IS NULL) OR (quarantined AND fence_generation = 2 AND fenced_at_utc IS NOT NULL AND fenced_at_utc >= claimed_at_utc)) AND (released_at_utc IS NULL OR ((NOT quarantined AND released_at_utc >= claimed_at_utc AND released_at_utc < lease_expires_at_utc) OR (quarantined AND released_at_utc >= fenced_at_utc AND released_at_utc >= lease_expires_at_utc)))");
        });
        e.HasKey(x => x.Id).HasName("pk_research_execution_attempts");
        e.Property(x => x.AbsoluteDeadlineUtc).HasColumnName("absolute_deadline_utc");
        e.Property(x => x.ClaimedAtUtc).HasColumnName("claimed_at_utc");
        e.Property(x => x.CleanupDeadlineUtc).HasColumnName("cleanup_deadline_utc");
        e.Property(x => x.ExecutionId).HasColumnName("execution_id");
        e.Property(x => x.FenceGeneration).HasColumnName("fence_generation");
        e.Property(x => x.FencedAtUtc).HasColumnName("fenced_at_utc");
        e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(x => x.LeaseExpiresAtUtc).HasColumnName("lease_expires_at_utc");
        e.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
        e.Property(x => x.PreparationDeadlineUtc).HasColumnName("preparation_deadline_utc");
        e.Property(x => x.Quarantined).HasColumnName("quarantined");
        e.Property(x => x.ReleasedAtUtc).HasColumnName("released_at_utc");
        e.Property(x => x.WorkerId).HasColumnName("worker_id").HasMaxLength(128).UseCollation("C");
        e.HasIndex(x => x.ExecutionId).IsUnique().HasDatabaseName("ux_research_attempt_execution");
        e.HasIndex(x => x.OwnerUserId).IsUnique().HasFilter("released_at_utc IS NULL").HasDatabaseName("ux_research_attempt_owner");
        e.HasIndex(x => x.WorkerId).HasDatabaseName("ix_research_attempt_worker");
        e.HasIndex(x => new { x.ExecutionId, x.OwnerUserId }).HasDatabaseName("ix_research_attempt_execution_owner");
        e.HasOne<ResearchExecution>().WithMany().HasForeignKey(x => new { x.ExecutionId, x.OwnerUserId }).HasPrincipalKey(x => new { x.Id, x.OwnerUserId }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_attempt_execution");
        e.HasOne<ResearchExecutionWorker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_attempt_worker");
    }
}

public sealed class ResearchWorkerClaimReceiptConfiguration : IEntityTypeConfiguration<ResearchWorkerClaimReceipt>
{
    public void Configure(EntityTypeBuilder<ResearchWorkerClaimReceipt> e)
    {
        e.ToTable("research_worker_claim_receipts", t =>
        {
            t.HasCheckConstraint("ck_research_claim_hash", "intent_hash ~ '^[0-9a-f]{64}$'");
        });
        e.HasKey(x => new { x.WorkerId, x.RequestId }).HasName("pk_research_worker_claim_receipts");
        e.Property(x => x.AttemptId).HasColumnName("attempt_id");
        e.Property(x => x.IntentHash).HasColumnName("intent_hash").HasMaxLength(64).UseCollation("C");
        e.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc");
        e.Property(x => x.RequestId).HasColumnName("request_id").HasMaxLength(128).UseCollation("C").ValueGeneratedNever();
        e.Property(x => x.WorkerId).HasColumnName("worker_id").HasMaxLength(128).UseCollation("C").ValueGeneratedNever();
        e.HasIndex(x => x.AttemptId).IsUnique().HasDatabaseName("ux_research_claim_attempt");
        e.HasOne<ResearchExecutionWorker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_claim_worker");
        e.HasOne<ResearchExecutionAttempt>().WithMany().HasForeignKey(x => x.AttemptId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_claim_attempt");
    }
}

public sealed class ResearchWorkerRenewalReceiptConfiguration : IEntityTypeConfiguration<ResearchWorkerRenewalReceipt>
{
    public void Configure(EntityTypeBuilder<ResearchWorkerRenewalReceipt> e)
    {
        e.ToTable("research_worker_renewal_receipts", t =>
        {
            t.HasCheckConstraint("ck_research_renewal_directive", "fence_generation = 1 AND directive IN ('RUN_ALLOWED','STOP_ONLY')");
        });
        e.HasKey(x => new { x.WorkerId, x.RequestId }).HasName("pk_research_worker_renewal_receipts");
        e.Property(x => x.AttemptId).HasColumnName("attempt_id");
        e.Property(x => x.Directive).HasColumnName("directive").HasMaxLength(16).UseCollation("C");
        e.Property(x => x.FenceGeneration).HasColumnName("fence_generation");
        e.Property(x => x.LeaseExpiresAtUtc).HasColumnName("lease_expires_at_utc");
        e.Property(x => x.OwnershipExpiresAtUtc).HasColumnName("ownership_expires_at_utc");
        e.Property(x => x.RequestId).HasColumnName("request_id").HasMaxLength(128).UseCollation("C").ValueGeneratedNever();
        e.Property(x => x.WorkerId).HasColumnName("worker_id").HasMaxLength(128).UseCollation("C").ValueGeneratedNever();
        e.HasIndex(x => x.AttemptId).HasDatabaseName("ix_research_renewal_attempt");
        e.HasOne<ResearchExecutionWorker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_renewal_worker");
        e.HasOne<ResearchExecutionAttempt>().WithMany().HasForeignKey(x => x.AttemptId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_renewal_attempt");
    }
}

public sealed class ResearchExecutionEventConfiguration : IEntityTypeConfiguration<ResearchExecutionEvent>
{
    public void Configure(EntityTypeBuilder<ResearchExecutionEvent> e)
    {
        e.ToTable("research_execution_events", t =>
        {
            t.HasCheckConstraint("ck_research_event_sequence", "sequence > 0 AND type IN ('STATE_CHANGED','STDOUT','STDERR','OUTPUT_TRUNCATED','RESULT_AVAILABLE','EXECUTION_COMPLETED')");
        });
        e.HasKey(x => new { x.ExecutionId, x.Sequence }).HasName("pk_research_execution_events");
        e.Property(x => x.ExecutionId).HasColumnName("execution_id").ValueGeneratedNever();
        e.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc");
        e.Property(x => x.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb");
        e.Property(x => x.Sequence).HasColumnName("sequence").ValueGeneratedNever();
        e.Property(x => x.Type).HasColumnName("type").HasMaxLength(32).UseCollation("C");
        e.HasOne<ResearchExecution>().WithMany().HasForeignKey(x => x.ExecutionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_event_execution");
    }
}
