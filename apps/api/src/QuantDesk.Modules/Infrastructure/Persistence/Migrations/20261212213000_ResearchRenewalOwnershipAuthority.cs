using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

public partial class ResearchRenewalOwnershipAuthority : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ownership_expires_at_utc",
            table: "research_worker_renewal_receipts",
            type: "timestamp with time zone",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN IF EXISTS (SELECT 1 FROM research_worker_renewal_receipts WHERE ownership_expires_at_utc IS NOT NULL)
                THEN RAISE EXCEPTION 'Cannot discard recorded ownership authority'; END IF; END $$;
            """);
        migrationBuilder.DropColumn(name: "ownership_expires_at_utc", table: "research_worker_renewal_receipts");
    }
}
