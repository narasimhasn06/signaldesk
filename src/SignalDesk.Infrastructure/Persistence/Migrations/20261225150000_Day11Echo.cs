using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SignalDesk.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Day11Echo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "paused_at",
                table: "workspaces",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "work_entry_id",
                table: "cost_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "echo_reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    period = table.Column<DateOnly>(type: "date", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    error = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_echo_reports", x => x.id);
                    table.ForeignKey(
                        name: "fk_echo_reports_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "echo_settings",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    standup_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    standup_at = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                    report_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    report_email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    auto_post_topics = table.Column<List<string>>(type: "text[]", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_echo_settings", x => x.workspace_id);
                    table.ForeignKey(
                        name: "fk_echo_settings_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "work_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    pack_id = table.Column<Guid>(type: "uuid", nullable: true),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    succeeded = table.Column<bool>(type: "boolean", nullable: false),
                    ai_calls = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_entries_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cost_entries_work_entry_id",
                table: "cost_entries",
                column: "work_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_echo_reports_workspace_id_kind_period",
                table: "echo_reports",
                columns: new[] { "workspace_id", "kind", "period" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_entries_workspace_id_started_at",
                table: "work_entries",
                columns: new[] { "workspace_id", "started_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "echo_reports");

            migrationBuilder.DropTable(
                name: "echo_settings");

            migrationBuilder.DropTable(
                name: "work_entries");

            migrationBuilder.DropIndex(
                name: "ix_cost_entries_work_entry_id",
                table: "cost_entries");

            migrationBuilder.DropColumn(
                name: "paused_at",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "work_entry_id",
                table: "cost_entries");
        }
    }
}
