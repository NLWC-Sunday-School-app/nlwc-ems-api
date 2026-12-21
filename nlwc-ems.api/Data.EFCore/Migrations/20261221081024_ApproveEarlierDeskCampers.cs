using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace nlwc.ems.Data.EFCore.Migrations
{
    /// <summary>Campers registered at the desk are approved at once (DeskService.ApproveCampAsync). This approves, once, the desk campers
    /// registered before that rule, who still wait in the camp review queue: live camp registrations with a staff actor and no camp
    /// decision at all. Anyone already waitlisted or declined keeps that decision. The staff member who registered them is recorded as
    /// the decider. Down removes exactly these rows, by their reason.</summary>
    public partial class ApproveEarlierDeskCampers : Migration
    {
        private const string Reason = "Registered on site at the registration desk (approved when desk camp approvals began)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                INSERT INTO camp_decisions (id, registration_id, decision, reason, decided_by, status, date_created, date_modified, created_by)
                SELECT UUID(), r.id, 'Approved', '{Reason}',
                       (SELECT a.person_id FROM registration_actors a WHERE a.registration_id = r.id AND a.role = 'Staff' ORDER BY a.date_created LIMIT 1),
                       'Active', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6), 'migration'
                FROM registrations r
                WHERE r.participation_mode = 'Camp'
                  AND r.state IN ('Submitted', 'NeedsAction', 'Confirmed')
                  AND EXISTS (SELECT 1 FROM registration_actors a WHERE a.registration_id = r.id AND a.role = 'Staff')
                  AND NOT EXISTS (SELECT 1 FROM camp_decisions d WHERE d.registration_id = r.id);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"DELETE FROM camp_decisions WHERE reason = '{Reason}';");
        }
    }
}
