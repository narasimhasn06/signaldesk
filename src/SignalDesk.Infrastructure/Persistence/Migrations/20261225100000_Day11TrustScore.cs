using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SignalDesk.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Day11TrustScore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "fact_sheet",
                table: "topics",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "trust",
                table: "topics",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "trust_breakdown",
                table: "topics",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<int>(
                name: "min_interest",
                table: "topic_settings",
                type: "integer",
                nullable: false,
                defaultValue: 50);

            migrationBuilder.AddColumn<int>(
                name: "min_trust",
                table: "topic_settings",
                type: "integer",
                nullable: false,
                defaultValue: 80);

            migrationBuilder.CreateTable(
                name: "topic_pages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    topic_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    read_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_topic_pages", x => x.id);
                    table.ForeignKey(
                        name: "fk_topic_pages_topics_topic_id",
                        column: x => x.topic_id,
                        principalTable: "topics",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_topic_pages_topic_id",
                table: "topic_pages",
                column: "topic_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "topic_pages");

            migrationBuilder.DropColumn(
                name: "fact_sheet",
                table: "topics");

            migrationBuilder.DropColumn(
                name: "trust",
                table: "topics");

            migrationBuilder.DropColumn(
                name: "trust_breakdown",
                table: "topics");

            migrationBuilder.DropColumn(
                name: "min_interest",
                table: "topic_settings");

            migrationBuilder.DropColumn(
                name: "min_trust",
                table: "topic_settings");
        }
    }
}
