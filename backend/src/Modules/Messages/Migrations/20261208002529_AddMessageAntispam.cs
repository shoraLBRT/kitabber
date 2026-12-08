using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Messages.Migrations
{
    /// <inheritdoc />
    public partial class AddMessageAntispam : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "started_by_account_id",
                schema: "messages",
                table: "dialogs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sent_texts",
                schema: "messages",
                columns: table => new
                {
                    sender_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    recipient_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sent_texts", x => new { x.sender_account_id, x.fingerprint, x.recipient_account_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_dialogs_started_by_account_id_created_at",
                schema: "messages",
                table: "dialogs",
                columns: new[] { "started_by_account_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_sent_texts_at",
                schema: "messages",
                table: "sent_texts",
                column: "at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sent_texts",
                schema: "messages");

            migrationBuilder.DropIndex(
                name: "ix_dialogs_started_by_account_id_created_at",
                schema: "messages",
                table: "dialogs");

            migrationBuilder.DropColumn(
                name: "started_by_account_id",
                schema: "messages",
                table: "dialogs");
        }
    }
}
