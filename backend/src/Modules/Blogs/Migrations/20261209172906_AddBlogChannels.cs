using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Blogs.Migrations
{
    /// <inheritdoc />
    public partial class AddBlogChannels : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "blog_channels",
                schema: "blogs",
                columns: table => new
                {
                    channel = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    subsite_id = table.Column<Guid>(type: "uuid", nullable: false),
                    discussion_group = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_blog_channels", x => x.channel);
                    table.ForeignKey(
                        name: "fk_blog_channels_subsites_subsite_id",
                        column: x => x.subsite_id,
                        principalSchema: "blogs",
                        principalTable: "subsites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_blog_channels_subsite_id",
                schema: "blogs",
                table: "blog_channels",
                column: "subsite_id");

            migrationBuilder.CreateIndex(
                name: "ux_blog_channels_discussion_group",
                schema: "blogs",
                table: "blog_channels",
                column: "discussion_group",
                unique: true,
                filter: "discussion_group IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "blog_channels",
                schema: "blogs");
        }
    }
}
