using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SignalDesk.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Day4Topics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<float[]>(
                name: "embedding",
                table: "news_items",
                type: "real[]",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "topic_settings",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    weight_recency = table.Column<int>(type: "integer", nullable: false),
                    weight_sources = table.Column<int>(type: "integer", nullable: false),
                    weight_depth = table.Column<int>(type: "integer", nullable: false),
                    weight_fit = table.Column<int>(type: "integer", nullable: false),
                    weight_novelty = table.Column<int>(type: "integer", nullable: false),
                    cards_per_build = table.Column<int>(type: "integer", nullable: false),
                    send_to_telegram = table.Column<bool>(type: "boolean", nullable: false),
                    focus_keywords = table.Column<List<string>>(type: "text[]", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_topic_settings", x => x.workspace_id);
                    table.ForeignKey(
                        name: "fk_topic_settings_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "topics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shift_id = table.Column<Guid>(type: "uuid", nullable: false),
                    built_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    rank = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    what_happened = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    why_it_matters = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    angle = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    score = table.Column<int>(type: "integer", nullable: false),
                    breakdown = table.Column<string>(type: "jsonb", nullable: false),
                    links = table.Column<List<string>>(type: "text[]", nullable: false),
                    source_names = table.Column<List<string>>(type: "text[]", nullable: false),
                    item_count = table.Column<int>(type: "integer", nullable: false),
                    newest_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    embedding = table.Column<float[]>(type: "real[]", nullable: true),
                    telegram_message_id = table.Column<long>(type: "bigint", nullable: true),
                    sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    decided_via = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    combined_into_id = table.Column<Guid>(type: "uuid", nullable: true),
                    combine_pending_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_topics", x => x.id);
                    table.ForeignKey(
                        name: "fk_topics_shifts_shift_id",
                        column: x => x.shift_id,
                        principalTable: "shifts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_topics_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "topic_sources",
                columns: table => new
                {
                    topic_id = table.Column<Guid>(type: "uuid", nullable: false),
                    news_item_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_topic_sources", x => new { x.topic_id, x.news_item_id });
                    table.ForeignKey(
                        name: "fk_topic_sources_news_items_news_item_id",
                        column: x => x.news_item_id,
                        principalTable: "news_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_topic_sources_topics_topic_id",
                        column: x => x.topic_id,
                        principalTable: "topics",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_topic_sources_news_item_id",
                table: "topic_sources",
                column: "news_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_topics_shift_id",
                table: "topics",
                column: "shift_id");

            migrationBuilder.CreateIndex(
                name: "ix_topics_workspace_id_built_at",
                table: "topics",
                columns: new[] { "workspace_id", "built_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "topic_settings");

            migrationBuilder.DropTable(
                name: "topic_sources");

            migrationBuilder.DropTable(
                name: "topics");

            migrationBuilder.DropColumn(
                name: "embedding",
                table: "news_items");
        }
    }
}
