using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Posts.Migrations
{
    /// <inheritdoc />
    public partial class AddPostCoverAndCommentPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "comment_policy",
                schema: "posts",
                table: "posts",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Everyone");

            migrationBuilder.AddColumn<Guid>(
                name: "cover_media_id",
                schema: "posts",
                table: "posts",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "comment_policy",
                schema: "posts",
                table: "posts");

            migrationBuilder.DropColumn(
                name: "cover_media_id",
                schema: "posts",
                table: "posts");
        }
    }
}
