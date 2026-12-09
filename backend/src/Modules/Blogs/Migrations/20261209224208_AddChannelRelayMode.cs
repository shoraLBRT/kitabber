using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Blogs.Migrations
{
    /// <inheritdoc />
    public partial class AddChannelRelayMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "relay_mode",
                schema: "blogs",
                table: "blog_channels",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Confirm");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "relay_mode",
                schema: "blogs",
                table: "blog_channels");
        }
    }
}
