using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Blogs.Migrations
{
    /// <inheritdoc />
    public partial class AddBlogFreezing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "erased_at",
                schema: "blogs",
                table: "subsites",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "freeze_changed_at",
                schema: "blogs",
                table: "subsites",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "frozen_at",
                schema: "blogs",
                table: "subsites",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "erased_at",
                schema: "blogs",
                table: "subsites");

            migrationBuilder.DropColumn(
                name: "freeze_changed_at",
                schema: "blogs",
                table: "subsites");

            migrationBuilder.DropColumn(
                name: "frozen_at",
                schema: "blogs",
                table: "subsites");
        }
    }
}
