using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddReplyPosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "reply_to_post_id",
                schema: "posts",
                table: "posts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_posts_reply_to_post_id_published_at",
                schema: "posts",
                table: "posts",
                columns: new[] { "reply_to_post_id", "published_at" },
                filter: "reply_to_post_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_posts_reply_to_post_id_published_at",
                schema: "posts",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "reply_to_post_id",
                schema: "posts",
                table: "posts");
        }
    }
}
