using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Moderation.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewHeld : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The items queued before the action «flag» (#540, ADR-0181) all hid their content.
            migrationBuilder.AddColumn<bool>(
                name: "held",
                schema: "moderation",
                table: "review_items",
                type: "boolean",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "held",
                schema: "moderation",
                table: "review_items");
        }
    }
}
