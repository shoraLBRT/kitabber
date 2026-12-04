using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Moderation.Migrations
{
    /// <inheritdoc />
    public partial class AddLegalBlockGround : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "authority",
                schema: "moderation",
                table: "sanctions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "document",
                schema: "moderation",
                table: "sanctions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "authority",
                schema: "moderation",
                table: "journal",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "document",
                schema: "moderation",
                table: "journal",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "authority",
                schema: "moderation",
                table: "sanctions");

            migrationBuilder.DropColumn(
                name: "document",
                schema: "moderation",
                table: "sanctions");

            migrationBuilder.DropColumn(
                name: "authority",
                schema: "moderation",
                table: "journal");

            migrationBuilder.DropColumn(
                name: "document",
                schema: "moderation",
                table: "journal");
        }
    }
}
