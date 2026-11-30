using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Platform.Modules.Identity.Migrations
{
    /// <inheritdoc />
    public partial class AddPersonalDataViews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "personal_data_views",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_personal_data_views", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_personal_data_views_account_id_id",
                schema: "identity",
                table: "personal_data_views",
                columns: new[] { "account_id", "id" });

            // The journal is append-only (ADR-0174): the database itself refuses to rewrite a line.
            migrationBuilder.Sql("""
                CREATE FUNCTION identity.personal_data_views_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'identity.personal_data_views lines are never updated';
                END;
                $$;
                CREATE TRIGGER personal_data_views_append_only BEFORE UPDATE ON identity.personal_data_views
                    FOR EACH ROW EXECUTE FUNCTION identity.personal_data_views_append_only();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER personal_data_views_append_only ON identity.personal_data_views; DROP FUNCTION identity.personal_data_views_append_only();");

            migrationBuilder.DropTable(
                name: "personal_data_views",
                schema: "identity");
        }
    }
}
