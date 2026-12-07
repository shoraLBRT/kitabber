using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Notifications.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationMails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "mail_states",
                schema: "notifications",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_instant_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_digest_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_mail_states", x => x.account_id);
                });

            migrationBuilder.CreateTable(
                name: "waiting_mails",
                schema: "notifications",
                columns: table => new
                {
                    notification_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_waiting_mails", x => x.notification_id);
                    table.ForeignKey(
                        name: "fk_waiting_mails_notifications_notification_id",
                        column: x => x.notification_id,
                        principalSchema: "notifications",
                        principalTable: "notifications",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_choices_event_channel_account_id",
                schema: "notifications",
                table: "channel_choices",
                columns: new[] { "event", "channel", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_waiting_mails_account_id_created_at",
                schema: "notifications",
                table: "waiting_mails",
                columns: new[] { "account_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "mail_states",
                schema: "notifications");

            migrationBuilder.DropTable(
                name: "waiting_mails",
                schema: "notifications");

            migrationBuilder.DropIndex(
                name: "ix_channel_choices_event_channel_account_id",
                schema: "notifications",
                table: "channel_choices");
        }
    }
}
