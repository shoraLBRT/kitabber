using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Comments.Migrations
{
    /// <inheritdoc />
    public partial class AddCommentModeration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "hidden_at",
                schema: "comments",
                table: "comments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "moderated_at",
                schema: "comments",
                table: "comments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "moderated_pinned_at",
                schema: "comments",
                table: "comments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "moderated_text",
                schema: "comments",
                table: "comments",
                type: "character varying(5000)",
                maxLength: 5000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "thread_hidden_at",
                schema: "comments",
                table: "comments",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "hidden_at",
                schema: "comments",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "moderated_at",
                schema: "comments",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "moderated_pinned_at",
                schema: "comments",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "moderated_text",
                schema: "comments",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "thread_hidden_at",
                schema: "comments",
                table: "comments");
        }
    }
}
