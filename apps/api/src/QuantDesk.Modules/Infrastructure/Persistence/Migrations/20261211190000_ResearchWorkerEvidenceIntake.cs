using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

public partial class ResearchWorkerEvidenceIntake : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "research_worker_deliveries", columns: table => new
        {
            worker_id = table.Column<string>(type: "character varying(128)", maxLength: 128, collation: "C", nullable: false),
            request_id = table.Column<string>(type: "character varying(128)", maxLength: 128, collation: "C", nullable: false),
            attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
            fence_generation = table.Column<long>(type: "bigint", nullable: false),
            operation = table.Column<string>(type: "character varying(32)", maxLength: 32, collation: "C", nullable: false),
            payload_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, collation: "C", nullable: false),
            payload = table.Column<byte[]>(type: "bytea", nullable: false),
            received_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            output_sequence = table.Column<long>(type: "bigint", nullable: true),
            output_bytes = table.Column<int>(type: "integer", nullable: false),
            acknowledged = table.Column<bool>(type: "boolean", nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("pk_research_worker_deliveries", x => new { x.worker_id, x.request_id });
            table.CheckConstraint("ck_research_worker_delivery", "fence_generation = 1 AND payload_sha256 ~ '^[0-9a-f]{64}$' AND octet_length(payload) BETWEEN 1 AND 25165824 AND ((operation = 'outputReport' AND output_sequence IS NOT NULL AND output_sequence BETWEEN 1 AND 4096 AND output_bytes BETWEEN 1 AND 16384 AND acknowledged) OR (operation IN ('result','reconciliationRequired') AND output_sequence IS NULL AND output_bytes = 0 AND acknowledged = (operation = 'reconciliationRequired')))");
            table.ForeignKey(name: "fk_research_worker_delivery_worker", column: x => x.worker_id, principalTable: "research_execution_workers", principalColumn: "id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "fk_research_worker_delivery_attempt", column: x => x.attempt_id, principalTable: "research_execution_attempts", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex(name: "ux_research_worker_delivery_sequence", table: "research_worker_deliveries", columns: new[] { "attempt_id", "output_sequence" }, unique: true, filter: "output_sequence IS NOT NULL");
        migrationBuilder.CreateIndex(name: "ux_research_worker_delivery_terminal", table: "research_worker_deliveries", column: "attempt_id", unique: true, filter: "output_sequence IS NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Never silently discard durable evidence. The downgrade may only run
        // when no worker deliveries have been recorded.
        migrationBuilder.Sql("DO $$ BEGIN IF EXISTS (SELECT 1 FROM research_worker_deliveries) THEN RAISE EXCEPTION 'Cannot discard recorded worker evidence'; END IF; END $$;");
        migrationBuilder.DropTable("research_worker_deliveries");
    }
}
