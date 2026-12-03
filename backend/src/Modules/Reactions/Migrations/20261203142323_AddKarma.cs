using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Reactions.Migrations
{
    /// <inheritdoc />
    public partial class AddKarma : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "author_account_id",
                schema: "reactions",
                table: "ratings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "karma",
                schema: "reactions",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    value = table.Column<int>(type: "integer", nullable: false),
                    computed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_karma", x => x.account_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ratings_author",
                schema: "reactions",
                table: "ratings",
                column: "author_account_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "karma",
                schema: "reactions");

            migrationBuilder.DropIndex(
                name: "ix_ratings_author",
                schema: "reactions",
                table: "ratings");

            migrationBuilder.DropColumn(
                name: "author_account_id",
                schema: "reactions",
                table: "ratings");
        }
    }
}
