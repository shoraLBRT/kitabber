using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddPostCoAuthor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "co_author_account_id",
                schema: "posts",
                table: "posts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "co_author_account_id",
                schema: "posts",
                table: "post_versions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "co_author_invitations",
                schema: "posts",
                columns: table => new
                {
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invited_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_co_author_invitations", x => x.post_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_posts_co_author_feed",
                schema: "posts",
                table: "posts",
                columns: new[] { "co_author_account_id", "published_at", "id" },
                descending: new[] { false, true, true },
                filter: "co_author_account_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_co_author_invitations_account_id",
                schema: "posts",
                table: "co_author_invitations",
                column: "account_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "co_author_invitations",
                schema: "posts");

            migrationBuilder.DropIndex(
                name: "ix_posts_co_author_feed",
                schema: "posts",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "co_author_account_id",
                schema: "posts",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "co_author_account_id",
                schema: "posts",
                table: "post_versions");
        }
    }
}
