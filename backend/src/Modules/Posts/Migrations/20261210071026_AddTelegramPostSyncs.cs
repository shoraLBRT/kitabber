using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramPostSyncs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "telegram_post_syncs",
                schema: "posts",
                columns: table => new
                {
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    message = table.Column<int>(type: "integer", nullable: false),
                    album_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parts = table.Column<string>(type: "jsonb", nullable: false),
                    synced_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    offered_title = table.Column<string>(type: "text", nullable: true),
                    offered_body = table.Column<string>(type: "jsonb", nullable: true),
                    offered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    waiting_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_telegram_post_syncs", x => x.post_id);
                    table.ForeignKey(
                        name: "fk_telegram_post_syncs_posts_post_id",
                        column: x => x.post_id,
                        principalSchema: "posts",
                        principalTable: "posts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_telegram_post_syncs_account_id",
                schema: "posts",
                table: "telegram_post_syncs",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_post_syncs_channel_album_id",
                schema: "posts",
                table: "telegram_post_syncs",
                columns: new[] { "channel", "album_id" },
                unique: true,
                filter: "album_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_telegram_post_syncs_channel_message",
                schema: "posts",
                table: "telegram_post_syncs",
                columns: new[] { "channel", "message" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "telegram_post_syncs",
                schema: "posts");
        }
    }
}
