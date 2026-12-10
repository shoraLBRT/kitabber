using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramArchiveImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "source",
                schema: "posts",
                table: "telegram_imports",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Gateway");

            migrationBuilder.CreateTable(
                name: "telegram_archive_messages",
                schema: "posts",
                columns: table => new
                {
                    import_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message = table.Column<int>(type: "integer", nullable: false),
                    body = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_archive_messages", x => new { x.import_id, x.message });
                    table.ForeignKey(
                        name: "fk_telegram_archive_messages_telegram_imports_import_id",
                        column: x => x.import_id,
                        principalSchema: "posts",
                        principalTable: "telegram_imports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "telegram_archive_messages",
                schema: "posts");

            migrationBuilder.DropColumn(
                name: "source",
                schema: "posts",
                table: "telegram_imports");
        }
    }
}
