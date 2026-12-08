using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Platform.Modules.Moderation.Migrations
{
    /// <inheritdoc />
    public partial class AddCommentSanctions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_sanctions_post_id_kind_holding",
                schema: "moderation",
                table: "sanctions");

            migrationBuilder.AddColumn<bool>(
                name: "by_topic_staff",
                schema: "moderation",
                table: "sanctions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "comment_id",
                schema: "moderation",
                table: "sanctions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "comment_id",
                schema: "moderation",
                table: "journal",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "comment_id",
                schema: "moderation",
                table: "appeals",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_sanctions_post_id_applied_at",
                schema: "moderation",
                table: "sanctions",
                columns: new[] { "post_id", "applied_at" },
                filter: "lifted_at IS NULL AND comment_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_sanctions_comment_id_kind_holding",
                schema: "moderation",
                table: "sanctions",
                columns: new[] { "comment_id", "kind" },
                unique: true,
                filter: "lifted_at IS NULL AND comment_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_sanctions_post_id_kind_holding",
                schema: "moderation",
                table: "sanctions",
                columns: new[] { "post_id", "kind" },
                unique: true,
                filter: "lifted_at IS NULL AND comment_id IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sanctions_post_id_applied_at",
                schema: "moderation",
                table: "sanctions");

            migrationBuilder.DropIndex(
                name: "ux_sanctions_comment_id_kind_holding",
                schema: "moderation",
                table: "sanctions");

            migrationBuilder.DropIndex(
                name: "ux_sanctions_post_id_kind_holding",
                schema: "moderation",
                table: "sanctions");

            migrationBuilder.DropColumn(
                name: "by_topic_staff",
                schema: "moderation",
                table: "sanctions");

            migrationBuilder.DropColumn(
                name: "comment_id",
                schema: "moderation",
                table: "sanctions");

            migrationBuilder.DropColumn(
                name: "comment_id",
                schema: "moderation",
                table: "journal");

            migrationBuilder.DropColumn(
                name: "comment_id",
                schema: "moderation",
                table: "appeals");

            migrationBuilder.CreateIndex(
                name: "ux_sanctions_post_id_kind_holding",
                schema: "moderation",
                table: "sanctions",
                columns: new[] { "post_id", "kind" },
                unique: true,
                filter: "lifted_at IS NULL");
        }
    }
}
