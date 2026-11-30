using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ResearchWorkspacePersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "dataset_attachments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dataset_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "C"),
                    dataset_version = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "C"),
                    alias = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                    format = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dataset_attachments", x => x.id);
                    table.CheckConstraint("ck_dataset_attachments_alias", "alias ~ '^[a-z][a-z0-9_]{0,63}$'");
                    table.CheckConstraint("ck_dataset_attachments_dataset_id", "char_length(dataset_id) BETWEEN 1 AND 128\r\nAND dataset_id ~ '^[A-Za-z0-9_.:-]+$'");
                    table.CheckConstraint("ck_dataset_attachments_format", "format IN ('Csv', 'Parquet')");
                    table.CheckConstraint("ck_dataset_attachments_id", "id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_dataset_attachments_project", "project_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_dataset_attachments_version", "char_length(dataset_version) BETWEEN 1 AND 128\r\nAND dataset_version ~ '^[A-Za-z0-9_.:-]+$'\r\nAND dataset_version <> 'latest'");
                });

            migrationBuilder.CreateTable(
                name: "research_projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    normalized_name = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    template = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    current_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    current_revision_number = table.Column<long>(type: "bigint", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    deleted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_research_projects", x => x.id);
                    table.CheckConstraint("ck_research_projects_deleted_at", "deleted_at_utc IS NULL\r\nOR\r\n(\r\n    deleted_at_utc >= created_at_utc\r\n    AND deleted_at_utc <= updated_at_utc\r\n)");
                    table.CheckConstraint("ck_research_projects_id", "id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_research_projects_name", "char_length(name) BETWEEN 1 AND 80");
                    table.CheckConstraint("ck_research_projects_normalized_name", "char_length(normalized_name) > 0");
                    table.CheckConstraint("ck_research_projects_owner", "owner_user_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_research_projects_revision_number", "current_revision_number >= 0");
                    table.CheckConstraint("ck_research_projects_revision_state", "(\r\n    current_revision_number = 0\r\n    AND current_revision_id IS NULL\r\n)\r\nOR\r\n(\r\n    current_revision_number > 0\r\n    AND current_revision_id IS NOT NULL\r\n    AND current_revision_id <>\r\n        '00000000-0000-0000-0000-000000000000'::uuid\r\n)");
                    table.CheckConstraint("ck_research_projects_template", "template IN ('Blank', 'Momentum', 'Options')");
                    table.CheckConstraint("ck_research_projects_timestamps", "updated_at_utc >= created_at_utc");
                    table.CheckConstraint("ck_research_projects_version", "version >= 0");
                    table.CheckConstraint("ck_research_projects_version_revision", "version >= current_revision_number");
                    table.ForeignKey(
                        name: "FK_research_projects_utilisateurs_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "utilisateurs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "run_configurations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    normalized_name = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    entry_point_file_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "C"),
                    mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    environment_profile_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true, collation: "C"),
                    resource_profile_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true, collation: "C"),
                    parameters_json = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_run_configurations", x => x.id);
                    table.CheckConstraint("ck_run_configurations_entry_point", "char_length(entry_point_file_id) BETWEEN 1 AND 128\r\nAND entry_point_file_id ~ '^[A-Za-z0-9_.:-]+$'");
                    table.CheckConstraint("ck_run_configurations_environment_profile", "environment_profile_id IS NULL\r\nOR (\r\n    char_length(environment_profile_id)\r\n        BETWEEN 1 AND 128\r\n    AND environment_profile_id\r\n        ~ '^[A-Za-z0-9_.:-]+$'\r\n)");
                    table.CheckConstraint("ck_run_configurations_id", "id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_run_configurations_mode", "mode IN (\r\n    'Script',\r\n    'Research',\r\n    'Model',\r\n    'Backtest',\r\n    'Simulation'\r\n)");
                    table.CheckConstraint("ck_run_configurations_name", "char_length(name) BETWEEN 1 AND 80");
                    table.CheckConstraint("ck_run_configurations_normalized_name", "char_length(normalized_name) > 0");
                    table.CheckConstraint("ck_run_configurations_parameters_size", "octet_length(parameters_json) BETWEEN 2 AND 65536");
                    table.CheckConstraint("ck_run_configurations_project", "project_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_run_configurations_resource_profile", "resource_profile_id IS NULL\r\nOR (\r\n    char_length(resource_profile_id)\r\n        BETWEEN 1 AND 128\r\n    AND resource_profile_id\r\n        ~ '^[A-Za-z0-9_.:-]+$'\r\n)");
                    table.CheckConstraint("ck_run_configurations_timestamps", "updated_at_utc >= created_at_utc");
                    table.CheckConstraint("ck_run_configurations_version", "version >= 0");
                    table.ForeignKey(
                        name: "FK_run_configurations_research_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "research_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "source_archives",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    format_version = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    digest = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false, collation: "C"),
                    compressed_size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    uncompressed_size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    entry_count = table.Column<int>(type: "integer", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    content = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_source_archives", x => x.id);
                    table.UniqueConstraint("ak_source_archives_project_id", x => new { x.project_id, x.id });
                    table.CheckConstraint("ck_source_archives_compressed_size", "compressed_size_bytes BETWEEN 1 AND 8388608");
                    table.CheckConstraint("ck_source_archives_compression_ratio", "uncompressed_size_bytes::numeric\r\n<= compressed_size_bytes::numeric\r\n   * 100");
                    table.CheckConstraint("ck_source_archives_content_length", "octet_length(content) = compressed_size_bytes");
                    table.CheckConstraint("ck_source_archives_digest", "char_length(digest) = 71\r\nAND digest ~ '^sha256:[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_source_archives_entry_count", "entry_count BETWEEN 1 AND 512");
                    table.CheckConstraint("ck_source_archives_expanded_size", "uncompressed_size_bytes BETWEEN 1 AND 33554432");
                    table.CheckConstraint("ck_source_archives_format_version", "format_version = '1.0'");
                    table.CheckConstraint("ck_source_archives_id", "id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_source_archives_project", "project_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_source_archives_research_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "research_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "workspace_revisions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_number = table.Column<long>(type: "bigint", nullable: false),
                    source_archive_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspace_revisions", x => x.id);
                    table.UniqueConstraint("ak_workspace_revisions_project_id_number", x => new { x.project_id, x.id, x.revision_number });
                    table.CheckConstraint("ck_workspace_revisions_archive", "source_archive_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_workspace_revisions_id", "id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("ck_workspace_revisions_number", "revision_number >= 1");
                    table.CheckConstraint("ck_workspace_revisions_project", "project_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "FK_workspace_revisions_research_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "research_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_workspace_revisions_source_archives_project_id_source_archi~",
                        columns: x => new { x.project_id, x.source_archive_id },
                        principalTable: "source_archives",
                        principalColumns: new[] { "project_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_dataset_attachments_project_dataset_version",
                table: "dataset_attachments",
                columns: new[] { "project_id", "dataset_id", "dataset_version" });

            migrationBuilder.CreateIndex(
                name: "ux_dataset_attachments_project_alias",
                table: "dataset_attachments",
                columns: new[] { "project_id", "alias" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_research_projects_id_current_revision_id_current_revision_n~",
                table: "research_projects",
                columns: new[] { "id", "current_revision_id", "current_revision_number" });

            migrationBuilder.CreateIndex(
                name: "ix_research_projects_owner_updated",
                table: "research_projects",
                columns: new[] { "owner_user_id", "updated_at_utc", "id" },
                filter: "deleted_at_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_research_projects_owner_active_name",
                table: "research_projects",
                columns: new[] { "owner_user_id", "normalized_name" },
                unique: true,
                filter: "deleted_at_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_run_configurations_project_entry_point",
                table: "run_configurations",
                columns: new[] { "project_id", "entry_point_file_id" });

            migrationBuilder.CreateIndex(
                name: "ux_run_configurations_project_name",
                table: "run_configurations",
                columns: new[] { "project_id", "normalized_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_source_archives_project_created",
                table: "source_archives",
                columns: new[] { "project_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_source_archives_project_digest",
                table: "source_archives",
                columns: new[] { "project_id", "digest" });

            migrationBuilder.CreateIndex(
                name: "ix_workspace_revisions_project_archive",
                table: "workspace_revisions",
                columns: new[] { "project_id", "source_archive_id" });

            migrationBuilder.CreateIndex(
                name: "ux_workspace_revisions_project_number",
                table: "workspace_revisions",
                columns: new[] { "project_id", "revision_number" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_dataset_attachments_research_projects_project_id",
                table: "dataset_attachments",
                column: "project_id",
                principalTable: "research_projects",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_research_projects_workspace_revisions_id_current_revision_i~",
                table: "research_projects",
                columns: new[] { "id", "current_revision_id", "current_revision_number" },
                principalTable: "workspace_revisions",
                principalColumns: new[] { "project_id", "id", "revision_number" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_source_archives_research_projects_project_id",
                table: "source_archives");

            migrationBuilder.DropForeignKey(
                name: "FK_workspace_revisions_research_projects_project_id",
                table: "workspace_revisions");

            migrationBuilder.DropTable(
                name: "dataset_attachments");

            migrationBuilder.DropTable(
                name: "run_configurations");

            migrationBuilder.DropTable(
                name: "research_projects");

            migrationBuilder.DropTable(
                name: "workspace_revisions");

            migrationBuilder.DropTable(
                name: "source_archives");
        }
    }
}
