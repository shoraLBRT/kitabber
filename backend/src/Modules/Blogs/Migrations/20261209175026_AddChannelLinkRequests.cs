using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Blogs.Migrations
{
    /// <inheritdoc />
    public partial class AddChannelLinkRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "channel_link_requests",
                schema: "blogs",
                columns: table => new
                {
                    subsite_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    channel = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    channel_title = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    channel_url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_link_requests", x => x.subsite_id);
                    table.ForeignKey(
                        name: "fk_channel_link_requests_subsites_subsite_id",
                        column: x => x.subsite_id,
                        principalSchema: "blogs",
                        principalTable: "subsites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_link_requests_code",
                schema: "blogs",
                table: "channel_link_requests",
                column: "code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_link_requests",
                schema: "blogs");
        }
    }
}
