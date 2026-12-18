using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace nlwc.ems.Data.EFCore.Migrations
{
    /// <inheritdoc />
    public partial class OnsiteRegistrationDesk : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "captured_via",
                table: "consent_records",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            // Every edition has a row per capability (SetCapability needs one). Give existing editions the new one, off.
            migrationBuilder.Sql(
                """
                INSERT INTO edition_capabilities (id, edition_id, capability, enabled, status, date_created, date_modified)
                SELECT UUID(), e.id, 'OnsiteRegistration', 0, 'Active', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)
                FROM event_editions e
                WHERE NOT EXISTS (SELECT 1 FROM edition_capabilities c WHERE c.edition_id = e.id AND c.capability = 'OnsiteRegistration');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM edition_capabilities WHERE capability = 'OnsiteRegistration';");

            migrationBuilder.DropColumn(
                name: "captured_via",
                table: "consent_records");
        }
    }
}
