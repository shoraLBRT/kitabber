using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Moderation.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewMailing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "first_sent_at",
                schema: "moderation",
                table: "review_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_sent_at",
                schema: "moderation",
                table: "review_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "recipients",
                schema: "moderation",
                table: "review_items",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "first_sent_at",
                schema: "moderation",
                table: "review_items");

            migrationBuilder.DropColumn(
                name: "last_sent_at",
                schema: "moderation",
                table: "review_items");

            migrationBuilder.DropColumn(
                name: "recipients",
                schema: "moderation",
                table: "review_items");
        }
    }
}
