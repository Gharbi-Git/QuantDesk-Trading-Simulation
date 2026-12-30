using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ResearchBlueprintProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_research_projects_template",
                table: "research_projects");

            migrationBuilder.AddColumn<string>(
                name: "blueprint_version",
                table: "research_projects",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_research_projects_blueprint_version",
                table: "research_projects",
                sql: "(\r\n    blueprint_version IS NULL\r\n    AND template NOT IN (\r\n        'Exploratory',\r\n        'Modular',\r\n        'Experiment',\r\n        'Pipeline'\r\n    )\r\n)\r\nOR\r\n(\r\n    blueprint_version IS NOT NULL\r\n    AND blueprint_version = '1.0'\r\n    AND template IN (\r\n        'Blank',\r\n        'Exploratory',\r\n        'Modular',\r\n        'Experiment',\r\n        'Pipeline'\r\n    )\r\n)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_research_projects_template",
                table: "research_projects",
                sql: "template IN ('Blank', 'Momentum', 'Options', 'Exploratory', 'Modular', 'Experiment', 'Pipeline')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
    """
    DO $guard$
    BEGIN
        IF EXISTS (
            SELECT 1
            FROM research_projects
            WHERE blueprint_version IS NOT NULL
               OR template NOT IN (
                   'Blank',
                   'Momentum',
                   'Options'
               )
        ) THEN
            RAISE EXCEPTION
                'Cannot downgrade research blueprints while versioned projects exist.';
        END IF;
    END
    $guard$;
    """);
            migrationBuilder.DropCheckConstraint(
                name: "ck_research_projects_blueprint_version",
                table: "research_projects");

            migrationBuilder.DropCheckConstraint(
                name: "ck_research_projects_template",
                table: "research_projects");

            migrationBuilder.DropColumn(
                name: "blueprint_version",
                table: "research_projects");

            migrationBuilder.AddCheckConstraint(
                name: "ck_research_projects_template",
                table: "research_projects",
                sql: "template IN ('Blank', 'Momentum', 'Options')");
        }
    }
}
