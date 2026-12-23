using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SignalDesk.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Day9YouTubeExtras : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "playlist_id",
                table: "publications",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "thumbnail_set",
                table: "publications",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "you_tube_playlist_id",
                table: "content_settings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "you_tube_playlist_title",
                table: "content_settings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "playlist_id", table: "publications");
            migrationBuilder.DropColumn(name: "thumbnail_set", table: "publications");
            migrationBuilder.DropColumn(name: "you_tube_playlist_id", table: "content_settings");
            migrationBuilder.DropColumn(name: "you_tube_playlist_title", table: "content_settings");
        }
    }
}
