using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;
using QuantDesk.Modules.Administration.Domain.Entities;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchExecutionConfiguration : IEntityTypeConfiguration<ResearchExecution>
{
    public void Configure(EntityTypeBuilder<ResearchExecution> e)
    {
        e.ToTable("research_executions", t =>
        {
            t.HasCheckConstraint("ck_research_execution_state", "state IN ('QUEUED','PREPARING','RUNNING','STOPPING','RECONCILING','FINALIZING','SUCCEEDED','FAILED','CANCELLED','TIMED_OUT')");
            t.HasCheckConstraint("ck_research_execution_terminal", "(state = 'QUEUED' AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND stop_reason IS NULL AND state_revision = 1 AND latest_event_sequence = 1) OR (state IN ('PREPARING','RUNNING','STOPPING','RECONCILING','FINALIZING') AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND state_revision >= 2 AND latest_event_sequence = state_revision) OR (state IN ('CANCELLED','TIMED_OUT') AND result_id IS NOT NULL AND completed_at_utc IS NOT NULL AND result_json IS NOT NULL AND stop_reason IS NOT NULL AND state_revision = 2 AND latest_event_sequence = 3) OR (state IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT') AND result_id IS NOT NULL AND completed_at_utc IS NOT NULL AND result_json IS NOT NULL AND state_revision >= 4 AND latest_event_sequence BETWEEN state_revision + 1 AND state_revision + 4097)");
            t.HasCheckConstraint("ck_research_execution_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND revision_number >= 1 AND idempotency_key_hash ~ '^[0-9a-f]{64}$' AND intent_hash ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_research_execution_stop", "(state IN ('QUEUED','PREPARING','RUNNING') AND stop_reason IS NULL AND stop_requested_at_utc IS NULL) OR (state IN ('RECONCILING','FINALIZING','FAILED','SUCCEEDED') AND stop_reason IS NULL AND stop_requested_at_utc IS NULL) OR (state IN ('STOPPING','RECONCILING','FINALIZING') AND stop_reason IS NOT NULL AND stop_reason IN ('USER_CANCELLED','DEADLINE_EXCEEDED','POLICY_REVOKED','RESOURCE_LIMIT','INFRASTRUCTURE_FAILURE') AND stop_requested_at_utc IS NOT NULL) OR (state = 'CANCELLED' AND stop_reason IS NOT NULL AND stop_reason = 'USER_CANCELLED' AND stop_requested_at_utc IS NOT NULL) OR (state = 'TIMED_OUT' AND stop_reason IS NOT NULL AND stop_reason = 'DEADLINE_EXCEEDED' AND stop_requested_at_utc IS NOT NULL) OR (state = 'FAILED' AND stop_reason IS NOT NULL AND stop_reason IN ('POLICY_REVOKED','RESOURCE_LIMIT','INFRASTRUCTURE_FAILURE') AND stop_requested_at_utc IS NOT NULL)");
            t.HasCheckConstraint("ck_research_execution_deadline", "queue_deadline_utc > submitted_at_utc AND state_changed_at_utc >= submitted_at_utc");
        });
        e.HasKey(x => x.Id).HasName("pk_research_executions");
        e.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        e.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
        e.Property(x => x.ProjectId).HasColumnName("project_id");
        e.Property(x => x.RevisionId).HasColumnName("revision_id");
        e.Property(x => x.RevisionNumber).HasColumnName("revision_number");
        e.Property(x => x.ArchiveId).HasColumnName("archive_id");
        e.Property(x => x.EntryPointFileId).HasColumnName("entry_point_file_id").HasMaxLength(128);
        e.Property(x => x.EntryPointPath).HasColumnName("entry_point_path").HasMaxLength(512);
        e.Property(x => x.IdempotencyKeyHash).HasColumnName("idempotency_key_hash").HasMaxLength(64).UseCollation("C");
        e.Property(x => x.IntentHash).HasColumnName("intent_hash").HasMaxLength(64).UseCollation("C");
        e.Property(x => x.SpecificationJson).HasColumnName("specification_json").HasColumnType("jsonb");
        e.Property(x => x.State).HasColumnName("state").HasMaxLength(16);
        e.Property(x => x.StateRevision).HasColumnName("state_revision").IsConcurrencyToken();
        e.Property(x => x.SubmittedAtUtc).HasColumnName("submitted_at_utc");
        e.Property(x => x.StateChangedAtUtc).HasColumnName("state_changed_at_utc");
        e.Property(x => x.QueueDeadlineUtc).HasColumnName("queue_deadline_utc");
        e.Property(x => x.StopReason).HasColumnName("stop_reason").HasMaxLength(32);
        e.Property(x => x.StopRequestedAtUtc).HasColumnName("stop_requested_at_utc");
        e.HasAlternateKey(x => new { x.Id, x.OwnerUserId }).HasName("ak_research_executions_id_owner");
        e.Property(x => x.ResultId).HasColumnName("result_id");
        e.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc");
        e.Property(x => x.ResultJson).HasColumnName("result_json").HasColumnType("jsonb");
        e.Property(x => x.LatestEventSequence).HasColumnName("latest_event_sequence");
        e.Ignore(x => x.IsTerminal);
        e.HasIndex(x => new { x.OwnerUserId, x.IdempotencyKeyHash }).IsUnique().HasDatabaseName("ux_research_execution_owner_key");
        e.HasIndex(x => new { x.State, x.QueueDeadlineUtc }).HasDatabaseName("ix_research_execution_queue");
        e.HasIndex(x => new { x.OwnerUserId, x.SubmittedAtUtc }).HasDatabaseName("ix_research_execution_owner_time");
        e.HasIndex(x => new { x.ProjectId, x.SubmittedAtUtc }).HasDatabaseName("ix_research_execution_project_time");
        e.HasIndex(x => new { x.ProjectId, x.OwnerUserId }).HasDatabaseName("ix_research_execution_project_owner");
        e.HasIndex(x => new { x.ProjectId, x.RevisionId, x.RevisionNumber, x.ArchiveId }).HasDatabaseName("ix_research_execution_revision");
        e.HasIndex(x => new { x.ProjectId, x.ArchiveId }).HasDatabaseName("ix_research_execution_archive");
        e.HasIndex(x => x.ResultId).IsUnique().HasDatabaseName("ux_research_execution_result");
        e.HasOne<Utilisateur>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_execution_owner");
        e.HasOne<ResearchProject>().WithMany().HasForeignKey(x => new { Id = x.ProjectId, x.OwnerUserId })
            .HasPrincipalKey(x => new { x.Id, x.OwnerUserId }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_execution_project_owner");
        e.HasOne<WorkspaceRevision>().WithMany().HasForeignKey(x => new { x.ProjectId, Id = x.RevisionId, x.RevisionNumber, SourceArchiveId = x.ArchiveId })
            .HasPrincipalKey(x => new { x.ProjectId, x.Id, x.RevisionNumber, x.SourceArchiveId }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_execution_revision");
        e.HasOne<SourceArchive>().WithMany().HasForeignKey(x => new { x.ProjectId, Id = x.ArchiveId })
            .HasPrincipalKey(x => new { x.ProjectId, x.Id }).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_execution_archive");
    }
}
