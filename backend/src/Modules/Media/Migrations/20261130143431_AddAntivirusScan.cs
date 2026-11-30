using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Media.Migrations
{
    /// <inheritdoc />
    public partial class AddAntivirusScan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "scan",
                schema: "media",
                table: "media_files",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                // The files uploaded before the antivirus (ADR-0182) were never checked.
                defaultValue: "Unchecked");

            migrationBuilder.AddColumn<int>(
                name: "scan_attempts",
                schema: "media",
                table: "media_files",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "scanned_at",
                schema: "media",
                table: "media_files",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "threat",
                schema: "media",
                table: "media_files",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "scan",
                schema: "media",
                table: "media_files");

            migrationBuilder.DropColumn(
                name: "scan_attempts",
                schema: "media",
                table: "media_files");

            migrationBuilder.DropColumn(
                name: "scanned_at",
                schema: "media",
                table: "media_files");

            migrationBuilder.DropColumn(
                name: "threat",
                schema: "media",
                table: "media_files");
        }
    }
}
