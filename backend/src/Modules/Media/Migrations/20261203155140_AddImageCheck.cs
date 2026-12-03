using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Media.Migrations
{
    /// <inheritdoc />
    public partial class AddImageCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "image_check",
                schema: "media",
                table: "media_files",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "image_checked_at",
                schema: "media",
                table: "media_files",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "risk_score",
                schema: "media",
                table: "media_files",
                type: "double precision",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "image_check",
                schema: "media",
                table: "media_files");

            migrationBuilder.DropColumn(
                name: "image_checked_at",
                schema: "media",
                table: "media_files");

            migrationBuilder.DropColumn(
                name: "risk_score",
                schema: "media",
                table: "media_files");
        }
    }
}
