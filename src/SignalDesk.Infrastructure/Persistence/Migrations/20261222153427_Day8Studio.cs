using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SignalDesk.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Day8Studio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "video_approved_at",
                table: "content_packs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "video_approved_by",
                table: "content_packs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "video_approved_via",
                table: "content_packs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "video_composition_id",
                table: "content_packs",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "video_approved_at",
                table: "content_packs");

            migrationBuilder.DropColumn(
                name: "video_approved_by",
                table: "content_packs");

            migrationBuilder.DropColumn(
                name: "video_approved_via",
                table: "content_packs");

            migrationBuilder.DropColumn(
                name: "video_composition_id",
                table: "content_packs");
        }
    }
}
