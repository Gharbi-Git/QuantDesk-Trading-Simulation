using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;
public partial class ProfessionalAssessments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        CREATE TABLE qd_education.assessments (
            id uuid PRIMARY KEY, owner_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
            event_id text NOT NULL, scenario jsonb NOT NULL CHECK(jsonb_typeof(scenario)='object'),
            answers jsonb NOT NULL CHECK(jsonb_typeof(answers)='array'),
            report jsonb CHECK(report IS NULL OR jsonb_typeof(report)='object'),
            created_at_utc timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_academy_assessments_owner ON qd_education.assessments(owner_id,created_at_utc DESC);
        CREATE INDEX ix_academy_assessments_event ON qd_education.assessments(owner_id,event_id,created_at_utc DESC);
        """);
    protected override void Down(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM qd_education.assessments) THEN RAISE EXCEPTION 'Assessment history exists; export before planning a migration.'; END IF; END $$;
        DROP TABLE qd_education.assessments;
        """);
}
