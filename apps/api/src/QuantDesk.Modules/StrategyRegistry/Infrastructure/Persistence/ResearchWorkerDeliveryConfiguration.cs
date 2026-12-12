using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

public sealed class ResearchWorkerDeliveryConfiguration : IEntityTypeConfiguration<ResearchWorkerDelivery>
{
    internal const string Check = "fence_generation = 1 AND payload_sha256 ~ '^[0-9a-f]{64}$' AND octet_length(payload) BETWEEN 1 AND 25165824 AND ((operation = 'outputReport' AND output_sequence IS NOT NULL AND output_sequence BETWEEN 1 AND 4096 AND output_bytes BETWEEN 1 AND 16384 AND acknowledged AND qec_reports_json IS NULL) OR (operation IN ('result','reconciliationRequired') AND output_sequence IS NULL AND output_bytes = 0 AND ((operation = 'reconciliationRequired' AND acknowledged AND qec_reports_json IS NULL) OR (operation = 'result' AND acknowledged = (qec_reports_json IS NOT NULL)))) OR (operation IN ('stopAck','progress','recoverGrant') AND output_sequence IS NULL AND output_bytes = 0 AND acknowledged AND qec_reports_json IS NULL) OR (operation = 'recovered' AND output_sequence IS NULL AND output_bytes = 0 AND qec_reports_json IS NULL)) AND (qec_reports_json IS NULL OR (jsonb_typeof(qec_reports_json) = 'array' AND jsonb_array_length(qec_reports_json) BETWEEN 3 AND 4096))";
    public void Configure(EntityTypeBuilder<ResearchWorkerDelivery> e)
    {
        e.ToTable("research_worker_deliveries", t => t.HasCheckConstraint("ck_research_worker_delivery", Check));
        e.HasKey(x => new { x.WorkerId, x.RequestId }).HasName("pk_research_worker_deliveries");
        e.Property(x => x.WorkerId).HasColumnName("worker_id").HasMaxLength(128).UseCollation("C").ValueGeneratedNever();
        e.Property(x => x.RequestId).HasColumnName("request_id").HasMaxLength(128).UseCollation("C").ValueGeneratedNever();
        e.Property(x => x.AttemptId).HasColumnName("attempt_id");
        e.Property(x => x.FenceGeneration).HasColumnName("fence_generation");
        e.Property(x => x.Operation).HasColumnName("operation").HasMaxLength(32).UseCollation("C");
        e.Property(x => x.PayloadSha256).HasColumnName("payload_sha256").HasMaxLength(64).UseCollation("C");
        e.Property(x => x.Payload).HasColumnName("payload").HasColumnType("bytea");
        e.Property(x => x.ReceivedAtUtc).HasColumnName("received_at_utc");
        e.Property(x => x.OutputSequence).HasColumnName("output_sequence");
        e.Property(x => x.OutputBytes).HasColumnName("output_bytes");
        e.Property(x => x.Acknowledged).HasColumnName("acknowledged");
        e.Property(x => x.QecReportsJson).HasColumnName("qec_reports_json").HasColumnType("jsonb");
        e.HasIndex(x => new { x.AttemptId, x.OutputSequence }).IsUnique().HasFilter("output_sequence IS NOT NULL").HasDatabaseName("ux_research_worker_delivery_sequence");
        // One ordinary or uncertain terminal candidate, never a second competing one.
        e.HasIndex(x => x.AttemptId).IsUnique().HasFilter("operation IN ('result','reconciliationRequired')").HasDatabaseName("ux_research_worker_delivery_terminal");
        e.HasOne<ResearchExecutionWorker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_worker_delivery_worker");
        e.HasOne<ResearchExecutionAttempt>().WithMany().HasForeignKey(x => x.AttemptId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_research_worker_delivery_attempt");
    }
}
