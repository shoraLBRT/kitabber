using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Blogs.Migrations
{
    /// <inheritdoc />
    public partial class AddHiddenProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "hidden_profile",
                schema: "blogs",
                table: "subsites",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "show_posts_to_everyone",
                schema: "blogs",
                table: "subsites",
                type: "boolean",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "hidden_profile",
                schema: "blogs",
                table: "subsites");

            migrationBuilder.DropColumn(
                name: "show_posts_to_everyone",
                schema: "blogs",
                table: "subsites");
        }
    }
}
