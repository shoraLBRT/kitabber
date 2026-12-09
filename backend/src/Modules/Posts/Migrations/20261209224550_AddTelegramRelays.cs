using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramRelays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "telegram_relays",
                schema: "posts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    message = table.Column<int>(type: "integer", nullable: false),
                    album_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    blog_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    parts = table.Column<string>(type: "jsonb", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    post_id = table.Column<Guid>(type: "uuid", nullable: true),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_relays", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_telegram_relays_account_id",
                schema: "posts",
                table: "telegram_relays",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_relays_channel_album_id",
                schema: "posts",
                table: "telegram_relays",
                columns: new[] { "channel", "album_id" },
                unique: true,
                filter: "album_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_relays_channel_message",
                schema: "posts",
                table: "telegram_relays",
                columns: new[] { "channel", "message" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_telegram_relays_status_due_at",
                schema: "posts",
                table: "telegram_relays",
                columns: new[] { "status", "due_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "telegram_relays",
                schema: "posts");
        }
    }
}
