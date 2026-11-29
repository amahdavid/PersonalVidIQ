using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PersonalVidIQ.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMetadataVersionConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_confirmed_at_utc",
                table: "video_metadata_versions",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "thumbnail_hash_url",
                table: "video_metadata_versions",
                type: "text",
                nullable: true);

            // Existing rows: confirmed when captured, and any hash was taken from the stored URL.
            migrationBuilder.Sql("UPDATE video_metadata_versions SET last_confirmed_at_utc = captured_at_utc;");
            migrationBuilder.Sql("UPDATE video_metadata_versions SET thumbnail_hash_url = thumbnail_url WHERE thumbnail_hash IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "last_confirmed_at_utc",
                table: "video_metadata_versions");

            migrationBuilder.DropColumn(
                name: "thumbnail_hash_url",
                table: "video_metadata_versions");
        }
    }
}
