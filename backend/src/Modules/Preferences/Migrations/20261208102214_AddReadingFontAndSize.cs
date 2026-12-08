using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Preferences.Migrations
{
    /// <inheritdoc />
    public partial class AddReadingFontAndSize : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "reading_font",
                schema: "preferences",
                table: "account_preferences",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Sans");

            migrationBuilder.AddColumn<string>(
                name: "reading_size",
                schema: "preferences",
                table: "account_preferences",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Medium");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "reading_font",
                schema: "preferences",
                table: "account_preferences");

            migrationBuilder.DropColumn(
                name: "reading_size",
                schema: "preferences",
                table: "account_preferences");
        }
    }
}
