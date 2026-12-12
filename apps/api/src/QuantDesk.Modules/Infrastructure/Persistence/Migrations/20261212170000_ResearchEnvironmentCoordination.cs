using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

public partial class ResearchEnvironmentCoordination : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE research_environment_identities (
                digest varchar(71) COLLATE "C" NOT NULL,
                environment_id varchar(128) COLLATE "C" NOT NULL,
                version varchar(128) COLLATE "C" NOT NULL,
                profile_id varchar(128) COLLATE "C" NOT NULL,
                python_version varchar(64) COLLATE "C" NOT NULL,
                runtime_image_id varchar(71) COLLATE "C" NOT NULL,
                recorded_at_utc timestamptz NOT NULL,
                CONSTRAINT pk_research_environment_identities PRIMARY KEY (digest),
                CONSTRAINT ck_research_environment_identity CHECK (digest ~ '^sha256:[0-9a-f]{64}$' AND runtime_image_id ~ '^sha256:[0-9a-f]{64}$')
            );
            CREATE UNIQUE INDEX ux_research_environment_version ON research_environment_identities(environment_id, version);
            CREATE TABLE research_environment_preflights (
                worker_id varchar(128) COLLATE "C" NOT NULL,
                claim_id varchar(128) COLLATE "C" NOT NULL,
                digest varchar(71) COLLATE "C" NOT NULL,
                payload_hash varchar(64) COLLATE "C" NOT NULL,
                decision varchar(16) COLLATE "C" NOT NULL,
                recorded_at_utc timestamptz NOT NULL,
                is_current boolean NOT NULL,
                CONSTRAINT pk_research_environment_preflights PRIMARY KEY (worker_id, claim_id),
                CONSTRAINT ck_research_environment_preflight CHECK (payload_hash ~ '^[0-9a-f]{64}$' AND decision IN ('READY','PREPARE','WAIT')),
                CONSTRAINT fk_research_environment_worker FOREIGN KEY (worker_id) REFERENCES research_execution_workers(id) ON DELETE RESTRICT,
                CONSTRAINT fk_research_environment_identity FOREIGN KEY (digest) REFERENCES research_environment_identities(digest) ON DELETE RESTRICT
            );
            CREATE UNIQUE INDEX ux_research_environment_current ON research_environment_preflights(worker_id) WHERE is_current;
            CREATE INDEX ix_research_environment_digest ON research_environment_preflights(digest);
            """);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN IF EXISTS (SELECT 1 FROM research_environment_preflights) OR EXISTS (SELECT 1 FROM research_environment_identities)
                THEN RAISE EXCEPTION 'Cannot discard environment authority history'; END IF; END $$;
            DROP TABLE research_environment_preflights;
            DROP TABLE research_environment_identities;
            """);
    }
}
