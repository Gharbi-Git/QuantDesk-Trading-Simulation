using Microsoft.EntityFrameworkCore.Migrations;

namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

public partial class AddUserAvatar : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "user_avatars",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                png = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_user_avatars", x => x.user_id);
                table.CheckConstraint("ck_user_avatars_png_size", "octet_length(png) BETWEEN 1 AND 393216");
                table.ForeignKey("FK_user_avatars_utilisateurs_user_id", x => x.user_id,
                    "utilisateurs", "id", onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("user_avatars");
}
