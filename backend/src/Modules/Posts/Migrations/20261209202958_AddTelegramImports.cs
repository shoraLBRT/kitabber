using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "telegram_imports",
                schema: "posts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    blog_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    stop_reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    cursor = table.Column<int>(type: "integer", nullable: true),
                    newest = table.Column<int>(type: "integer", nullable: true),
                    request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    pending_page = table.Column<string>(type: "jsonb", nullable: true),
                    pending_next = table.Column<int>(type: "integer", nullable: true),
                    pending_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_imports", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "telegram_import_items",
                schema: "posts",
                columns: table => new
                {
                    import_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message = table.Column<int>(type: "integer", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    post_id = table.Column<Guid>(type: "uuid", nullable: true),
                    url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_import_items", x => new { x.import_id, x.message });
                    table.ForeignKey(
                        name: "fk_telegram_import_items_telegram_imports_import_id",
                        column: x => x.import_id,
                        principalSchema: "posts",
                        principalTable: "telegram_imports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_telegram_imports_account_id",
                schema: "posts",
                table: "telegram_imports",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_imports_channel_started_at",
                schema: "posts",
                table: "telegram_imports",
                columns: new[] { "channel", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_telegram_imports_request_id",
                schema: "posts",
                table: "telegram_imports",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ux_telegram_imports_running",
                schema: "posts",
                table: "telegram_imports",
                column: "channel",
                unique: true,
                filter: "status = 'Running'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "telegram_import_items",
                schema: "posts");

            migrationBuilder.DropTable(
                name: "telegram_imports",
                schema: "posts");
        }
    }
}
