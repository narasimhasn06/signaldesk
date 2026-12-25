using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SignalDesk.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Day12Metrics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "learn_weights",
                table: "topic_settings",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<List<int>>(
                name: "owner_weights",
                table: "topic_settings",
                type: "integer[]",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "public_at",
                table: "publications",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "follower_readings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    read_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    followers = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_follower_readings", x => x.id);
                    table.ForeignKey(
                        name: "fk_follower_readings_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "metric_readings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    publication_id = table.Column<Guid>(type: "uuid", nullable: false),
                    read_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    views = table.Column<long>(type: "bigint", nullable: true),
                    reach = table.Column<long>(type: "bigint", nullable: true),
                    likes = table.Column<long>(type: "bigint", nullable: true),
                    comments = table.Column<long>(type: "bigint", nullable: true),
                    shares = table.Column<long>(type: "bigint", nullable: true),
                    saves = table.Column<long>(type: "bigint", nullable: true),
                    by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_metric_readings", x => x.id);
                    table.ForeignKey(
                        name: "fk_metric_readings_publications_publication_id",
                        column: x => x.publication_id,
                        principalTable: "publications",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "metrics_state",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_read_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    notes = table.Column<List<string>>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_metrics_state", x => x.workspace_id);
                    table.ForeignKey(
                        name: "fk_metrics_state_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "weight_reviews",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    before = table.Column<List<int>>(type: "integer[]", nullable: false),
                    after = table.Column<List<int>>(type: "integer[]", nullable: false),
                    stories = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_weight_reviews", x => x.id);
                    table.ForeignKey(
                        name: "fk_weight_reviews_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_follower_readings_workspace_id_channel_read_at",
                table: "follower_readings",
                columns: new[] { "workspace_id", "channel", "read_at" });

            migrationBuilder.CreateIndex(
                name: "ix_metric_readings_publication_id_read_at",
                table: "metric_readings",
                columns: new[] { "publication_id", "read_at" });

            migrationBuilder.CreateIndex(
                name: "ix_metric_readings_workspace_id_read_at",
                table: "metric_readings",
                columns: new[] { "workspace_id", "read_at" });

            migrationBuilder.CreateIndex(
                name: "ix_weight_reviews_workspace_id_at",
                table: "weight_reviews",
                columns: new[] { "workspace_id", "at" });

            // Shorts already public count from the day they were uploaded.
            migrationBuilder.Sql("UPDATE publications SET public_at = created_at WHERE channel = 'YouTube' AND succeeded AND privacy = 'public'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "follower_readings");

            migrationBuilder.DropTable(
                name: "metric_readings");

            migrationBuilder.DropTable(
                name: "metrics_state");

            migrationBuilder.DropTable(
                name: "weight_reviews");

            migrationBuilder.DropColumn(
                name: "learn_weights",
                table: "topic_settings");

            migrationBuilder.DropColumn(
                name: "owner_weights",
                table: "topic_settings");

            migrationBuilder.DropColumn(
                name: "public_at",
                table: "publications");
        }
    }
}
