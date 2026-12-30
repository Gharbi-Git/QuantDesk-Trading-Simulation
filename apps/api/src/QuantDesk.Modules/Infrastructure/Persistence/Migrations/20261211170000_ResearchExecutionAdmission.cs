using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

public partial class ResearchExecutionAdmission : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint("ak_research_projects_id_owner", "research_projects", new[] { "id", "owner_user_id" });
        migrationBuilder.AddUniqueConstraint("ak_workspace_revisions_exact_source", "workspace_revisions", new[] { "project_id", "id", "revision_number", "source_archive_id" });
        migrationBuilder.CreateTable(
            name: "research_executions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                project_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision_number = table.Column<long>(type: "bigint", nullable: false),
                archive_id = table.Column<Guid>(type: "uuid", nullable: false),
                entry_point_file_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                entry_point_path = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                idempotency_key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                intent_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                specification_json = table.Column<string>(type: "jsonb", nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                state_revision = table.Column<long>(type: "bigint", nullable: false),
                submitted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                state_changed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                queue_deadline_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                stop_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                result_id = table.Column<Guid>(type: "uuid", nullable: true),
                completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                result_json = table.Column<string>(type: "jsonb", nullable: true),
                latest_event_sequence = table.Column<long>(type: "bigint", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_research_executions", x => x.id);
                table.CheckConstraint("ck_research_execution_state", "state IN ('QUEUED','CANCELLED','TIMED_OUT')");
                table.CheckConstraint("ck_research_execution_terminal", "(state = 'QUEUED' AND result_id IS NULL AND completed_at_utc IS NULL AND result_json IS NULL AND stop_reason IS NULL AND state_revision = 1 AND latest_event_sequence = 1) OR (state IN ('CANCELLED','TIMED_OUT') AND result_id IS NOT NULL AND completed_at_utc IS NOT NULL AND result_json IS NOT NULL AND stop_reason IS NOT NULL AND state_revision = 2 AND latest_event_sequence = 3)");
                table.CheckConstraint("ck_research_execution_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND revision_number >= 1 AND idempotency_key_hash ~ '^[0-9a-f]{64}$' AND intent_hash ~ '^[0-9a-f]{64}$'");
                table.CheckConstraint("ck_research_execution_stop", "(state = 'QUEUED' AND stop_reason IS NULL) OR (state = 'CANCELLED' AND stop_reason IS NOT NULL AND stop_reason = 'USER_CANCELLED') OR (state = 'TIMED_OUT' AND stop_reason IS NOT NULL AND stop_reason = 'DEADLINE_EXCEEDED')");
                table.CheckConstraint("ck_research_execution_deadline", "queue_deadline_utc > submitted_at_utc AND state_changed_at_utc >= submitted_at_utc");
                table.ForeignKey(name: "fk_research_execution_owner", column: x => x.owner_user_id, principalTable: "utilisateurs", principalColumn: "id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey(name: "fk_research_execution_project_owner", columns: x => new { x.project_id, x.owner_user_id }, principalTable: "research_projects", principalColumns: new[] { "id", "owner_user_id" }, onDelete: ReferentialAction.Restrict);
                table.ForeignKey(name: "fk_research_execution_revision", columns: x => new { x.project_id, x.revision_id, x.revision_number, x.archive_id }, principalTable: "workspace_revisions", principalColumns: new[] { "project_id", "id", "revision_number", "source_archive_id" }, onDelete: ReferentialAction.Restrict);
                table.ForeignKey(name: "fk_research_execution_archive", columns: x => new { x.project_id, x.archive_id }, principalTable: "source_archives", principalColumns: new[] { "project_id", "id" }, onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex(name: "ux_research_execution_owner_key", table: "research_executions", columns: new[] { "owner_user_id", "idempotency_key_hash" }, unique: true);
        migrationBuilder.CreateIndex(name: "ix_research_execution_queue", table: "research_executions", columns: new[] { "state", "queue_deadline_utc" });
        migrationBuilder.CreateIndex(name: "ix_research_execution_owner_time", table: "research_executions", columns: new[] { "owner_user_id", "submitted_at_utc" });
        migrationBuilder.CreateIndex(name: "ix_research_execution_project_time", table: "research_executions", columns: new[] { "project_id", "submitted_at_utc" });
        migrationBuilder.CreateIndex(name: "ix_research_execution_project_owner", table: "research_executions", columns: new[] { "project_id", "owner_user_id" });
        migrationBuilder.CreateIndex(name: "ix_research_execution_revision", table: "research_executions", columns: new[] { "project_id", "revision_id", "revision_number", "archive_id" });
        migrationBuilder.CreateIndex(name: "ix_research_execution_archive", table: "research_executions", columns: new[] { "project_id", "archive_id" });
        migrationBuilder.CreateIndex(name: "ux_research_execution_result", table: "research_executions", column: "result_id", unique: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Never silently discard researcher execution history.
        migrationBuilder.Sql("DO $guard$ BEGIN IF EXISTS (SELECT 1 FROM research_executions) THEN RAISE EXCEPTION 'Execution history must be preserved before downgrade'; END IF; END; $guard$;");
        migrationBuilder.DropTable("research_executions");
        migrationBuilder.DropUniqueConstraint("ak_workspace_revisions_exact_source", "workspace_revisions");
        migrationBuilder.DropUniqueConstraint("ak_research_projects_id_owner", "research_projects");
    }
}
