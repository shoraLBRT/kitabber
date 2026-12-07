using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Media.Migrations
{
    /// <inheritdoc />
    public partial class AddPrivateImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "height",
                schema: "media",
                table: "media_files",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_private",
                schema: "media",
                table: "media_files",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "width",
                schema: "media",
                table: "media_files",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "height",
                schema: "media",
                table: "media_files");

            migrationBuilder.DropColumn(
                name: "is_private",
                schema: "media",
                table: "media_files");

            migrationBuilder.DropColumn(
                name: "width",
                schema: "media",
                table: "media_files");
        }
    }
}
