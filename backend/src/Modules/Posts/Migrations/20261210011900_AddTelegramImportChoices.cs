using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramImportChoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "copy_media",
                schema: "posts",
                table: "telegram_imports",
                type: "boolean",
                nullable: false,
                // Imports started before the choices copied their files.
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "include_reposts",
                schema: "posts",
                table: "telegram_imports",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "since",
                schema: "posts",
                table: "telegram_imports",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "copy_media",
                schema: "posts",
                table: "telegram_imports");

            migrationBuilder.DropColumn(
                name: "include_reposts",
                schema: "posts",
                table: "telegram_imports");

            migrationBuilder.DropColumn(
                name: "since",
                schema: "posts",
                table: "telegram_imports");
        }
    }
}
