using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

public partial class ResearchCoordinatorFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(name: "stop_requested_at_utc", table: "research_executions", type: "timestamp with time zone", nullable: true);
        migrationBuilder.Sql("UPDATE research_executions SET stop_requested_at_utc = completed_at_utc WHERE stop_reason IS NOT NULL");
        migrationBuilder.AddUniqueConstraint("ak_research_executions_id_owner", "research_executions", new[] { "id", "owner_user_id" });
        migrationBuilder.DropCheckConstraint("ck_research_execution_state", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_state", "research_executions", "state IN ('QUEUED','PREPARING','STOPPING','RECONCILING','CANCELLED','TIMED_OUT')");
        migrationBuilder.DropCheckConstraint("ck_research_execution_terminal", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_terminal", "research_executions", "(state = 'QUEUED' AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND stop_reason IS NULL AND state_revision = 1 AND latest_event_sequence = 1) OR (state IN ('PREPARING','STOPPING','RECONCILING') AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND state_revision >= 2 AND latest_event_sequence = state_revision) OR (state IN ('CANCELLED','TIMED_OUT') AND result_id IS NOT NULL AND completed_at_utc IS NOT NULL AND result_json IS NOT NULL AND stop_reason IS NOT NULL AND state_revision = 2 AND latest_event_sequence = 3)");
        migrationBuilder.DropCheckConstraint("ck_research_execution_stop", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_stop", "research_executions", "(state IN ('QUEUED','PREPARING') AND stop_reason IS NULL AND stop_requested_at_utc IS NULL) OR (state = 'RECONCILING' AND stop_reason IS NULL AND stop_requested_at_utc IS NULL) OR (state IN ('STOPPING','RECONCILING') AND stop_reason IS NOT NULL AND stop_reason IN ('USER_CANCELLED','DEADLINE_EXCEEDED','POLICY_REVOKED','RESOURCE_LIMIT','INFRASTRUCTURE_FAILURE') AND stop_requested_at_utc IS NOT NULL) OR (state = 'CANCELLED' AND stop_reason IS NOT NULL AND stop_reason = 'USER_CANCELLED' AND stop_requested_at_utc IS NOT NULL) OR (state = 'TIMED_OUT' AND stop_reason IS NOT NULL AND stop_reason = 'DEADLINE_EXCEEDED' AND stop_requested_at_utc IS NOT NULL)");
        migrationBuilder.CreateTable(name: "research_execution_workers", columns: table => new
        {
            enabled = table.Column<bool>(type: "boolean", nullable: false),
            host_id = table.Column<string>(type: "character varying(128)", maxLength: 128, collation: "C", nullable: false),
            id = table.Column<string>(type: "character varying(128)", maxLength: 128, collation: "C", nullable: false),
            max_slots = table.Column<int>(type: "integer", nullable: false),
            token_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, collation: "C", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("pk_research_execution_workers", x => x.id);
            table.CheckConstraint("ck_research_worker_registration", "id ~ '^[A-Za-z0-9_.:-]{1,128}$' AND host_id ~ '^[A-Za-z0-9_.:-]{1,128}$' AND token_sha256 ~ '^[0-9a-f]{64}$' AND max_slots BETWEEN 1 AND 32");
        });
        migrationBuilder.CreateIndex(name: "ux_research_worker_host", table: "research_execution_workers", column: "host_id", unique: true);
        migrationBuilder.CreateIndex(name: "ux_research_worker_token", table: "research_execution_workers", column: "token_sha256", unique: true);
        migrationBuilder.CreateTable(name: "research_execution_attempts", columns: table => new
        {
            absolute_deadline_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            claimed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            cleanup_deadline_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            execution_id = table.Column<Guid>(type: "uuid", nullable: false),
            fence_generation = table.Column<long>(type: "bigint", nullable: false),
            fenced_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            id = table.Column<Guid>(type: "uuid", nullable: false),
            lease_expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
            preparation_deadline_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            quarantined = table.Column<bool>(type: "boolean", nullable: false),
            worker_id = table.Column<string>(type: "character varying(128)", maxLength: 128, collation: "C", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("pk_research_execution_attempts", x => x.id);
            table.CheckConstraint("ck_research_attempt_deadline", "preparation_deadline_utc > claimed_at_utc AND absolute_deadline_utc >= preparation_deadline_utc AND lease_expires_at_utc > claimed_at_utc AND (cleanup_deadline_utc IS NULL OR cleanup_deadline_utc >= claimed_at_utc)");
            table.CheckConstraint("ck_research_attempt_fence", "(NOT quarantined AND fence_generation = 1 AND fenced_at_utc IS NULL) OR (quarantined AND fence_generation = 2 AND fenced_at_utc IS NOT NULL AND fenced_at_utc >= claimed_at_utc)");
            table.ForeignKey(name: "fk_research_attempt_execution", columns: x => new { x.execution_id, x.owner_user_id }, principalTable: "research_executions", principalColumns: new[] { "id", "owner_user_id" }, onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "fk_research_attempt_worker", column: x => x.worker_id, principalTable: "research_execution_workers", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex(name: "ux_research_attempt_execution", table: "research_execution_attempts", column: "execution_id", unique: true);
        migrationBuilder.CreateIndex(name: "ux_research_attempt_owner", table: "research_execution_attempts", column: "owner_user_id", unique: true);
        migrationBuilder.CreateIndex(name: "ix_research_attempt_worker", table: "research_execution_attempts", column: "worker_id");
        migrationBuilder.CreateIndex(name: "ix_research_attempt_execution_owner", table: "research_execution_attempts", columns: new[] { "execution_id", "owner_user_id" });
        migrationBuilder.CreateTable(name: "research_worker_claim_receipts", columns: table => new
        {
            attempt_id = table.Column<Guid>(type: "uuid", nullable: true),
            intent_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, collation: "C", nullable: false),
            recorded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            request_id = table.Column<string>(type: "character varying(128)", maxLength: 128, collation: "C", nullable: false),
            worker_id = table.Column<string>(type: "character varying(128)", maxLength: 128, collation: "C", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("pk_research_worker_claim_receipts", x => new { x.worker_id, x.request_id });
            table.CheckConstraint("ck_research_claim_hash", "intent_hash ~ '^[0-9a-f]{64}$'");
            table.ForeignKey(name: "fk_research_claim_worker", column: x => x.worker_id, principalTable: "research_execution_workers", principalColumn: "id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "fk_research_claim_attempt", column: x => x.attempt_id, principalTable: "research_execution_attempts", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex(name: "ux_research_claim_attempt", table: "research_worker_claim_receipts", column: "attempt_id", unique: true);
        migrationBuilder.CreateTable(name: "research_worker_renewal_receipts", columns: table => new
        {
            attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
            directive = table.Column<string>(type: "character varying(16)", maxLength: 16, collation: "C", nullable: false),
            fence_generation = table.Column<long>(type: "bigint", nullable: false),
            lease_expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            request_id = table.Column<string>(type: "character varying(128)", maxLength: 128, collation: "C", nullable: false),
            worker_id = table.Column<string>(type: "character varying(128)", maxLength: 128, collation: "C", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("pk_research_worker_renewal_receipts", x => new { x.worker_id, x.request_id });
            table.CheckConstraint("ck_research_renewal_directive", "fence_generation = 1 AND directive IN ('RUN_ALLOWED','STOP_ONLY')");
            table.ForeignKey(name: "fk_research_renewal_worker", column: x => x.worker_id, principalTable: "research_execution_workers", principalColumn: "id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "fk_research_renewal_attempt", column: x => x.attempt_id, principalTable: "research_execution_attempts", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex(name: "ix_research_renewal_attempt", table: "research_worker_renewal_receipts", column: "attempt_id");
        migrationBuilder.CreateTable(name: "research_execution_events", columns: table => new
        {
            execution_id = table.Column<Guid>(type: "uuid", nullable: false),
            occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            payload_json = table.Column<string>(type: "jsonb", nullable: false),
            sequence = table.Column<long>(type: "bigint", nullable: false),
            type = table.Column<string>(type: "character varying(32)", maxLength: 32, collation: "C", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("pk_research_execution_events", x => new { x.execution_id, x.sequence });
            table.CheckConstraint("ck_research_event_sequence", "sequence > 0 AND type IN ('STATE_CHANGED','RESULT_AVAILABLE','EXECUTION_COMPLETED')");
            table.ForeignKey(name: "fk_research_event_execution", column: x => x.execution_id, principalTable: "research_executions", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.Sql("""
            INSERT INTO research_execution_events (execution_id, sequence, occurred_at_utc, type, payload_json)
            SELECT id, 1, submitted_at_utc, 'STATE_CHANGED', jsonb_build_object('state', 'QUEUED', 'stateRevision', 1) FROM research_executions;
            INSERT INTO research_execution_events (execution_id, sequence, occurred_at_utc, type, payload_json)
            SELECT id, 2, completed_at_utc, 'RESULT_AVAILABLE', jsonb_build_object('resultId', result_id) FROM research_executions WHERE completed_at_utc IS NOT NULL;
            INSERT INTO research_execution_events (execution_id, sequence, occurred_at_utc, type, payload_json)
            SELECT id, 3, completed_at_utc, 'EXECUTION_COMPLETED', jsonb_build_object('state', state, 'stateRevision', state_revision, 'resultId', result_id, 'completedAt', to_char(completed_at_utc AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"')) FROM research_executions WHERE completed_at_utc IS NOT NULL;
            """);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Do not discard coordinator authority or registered worker history.
        migrationBuilder.Sql("DO $guard$ BEGIN IF EXISTS (SELECT 1 FROM research_execution_attempts) OR EXISTS (SELECT 1 FROM research_execution_workers) THEN RAISE EXCEPTION 'Coordinator records must be preserved before downgrade'; END IF; END $guard$;");
        migrationBuilder.DropTable("research_execution_events");
        migrationBuilder.DropTable("research_worker_renewal_receipts");
        migrationBuilder.DropTable("research_worker_claim_receipts");
        migrationBuilder.DropTable("research_execution_attempts");
        migrationBuilder.DropTable("research_execution_workers");
        migrationBuilder.DropCheckConstraint("ck_research_execution_state", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_state", "research_executions", "state IN ('QUEUED','CANCELLED','TIMED_OUT')");
        migrationBuilder.DropCheckConstraint("ck_research_execution_terminal", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_terminal", "research_executions", "(state = 'QUEUED' AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND stop_reason IS NULL AND state_revision = 1 AND latest_event_sequence = 1) OR (state IN ('CANCELLED','TIMED_OUT') AND result_id IS NOT NULL AND completed_at_utc IS NOT NULL AND result_json IS NOT NULL AND stop_reason IS NOT NULL AND state_revision = 2 AND latest_event_sequence = 3)");
        migrationBuilder.DropCheckConstraint("ck_research_execution_stop", "research_executions");
        migrationBuilder.AddCheckConstraint("ck_research_execution_stop", "research_executions", "(state = 'QUEUED' AND stop_reason IS NULL) OR (state = 'CANCELLED' AND stop_reason IS NOT NULL AND stop_reason = 'USER_CANCELLED') OR (state = 'TIMED_OUT' AND stop_reason IS NOT NULL AND stop_reason = 'DEADLINE_EXCEEDED')");
        migrationBuilder.DropUniqueConstraint("ak_research_executions_id_owner", "research_executions");
        migrationBuilder.DropColumn("stop_requested_at_utc", "research_executions");
    }
}
