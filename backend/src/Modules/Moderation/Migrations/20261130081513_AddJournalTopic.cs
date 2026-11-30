using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Moderation.Migrations
{
    /// <inheritdoc />
    public partial class AddJournalTopic : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "topic_id",
                schema: "moderation",
                table: "journal",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_journal_topic_id_id",
                schema: "moderation",
                table: "journal",
                columns: new[] { "topic_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_journal_topic_id_id",
                schema: "moderation",
                table: "journal");

            migrationBuilder.DropColumn(
                name: "topic_id",
                schema: "moderation",
                table: "journal");
        }
    }
}
