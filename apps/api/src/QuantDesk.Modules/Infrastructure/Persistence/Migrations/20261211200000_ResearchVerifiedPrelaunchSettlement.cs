using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

public partial class ResearchVerifiedPrelaunchSettlement : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(name: "released_at_utc", table: "research_execution_attempts", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<string>(name: "qec_reports_json", table: "research_worker_deliveries", type: "jsonb", nullable: true);
        migrationBuilder.DropCheckConstraint("ck_research_execution_state", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_state", "research_executions", "state IN ('QUEUED','PREPARING','STOPPING','RECONCILING','FINALIZING','FAILED','CANCELLED','TIMED_OUT')");
        migrationBuilder.DropCheckConstraint("ck_research_execution_terminal", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_terminal", "research_executions", "(state = 'QUEUED' AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND stop_reason IS NULL AND state_revision = 1 AND latest_event_sequence = 1) OR (state IN ('PREPARING','STOPPING','RECONCILING','FINALIZING') AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND state_revision >= 2 AND latest_event_sequence = state_revision) OR (state IN ('CANCELLED','TIMED_OUT') AND result_id IS NOT NULL AND completed_at_utc IS NOT NULL AND result_json IS NOT NULL AND stop_reason IS NOT NULL AND state_revision = 2 AND latest_event_sequence = 3) OR (state IN ('FAILED','CANCELLED','TIMED_OUT') AND result_id IS NOT NULL AND completed_at_utc IS NOT NULL AND result_json IS NOT NULL AND state_revision >= 4 AND latest_event_sequence = state_revision + 2)");
        migrationBuilder.DropCheckConstraint("ck_research_execution_stop", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_stop", "research_executions", "(state IN ('QUEUED','PREPARING') AND stop_reason IS NULL AND stop_requested_at_utc IS NULL) OR (state IN ('RECONCILING','FINALIZING','FAILED') AND stop_reason IS NULL AND stop_requested_at_utc IS NULL) OR (state IN ('STOPPING','RECONCILING','FINALIZING') AND stop_reason IS NOT NULL AND stop_reason IN ('USER_CANCELLED','DEADLINE_EXCEEDED','POLICY_REVOKED','RESOURCE_LIMIT','INFRASTRUCTURE_FAILURE') AND stop_requested_at_utc IS NOT NULL) OR (state = 'CANCELLED' AND stop_reason IS NOT NULL AND stop_reason = 'USER_CANCELLED' AND stop_requested_at_utc IS NOT NULL) OR (state = 'TIMED_OUT' AND stop_reason IS NOT NULL AND stop_reason = 'DEADLINE_EXCEEDED' AND stop_requested_at_utc IS NOT NULL) OR (state = 'FAILED' AND stop_reason IS NOT NULL AND stop_reason IN ('POLICY_REVOKED','RESOURCE_LIMIT','INFRASTRUCTURE_FAILURE') AND stop_requested_at_utc IS NOT NULL)");
        migrationBuilder.DropCheckConstraint("ck_research_attempt_fence", "research_execution_attempts");
        migrationBuilder.AddCheckConstraint("ck_research_attempt_fence", "research_execution_attempts", "((NOT quarantined AND fence_generation = 1 AND fenced_at_utc IS NULL) OR (quarantined AND fence_generation = 2 AND fenced_at_utc IS NOT NULL AND fenced_at_utc >= claimed_at_utc)) AND (released_at_utc IS NULL OR (NOT quarantined AND released_at_utc >= claimed_at_utc AND released_at_utc < lease_expires_at_utc))");
        migrationBuilder.DropCheckConstraint("ck_research_worker_delivery", "research_worker_deliveries");
        migrationBuilder.AddCheckConstraint("ck_research_worker_delivery", "research_worker_deliveries", "fence_generation = 1 AND payload_sha256 ~ '^[0-9a-f]{64}$' AND octet_length(payload) BETWEEN 1 AND 25165824 AND ((operation = 'outputReport' AND output_sequence IS NOT NULL AND output_sequence BETWEEN 1 AND 4096 AND output_bytes BETWEEN 1 AND 16384 AND acknowledged AND qec_reports_json IS NULL) OR (operation IN ('result','reconciliationRequired') AND output_sequence IS NULL AND output_bytes = 0 AND ((operation = 'reconciliationRequired' AND acknowledged AND qec_reports_json IS NULL) OR (operation = 'result' AND acknowledged = (qec_reports_json IS NOT NULL)))) OR (operation = 'stopAck' AND output_sequence IS NULL AND output_bytes = 0 AND acknowledged AND qec_reports_json IS NULL)) AND (qec_reports_json IS NULL OR (jsonb_typeof(qec_reports_json) = 'array' AND jsonb_array_length(qec_reports_json) BETWEEN 3 AND 4))");
        migrationBuilder.DropIndex("ux_research_attempt_owner", "research_execution_attempts");
        migrationBuilder.CreateIndex(name: "ux_research_attempt_owner", table: "research_execution_attempts", column: "owner_user_id", unique: true, filter: "released_at_utc IS NULL");
        migrationBuilder.DropIndex("ux_research_worker_delivery_terminal", "research_worker_deliveries");
        migrationBuilder.CreateIndex(name: "ux_research_worker_delivery_terminal", table: "research_worker_deliveries", column: "attempt_id", unique: true, filter: "operation IN ('result','reconciliationRequired')");
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DO $$ BEGIN IF EXISTS (SELECT 1 FROM research_execution_attempts WHERE released_at_utc IS NOT NULL) OR EXISTS (SELECT 1 FROM research_worker_deliveries WHERE qec_reports_json IS NOT NULL OR operation = 'stopAck') THEN RAISE EXCEPTION 'Cannot discard verified settlement history'; END IF; END $$;");
        migrationBuilder.DropCheckConstraint("ck_research_execution_state", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_state", "research_executions", "state IN ('QUEUED','PREPARING','STOPPING','RECONCILING','CANCELLED','TIMED_OUT')");
        migrationBuilder.DropCheckConstraint("ck_research_execution_terminal", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_terminal", "research_executions", "(state = 'QUEUED' AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND stop_reason IS NULL AND state_revision = 1 AND latest_event_sequence = 1) OR (state IN ('PREPARING','STOPPING','RECONCILING') AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND state_revision >= 2 AND latest_event_sequence = state_revision) OR (state IN ('CANCELLED','TIMED_OUT') AND result_id IS NOT NULL AND completed_at_utc IS NOT NULL AND result_json IS NOT NULL AND stop_reason IS NOT NULL AND state_revision = 2 AND latest_event_sequence = 3)");
        migrationBuilder.DropCheckConstraint("ck_research_execution_stop", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_stop", "research_executions", "(state IN ('QUEUED','PREPARING') AND stop_reason IS NULL AND stop_requested_at_utc IS NULL) OR (state = 'RECONCILING' AND stop_reason IS NULL AND stop_requested_at_utc IS NULL) OR (state IN ('STOPPING','RECONCILING') AND stop_reason IS NOT NULL AND stop_reason IN ('USER_CANCELLED','DEADLINE_EXCEEDED','POLICY_REVOKED','RESOURCE_LIMIT','INFRASTRUCTURE_FAILURE') AND stop_requested_at_utc IS NOT NULL) OR (state = 'CANCELLED' AND stop_reason IS NOT NULL AND stop_reason = 'USER_CANCELLED' AND stop_requested_at_utc IS NOT NULL) OR (state = 'TIMED_OUT' AND stop_reason IS NOT NULL AND stop_reason = 'DEADLINE_EXCEEDED' AND stop_requested_at_utc IS NOT NULL)");
        migrationBuilder.DropCheckConstraint("ck_research_attempt_fence", "research_execution_attempts");
        migrationBuilder.AddCheckConstraint("ck_research_attempt_fence", "research_execution_attempts", "(NOT quarantined AND fence_generation = 1 AND fenced_at_utc IS NULL) OR (quarantined AND fence_generation = 2 AND fenced_at_utc IS NOT NULL AND fenced_at_utc >= claimed_at_utc)");
        migrationBuilder.DropCheckConstraint("ck_research_worker_delivery", "research_worker_deliveries");
        migrationBuilder.AddCheckConstraint("ck_research_worker_delivery", "research_worker_deliveries", "fence_generation = 1 AND payload_sha256 ~ '^[0-9a-f]{64}$' AND octet_length(payload) BETWEEN 1 AND 25165824 AND ((operation = 'outputReport' AND output_sequence IS NOT NULL AND output_sequence BETWEEN 1 AND 4096 AND output_bytes BETWEEN 1 AND 16384 AND acknowledged) OR (operation IN ('result','reconciliationRequired') AND output_sequence IS NULL AND output_bytes = 0 AND acknowledged = (operation = 'reconciliationRequired')))");
        migrationBuilder.DropIndex("ux_research_attempt_owner", "research_execution_attempts");
        migrationBuilder.CreateIndex(name: "ux_research_attempt_owner", table: "research_execution_attempts", column: "owner_user_id", unique: true);
        migrationBuilder.DropIndex("ux_research_worker_delivery_terminal", "research_worker_deliveries");
        migrationBuilder.CreateIndex(name: "ux_research_worker_delivery_terminal", table: "research_worker_deliveries", column: "attempt_id", unique: true, filter: "output_sequence IS NULL");
        migrationBuilder.DropColumn("qec_reports_json", "research_worker_deliveries");
        migrationBuilder.DropColumn("released_at_utc", "research_execution_attempts");
    }
}
