using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;
public partial class InteractiveAcademy : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        CREATE SCHEMA qd_education;
        CREATE TABLE qd_education.runs (
            id uuid PRIMARY KEY, owner_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
            mode text NOT NULL CHECK(mode IN ('daily','practice','review','video')),
            day_utc date, topic text NOT NULL, questions jsonb NOT NULL CHECK(jsonb_typeof(questions)='array'),
            created_at_utc timestamptz NOT NULL DEFAULT now(),
            CHECK ((mode='daily') = (day_utc IS NOT NULL))
        );
        CREATE UNIQUE INDEX ux_academy_daily ON qd_education.runs(owner_id,day_utc) WHERE mode='daily';
        CREATE INDEX ix_academy_runs_owner ON qd_education.runs(owner_id,created_at_utc DESC);
        CREATE TABLE qd_education.answers (
            run_id uuid NOT NULL REFERENCES qd_education.runs(id) ON DELETE CASCADE,
            ordinal int NOT NULL CHECK(ordinal BETWEEN 0 AND 19), response varchar(80) NOT NULL,
            correct boolean NOT NULL, answered_at_utc timestamptz NOT NULL DEFAULT now(),PRIMARY KEY(run_id,ordinal)
        );
        CREATE TABLE qd_education.activity (
            owner_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
            kind text NOT NULL CHECK(kind IN ('lesson','card')), item text NOT NULL,
            rating boolean NOT NULL, updated_at_utc timestamptz NOT NULL DEFAULT now(),PRIMARY KEY(owner_id,kind,item)
        );
        CREATE TABLE qd_education.episodes (
            id uuid PRIMARY KEY, owner_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
            episode text NOT NULL, exposure int NOT NULL CHECK(exposure IN (0,50,100)),
            result jsonb NOT NULL,created_at_utc timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_academy_episodes_owner ON qd_education.episodes(owner_id,created_at_utc DESC);
        """);
    protected override void Down(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM qd_education.runs) OR EXISTS(SELECT 1 FROM qd_education.activity) OR EXISTS(SELECT 1 FROM qd_education.episodes) THEN RAISE EXCEPTION 'Academy learning history exists; export and plan a forward migration.'; END IF; END $$;
        DROP TABLE qd_education.answers; DROP TABLE qd_education.runs; DROP TABLE qd_education.activity; DROP TABLE qd_education.episodes; DROP SCHEMA qd_education;
        """);
}
