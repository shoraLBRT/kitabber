using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramImportComments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "comments_failure",
                schema: "posts",
                table: "telegram_imports",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "import_comments",
                schema: "posts",
                table: "telegram_imports",
                type: "boolean",
                nullable: false,
                // The comments are carried unless the author leaves them (ADR-0255); an import started before had no choice.
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "comments_failure",
                schema: "posts",
                table: "telegram_imports");

            migrationBuilder.DropColumn(
                name: "import_comments",
                schema: "posts",
                table: "telegram_imports");
        }
    }
}
