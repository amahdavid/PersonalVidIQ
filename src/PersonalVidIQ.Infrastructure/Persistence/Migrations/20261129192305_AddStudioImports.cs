using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PersonalVidIQ.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStudioImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "studio_imports",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    channel_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    video_id = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    impressions = table.Column<double>(type: "double precision", nullable: true),
                    ctr_percent = table.Column<double>(type: "double precision", nullable: true),
                    views = table.Column<long>(type: "bigint", nullable: true),
                    watch_hours = table.Column<double>(type: "double precision", nullable: true),
                    subscribers = table.Column<long>(type: "bigint", nullable: true),
                    range_start = table.Column<DateOnly>(type: "date", nullable: false),
                    range_end = table.Column<DateOnly>(type: "date", nullable: false),
                    imported_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    source_file_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_studio_imports", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_studio_imports_channel_id_video_id_range_start_range_end",
                table: "studio_imports",
                columns: new[] { "channel_id", "video_id", "range_start", "range_end" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "studio_imports");
        }
    }
}
