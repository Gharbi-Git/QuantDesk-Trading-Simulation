using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;
public partial class HistoricalMissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        CREATE TABLE qd_education.missions (
            id uuid PRIMARY KEY, owner_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
            scenario jsonb NOT NULL CHECK(jsonb_typeof(scenario)='object'),
            report jsonb CHECK(report IS NULL OR jsonb_typeof(report)='object'),
            created_at_utc timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_academy_missions_owner ON qd_education.missions(owner_id,created_at_utc DESC);
        """);
    protected override void Down(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM qd_education.missions) THEN RAISE EXCEPTION 'Historical mission history exists; export before planning a migration.'; END IF; END $$;
        DROP TABLE qd_education.missions;
        """);
}
