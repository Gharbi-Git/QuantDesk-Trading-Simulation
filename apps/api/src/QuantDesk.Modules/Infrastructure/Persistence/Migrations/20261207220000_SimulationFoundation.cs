using Microsoft.EntityFrameworkCore.Migrations;

namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

// Explicit SQL repository; no changes to the tracked EF model or existing financial tables.
public partial class SimulationFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        CREATE SCHEMA qd_simulation;
        CREATE TABLE qd_simulation.sessions (
            id uuid PRIMARY KEY,
            host_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE RESTRICT,
            case_id varchar(32) NOT NULL CHECK(case_id IN ('directional','inventory','execution')),
            mode varchar(8) NOT NULL CHECK(mode IN ('Solo','Shared')),
            state varchar(12) NOT NULL CHECK(state IN ('Waiting','Running','Paused','Completed')),
            version bigint NOT NULL CHECK(version>=0),
            snapshot jsonb NOT NULL CHECK(jsonb_typeof(snapshot)='object'),
            created_at_utc timestamptz NOT NULL DEFAULT now(),
            updated_at_utc timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_simulation_host_active ON qd_simulation.sessions(host_id) WHERE state<>'Completed';
        CREATE TABLE qd_simulation.members (
            session_id uuid NOT NULL REFERENCES qd_simulation.sessions(id) ON DELETE CASCADE,
            user_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE RESTRICT,
            PRIMARY KEY(session_id,user_id)
        );
        CREATE INDEX ix_simulation_members_user ON qd_simulation.members(user_id,session_id);
        CREATE TABLE qd_simulation.commands (
            session_id uuid NOT NULL,
            user_id uuid NOT NULL,
            request_id uuid NOT NULL,
            version bigint NOT NULL CHECK(version>0),
            payload text NOT NULL,
            recorded_at_utc timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY(session_id,user_id,request_id),
            UNIQUE(session_id,version),
            FOREIGN KEY(session_id,user_id) REFERENCES qd_simulation.members(session_id,user_id) ON DELETE CASCADE
        );
        """);
    protected override void Down(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM qd_simulation.sessions) THEN RAISE EXCEPTION 'Simulation history exists; export and plan a forward migration.'; END IF;
        END $$;
        DROP TABLE qd_simulation.commands;
        DROP TABLE qd_simulation.members;
        DROP TABLE qd_simulation.sessions;
        DROP SCHEMA qd_simulation;
        """);
}
