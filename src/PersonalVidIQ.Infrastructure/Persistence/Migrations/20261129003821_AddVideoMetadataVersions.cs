using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PersonalVidIQ.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVideoMetadataVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "video_metadata_versions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    video_id = table.Column<long>(type: "bigint", nullable: false),
                    title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    description_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    tags_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    thumbnail_url = table.Column<string>(type: "text", nullable: true),
                    thumbnail_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    thumbnail_etag = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    captured_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_video_metadata_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_video_metadata_versions_videos_video_id",
                        column: x => x.video_id,
                        principalTable: "videos",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_video_metadata_versions_video_id_captured_at_utc",
                table: "video_metadata_versions",
                columns: new[] { "video_id", "captured_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "video_metadata_versions");
        }
    }
}
