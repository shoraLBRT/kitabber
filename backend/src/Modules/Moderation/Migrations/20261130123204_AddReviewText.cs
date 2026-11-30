using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Moderation.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "text",
                schema: "moderation",
                table: "review_items",
                type: "text",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "text",
                schema: "moderation",
                table: "review_items");
        }
    }
}
