using Microsoft.EntityFrameworkCore.Migrations;

namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations
{
    public partial class ResearchNativeSourceArchive : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint("ck_source_archives_format_version", "source_archives");
            migrationBuilder.AddCheckConstraint("ck_source_archives_format_version", "source_archives", "format_version IN ('1.0', '2.0')");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Do not downgrade while immutable native archives exist. PostgreSQL
            // validates the constraint and aborts the migration atomically.
            migrationBuilder.DropCheckConstraint("ck_source_archives_format_version", "source_archives");
            migrationBuilder.AddCheckConstraint("ck_source_archives_format_version", "source_archives", "format_version = '1.0'");
        }
    }
}
