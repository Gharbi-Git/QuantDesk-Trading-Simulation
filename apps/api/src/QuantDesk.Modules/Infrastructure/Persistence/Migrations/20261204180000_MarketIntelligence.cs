using Microsoft.EntityFrameworkCore.Migrations;

namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

public partial class MarketIntelligence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA qd_market;
        CREATE TABLE qd_market.feed_cache (
            feed_key varchar(100) PRIMARY KEY,
            attempt_id uuid NOT NULL,
            last_attempt_utc timestamptz NOT NULL,
            last_success_utc timestamptz,
            status varchar(24) NOT NULL CHECK (status IN ('Refreshing','Ready','Unavailable')),
            payload jsonb,
            CHECK ((payload IS NULL) = (last_success_utc IS NULL))
        );
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM qd_market.feed_cache WHERE payload IS NOT NULL) THEN
                RAISE EXCEPTION 'Market cache contains data; export or review before reverting.';
            END IF;
        END $$;
        DROP TABLE qd_market.feed_cache;
        DROP SCHEMA qd_market;
        """);
}
