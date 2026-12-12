using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

public partial class ResearchRecoveryAcceptance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint("ck_research_attempt_fence", "research_execution_attempts");
        migrationBuilder.AddCheckConstraint("ck_research_attempt_fence", "research_execution_attempts", "((NOT quarantined AND fence_generation = 1 AND fenced_at_utc IS NULL) OR (quarantined AND fence_generation = 2 AND fenced_at_utc IS NOT NULL AND fenced_at_utc >= claimed_at_utc)) AND (released_at_utc IS NULL OR ((NOT quarantined AND released_at_utc >= claimed_at_utc AND released_at_utc < lease_expires_at_utc) OR (quarantined AND released_at_utc >= fenced_at_utc AND released_at_utc >= lease_expires_at_utc)))");
        migrationBuilder.DropCheckConstraint("ck_research_worker_delivery", "research_worker_deliveries");
        migrationBuilder.AddCheckConstraint("ck_research_worker_delivery", "research_worker_deliveries", "fence_generation = 1 AND payload_sha256 ~ '^[0-9a-f]{64}$' AND octet_length(payload) BETWEEN 1 AND 25165824 AND ((operation = 'outputReport' AND output_sequence IS NOT NULL AND output_sequence BETWEEN 1 AND 4096 AND output_bytes BETWEEN 1 AND 16384 AND acknowledged AND qec_reports_json IS NULL) OR (operation IN ('result','reconciliationRequired') AND output_sequence IS NULL AND output_bytes = 0 AND ((operation = 'reconciliationRequired' AND acknowledged AND qec_reports_json IS NULL) OR (operation = 'result' AND acknowledged = (qec_reports_json IS NOT NULL)))) OR (operation IN ('stopAck','progress','recoverGrant') AND output_sequence IS NULL AND output_bytes = 0 AND acknowledged AND qec_reports_json IS NULL) OR (operation = 'recovered' AND output_sequence IS NULL AND output_bytes = 0 AND qec_reports_json IS NULL)) AND (qec_reports_json IS NULL OR (jsonb_typeof(qec_reports_json) = 'array' AND jsonb_array_length(qec_reports_json) BETWEEN 3 AND 4096))");
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DO $$ BEGIN IF EXISTS (SELECT 1 FROM research_worker_deliveries WHERE operation IN ('recoverGrant','recovered')) OR EXISTS (SELECT 1 FROM research_execution_attempts WHERE quarantined AND released_at_utc IS NOT NULL) THEN RAISE EXCEPTION 'Cannot discard recovery authority history'; END IF; END $$;");
        migrationBuilder.DropCheckConstraint("ck_research_worker_delivery", "research_worker_deliveries");
        migrationBuilder.AddCheckConstraint("ck_research_worker_delivery", "research_worker_deliveries", "fence_generation = 1 AND payload_sha256 ~ '^[0-9a-f]{64}$' AND octet_length(payload) BETWEEN 1 AND 25165824 AND ((operation = 'outputReport' AND output_sequence IS NOT NULL AND output_sequence BETWEEN 1 AND 4096 AND output_bytes BETWEEN 1 AND 16384 AND acknowledged AND qec_reports_json IS NULL) OR (operation IN ('result','reconciliationRequired') AND output_sequence IS NULL AND output_bytes = 0 AND ((operation = 'reconciliationRequired' AND acknowledged AND qec_reports_json IS NULL) OR (operation = 'result' AND acknowledged = (qec_reports_json IS NOT NULL)))) OR (operation IN ('stopAck','progress') AND output_sequence IS NULL AND output_bytes = 0 AND acknowledged AND qec_reports_json IS NULL)) AND (qec_reports_json IS NULL OR (jsonb_typeof(qec_reports_json) = 'array' AND jsonb_array_length(qec_reports_json) BETWEEN 3 AND 4096))");
        migrationBuilder.DropCheckConstraint("ck_research_attempt_fence", "research_execution_attempts");
        migrationBuilder.AddCheckConstraint("ck_research_attempt_fence", "research_execution_attempts", "((NOT quarantined AND fence_generation = 1 AND fenced_at_utc IS NULL) OR (quarantined AND fence_generation = 2 AND fenced_at_utc IS NOT NULL AND fenced_at_utc >= claimed_at_utc)) AND (released_at_utc IS NULL OR (NOT quarantined AND released_at_utc >= claimed_at_utc AND released_at_utc < lease_expires_at_utc))");
    }
}
