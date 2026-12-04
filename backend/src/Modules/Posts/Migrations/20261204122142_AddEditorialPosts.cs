using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddEditorialPosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "editorial_at",
                schema: "posts",
                table: "posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "home_pinned_at",
                schema: "posts",
                table: "posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_posts_editorial_at",
                schema: "posts",
                table: "posts",
                column: "editorial_at",
                descending: new bool[0],
                filter: "editorial_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_posts_home_pinned_at",
                schema: "posts",
                table: "posts",
                column: "home_pinned_at",
                filter: "home_pinned_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_posts_editorial_at",
                schema: "posts",
                table: "posts");

            migrationBuilder.DropIndex(
                name: "ix_posts_home_pinned_at",
                schema: "posts",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "editorial_at",
                schema: "posts",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "home_pinned_at",
                schema: "posts",
                table: "posts");
        }
    }
}
