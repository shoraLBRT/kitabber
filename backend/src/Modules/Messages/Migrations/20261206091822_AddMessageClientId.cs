using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Messages.Migrations
{
    /// <inheritdoc />
    public partial class AddMessageClientId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "client_id",
                schema: "messages",
                table: "messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_messages_sender_account_id_client_id",
                schema: "messages",
                table: "messages",
                columns: new[] { "sender_account_id", "client_id" },
                unique: true,
                filter: "client_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_messages_sender_account_id_client_id",
                schema: "messages",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "client_id",
                schema: "messages",
                table: "messages");
        }
    }
}
