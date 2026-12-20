using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace nlwc.ems.Data.EFCore.Migrations
{
    /// <inheritdoc />
    public partial class RegistrationOfficerCheckin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "role_permissions",
                columns: new[] { "id", "created_by", "created_by_ip", "date_created", "date_modified", "level", "modified_by", "modified_by_ip", "resource", "role_id", "status" },
                values: new object[] { new Guid("3a76eaa2-02c2-9f03-797f-3507e810ca4c"), null, null, new DateTime(2026, 10, 31, 0, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 10, 31, 0, 0, 0, 0, DateTimeKind.Utc), "view", null, null, "custody", new Guid("0192f5a0-0000-7000-8000-000000000109"), "Active" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "role_permissions",
                keyColumn: "id",
                keyValue: new Guid("3a76eaa2-02c2-9f03-797f-3507e810ca4c"));
        }
    }
}
