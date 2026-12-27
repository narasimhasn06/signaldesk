using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SignalDesk.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Day13Uploads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "pack_id",
                table: "scheduled_posts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<DateTime>(
                name: "publish_at",
                table: "scheduled_posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "upload_id",
                table: "scheduled_posts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "pack_id",
                table: "publications",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "upload_id",
                table: "publications",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "uploads",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    content_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    video_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ready = table.Column<bool>(type: "boolean", nullable: false),
                    bytes = table.Column<long>(type: "bigint", nullable: false),
                    duration_seconds = table.Column<double>(type: "double precision", nullable: false),
                    width = table.Column<int>(type: "integer", nullable: false),
                    height = table.Column<int>(type: "integer", nullable: false),
                    thumbnail_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    to_you_tube = table.Column<bool>(type: "boolean", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "text", nullable: false),
                    tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    playlist_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    playlist_title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    category_id = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    made_for_kids = table.Column<bool>(type: "boolean", nullable: false),
                    privacy = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ai_content = table.Column<bool>(type: "boolean", nullable: true),
                    to_instagram = table.Column<bool>(type: "boolean", nullable: false),
                    caption = table.Column<string>(type: "text", nullable: false),
                    share_to_feed = table.Column<bool>(type: "boolean", nullable: false),
                    pinned_comment = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    approved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    approved_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_uploads", x => x.id);
                    table.ForeignKey(
                        name: "fk_uploads_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_scheduled_posts_upload_id_channel",
                table: "scheduled_posts",
                columns: new[] { "upload_id", "channel" },
                unique: true,
                filter: "upload_id IS NOT NULL AND status IN ('Scheduled', 'Publishing')");

            migrationBuilder.CreateIndex(
                name: "ix_publications_upload_id",
                table: "publications",
                column: "upload_id");

            migrationBuilder.CreateIndex(
                name: "ix_uploads_workspace_id_created_at",
                table: "uploads",
                columns: new[] { "workspace_id", "created_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_publications_uploads_upload_id",
                table: "publications",
                column: "upload_id",
                principalTable: "uploads",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_scheduled_posts_uploads_upload_id",
                table: "scheduled_posts",
                column: "upload_id",
                principalTable: "uploads",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_publications_uploads_upload_id",
                table: "publications");

            migrationBuilder.DropForeignKey(
                name: "fk_scheduled_posts_uploads_upload_id",
                table: "scheduled_posts");

            migrationBuilder.DropTable(
                name: "uploads");

            migrationBuilder.DropIndex(
                name: "ix_scheduled_posts_upload_id_channel",
                table: "scheduled_posts");

            migrationBuilder.DropIndex(
                name: "ix_publications_upload_id",
                table: "publications");

            migrationBuilder.DropColumn(
                name: "publish_at",
                table: "scheduled_posts");

            migrationBuilder.DropColumn(
                name: "upload_id",
                table: "scheduled_posts");

            migrationBuilder.DropColumn(
                name: "upload_id",
                table: "publications");

            migrationBuilder.AlterColumn<Guid>(
                name: "pack_id",
                table: "scheduled_posts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "pack_id",
                table: "publications",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
