using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace nlwc.ems.Data.EFCore.Migrations
{
    /// <inheritdoc />
    public partial class MergePeople : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "merged_into_person_id",
                table: "people",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.UpdateData(
                table: "role_permissions",
                keyColumn: "id",
                keyValue: new Guid("c425ff71-fbf4-181d-661b-7ca58fa061ed"),
                column: "level",
                value: "merge");

            migrationBuilder.CreateIndex(
                name: "ix_people_merged_into_person_id",
                table: "people",
                column: "merged_into_person_id");

            migrationBuilder.AddForeignKey(
                name: "fk_people_people_merged_into_person_id",
                table: "people",
                column: "merged_into_person_id",
                principalTable: "people",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_people_people_merged_into_person_id",
                table: "people");

            migrationBuilder.DropIndex(
                name: "ix_people_merged_into_person_id",
                table: "people");

            migrationBuilder.DropColumn(
                name: "merged_into_person_id",
                table: "people");

            migrationBuilder.UpdateData(
                table: "role_permissions",
                keyColumn: "id",
                keyValue: new Guid("c425ff71-fbf4-181d-661b-7ca58fa061ed"),
                column: "level",
                value: "edit");
        }
    }
}
