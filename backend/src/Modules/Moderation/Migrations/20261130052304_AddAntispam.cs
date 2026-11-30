using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Platform.Modules.Moderation.Migrations
{
    /// <inheritdoc />
    public partial class AddAntispam : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "review_items",
                schema: "moderation",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    content_id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    excerpt = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    reasons = table.Column<List<string>>(type: "text[]", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_review_items", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "spam_fingerprints",
                schema: "moderation",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    author_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    content_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_spam_fingerprints", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "spam_list_entries",
                schema: "moderation",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    list = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    value = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    normalized = table.Column<string>(type: "character varying(264)", maxLength: 264, nullable: false),
                    added_by = table.Column<Guid>(type: "uuid", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_spam_list_entries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "spam_list_settings",
                schema: "moderation",
                columns: table => new
                {
                    list = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    changed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_spam_list_settings", x => x.list);
                });

            migrationBuilder.CreateIndex(
                name: "ix_review_items_content_kind_status_content_id",
                schema: "moderation",
                table: "review_items",
                columns: new[] { "content_kind", "status", "content_id" });

            migrationBuilder.CreateIndex(
                name: "ix_review_items_status_created_at",
                schema: "moderation",
                table: "review_items",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ux_review_items_content_pending",
                schema: "moderation",
                table: "review_items",
                columns: new[] { "content_kind", "content_id" },
                unique: true,
                filter: "status = 'pending'");

            migrationBuilder.CreateIndex(
                name: "ix_spam_fingerprints_at",
                schema: "moderation",
                table: "spam_fingerprints",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_spam_fingerprints_content_kind_content_id",
                schema: "moderation",
                table: "spam_fingerprints",
                columns: new[] { "content_kind", "content_id" });

            migrationBuilder.CreateIndex(
                name: "ix_spam_fingerprints_hash_at",
                schema: "moderation",
                table: "spam_fingerprints",
                columns: new[] { "hash", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_spam_list_entries_list_normalized",
                schema: "moderation",
                table: "spam_list_entries",
                columns: new[] { "list", "normalized" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "review_items",
                schema: "moderation");

            migrationBuilder.DropTable(
                name: "spam_fingerprints",
                schema: "moderation");

            migrationBuilder.DropTable(
                name: "spam_list_entries",
                schema: "moderation");

            migrationBuilder.DropTable(
                name: "spam_list_settings",
                schema: "moderation");
        }
    }
}
