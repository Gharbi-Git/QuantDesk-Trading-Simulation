using Microsoft.EntityFrameworkCore.Migrations;

namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations
{
    public partial class ResearchRunWorkingDirectory : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>("working_directory", "run_configurations",
                type: "text", nullable: false, defaultValue: "");
            migrationBuilder.AddCheckConstraint("ck_run_configurations_working_directory",
                "run_configurations", "octet_length(working_directory) <= 512");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint("ck_run_configurations_working_directory", "run_configurations");
            migrationBuilder.DropColumn("working_directory", "run_configurations");
        }
    }
}
