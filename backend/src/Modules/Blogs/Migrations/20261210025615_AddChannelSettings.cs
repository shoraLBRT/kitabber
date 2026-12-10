using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Blogs.Migrations
{
    /// <inheritdoc />
    public partial class AddChannelSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "filter_hashtag",
                schema: "blogs",
                table: "blog_channels",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "filter_kinds",
                schema: "blogs",
                table: "blog_channels",
                type: "integer",
                nullable: false,
                defaultValue: 31);

            migrationBuilder.AddColumn<int>(
                name: "filter_min_length",
                schema: "blogs",
                table: "blog_channels",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "topic_id",
                schema: "blogs",
                table: "blog_channels",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "filter_hashtag",
                schema: "blogs",
                table: "blog_channels");

            migrationBuilder.DropColumn(
                name: "filter_kinds",
                schema: "blogs",
                table: "blog_channels");

            migrationBuilder.DropColumn(
                name: "filter_min_length",
                schema: "blogs",
                table: "blog_channels");

            migrationBuilder.DropColumn(
                name: "topic_id",
                schema: "blogs",
                table: "blog_channels");
        }
    }
}
