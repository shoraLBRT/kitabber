using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddModerationWarnings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "moderation_warned_at",
                schema: "posts",
                table: "posts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "moderation_warning",
                schema: "posts",
                table: "posts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_posts_moderation_warned_at",
                schema: "posts",
                table: "posts",
                column: "moderation_warned_at",
                descending: new bool[0],
                filter: "moderation_warned_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_posts_moderation_warned_at",
                schema: "posts",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "moderation_warned_at",
                schema: "posts",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "moderation_warning",
                schema: "posts",
                table: "posts");
        }
    }
}
