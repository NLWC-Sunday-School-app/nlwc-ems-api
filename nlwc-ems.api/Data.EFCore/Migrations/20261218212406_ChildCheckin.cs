using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace nlwc.ems.Data.EFCore.Migrations
{
    /// <inheritdoc />
    public partial class ChildCheckin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "camp_stays",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    status = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    date_created = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    date_modified = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    created_by_ip = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    modified_by = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    modified_by_ip = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    edition_id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    registration_id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    person_id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    checked_in_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    checked_in_by = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    brought_by = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    checked_out_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    checked_out_by = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    collector_source = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    collector_source_id = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    collector_name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    collector_relationship = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    identity_verified = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    release_approved_by = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    release_reason = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_camp_stays", x => x.id);
                    table.ForeignKey(
                        name: "fk_camp_stays_event_editions_edition_id",
                        column: x => x.edition_id,
                        principalTable: "event_editions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_camp_stays_people_checked_in_by",
                        column: x => x.checked_in_by,
                        principalTable: "people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_camp_stays_people_checked_out_by",
                        column: x => x.checked_out_by,
                        principalTable: "people",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_camp_stays_people_person_id",
                        column: x => x.person_id,
                        principalTable: "people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_camp_stays_people_release_approved_by",
                        column: x => x.release_approved_by,
                        principalTable: "people",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_camp_stays_registrations_registration_id",
                        column: x => x.registration_id,
                        principalTable: "registrations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "day_attendances",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    date_created = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    date_modified = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    created_by = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    created_by_ip = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    modified_by = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    modified_by_ip = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    edition_id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    registration_id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    person_id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    checked_in_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    checked_in_by = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    brought_by = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    checked_out_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    checked_out_by = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    collector_source = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    collector_source_id = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    collector_name = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    collector_relationship = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    identity_verified = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    release_approved_by = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    release_reason = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_day_attendances", x => x.id);
                    table.ForeignKey(
                        name: "fk_day_attendances_event_editions_edition_id",
                        column: x => x.edition_id,
                        principalTable: "event_editions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_day_attendances_people_checked_in_by",
                        column: x => x.checked_in_by,
                        principalTable: "people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_day_attendances_people_checked_out_by",
                        column: x => x.checked_out_by,
                        principalTable: "people",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_day_attendances_people_person_id",
                        column: x => x.person_id,
                        principalTable: "people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_day_attendances_people_release_approved_by",
                        column: x => x.release_approved_by,
                        principalTable: "people",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_day_attendances_registrations_registration_id",
                        column: x => x.registration_id,
                        principalTable: "registrations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_camp_stays_checked_in_by",
                table: "camp_stays",
                column: "checked_in_by");

            migrationBuilder.CreateIndex(
                name: "ix_camp_stays_checked_out_by",
                table: "camp_stays",
                column: "checked_out_by");

            migrationBuilder.CreateIndex(
                name: "ix_camp_stays_edition_id",
                table: "camp_stays",
                column: "edition_id");

            migrationBuilder.CreateIndex(
                name: "ix_camp_stays_one_per_registration",
                table: "camp_stays",
                column: "registration_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_camp_stays_person_id",
                table: "camp_stays",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_camp_stays_release_approved_by",
                table: "camp_stays",
                column: "release_approved_by");

            migrationBuilder.CreateIndex(
                name: "ix_day_attendances_checked_in_by",
                table: "day_attendances",
                column: "checked_in_by");

            migrationBuilder.CreateIndex(
                name: "ix_day_attendances_checked_out_by",
                table: "day_attendances",
                column: "checked_out_by");

            migrationBuilder.CreateIndex(
                name: "ix_day_attendances_edition_id",
                table: "day_attendances",
                column: "edition_id");

            migrationBuilder.CreateIndex(
                name: "ix_day_attendances_edition_id_day",
                table: "day_attendances",
                columns: new[] { "edition_id", "day" });

            migrationBuilder.CreateIndex(
                name: "ix_day_attendances_one_per_day",
                table: "day_attendances",
                columns: new[] { "registration_id", "day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_day_attendances_person_id",
                table: "day_attendances",
                column: "person_id");

            migrationBuilder.CreateIndex(
                name: "ix_day_attendances_release_approved_by",
                table: "day_attendances",
                column: "release_approved_by");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "camp_stays");

            migrationBuilder.DropTable(
                name: "day_attendances");
        }
    }
}
