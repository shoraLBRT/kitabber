using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Comments.Migrations
{
    /// <inheritdoc />
    public partial class AddCommentSourceLinkAndThreads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "source_published_at",
                schema: "comments",
                table: "comments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_url",
                schema: "comments",
                table: "comments",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "guest_threads",
                schema: "comments",
                columns: table => new
                {
                    group = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    copy_message = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    channel = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    channel_message = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guest_threads", x => new { x.group, x.copy_message });
                });

            migrationBuilder.CreateIndex(
                name: "ix_guest_threads_post",
                schema: "comments",
                table: "guest_threads",
                column: "post_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "guest_threads",
                schema: "comments");

            migrationBuilder.DropColumn(
                name: "source_published_at",
                schema: "comments",
                table: "comments");

            migrationBuilder.DropColumn(
                name: "source_url",
                schema: "comments",
                table: "comments");
        }
    }
}
