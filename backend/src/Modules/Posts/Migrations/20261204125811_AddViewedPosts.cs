using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddViewedPosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "viewed_posts",
                schema: "posts",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    viewed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_viewed_posts", x => new { x.account_id, x.post_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_viewed_posts_account_feed",
                schema: "posts",
                table: "viewed_posts",
                columns: new[] { "account_id", "viewed_at", "post_id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "ix_viewed_posts_viewed_at",
                schema: "posts",
                table: "viewed_posts",
                column: "viewed_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "viewed_posts",
                schema: "posts");
        }
    }
}
