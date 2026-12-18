using nlwc.ems.Core.Models;
using nlwc.ems.Data;
using nlwc.ems.Services.Implementations;
using nlwc.ems.Services.Messaging;

namespace nlwc.ems.Tests.Services;

public class CustodyRulesTests
{
    private static readonly DateOnly Mon = new(2026, 12, 21);

    private static CustodyRosterRow Row(ParticipationMode mode = ParticipationMode.Day, bool inside = true, bool collected = false,
        RegistrationState state = RegistrationState.Confirmed, CampDecisionKind? camp = null) => new()
    {
        ParticipationMode = mode, State = state, CampDecision = camp,
        CheckedInAt = inside || collected ? new DateTime(2026, 12, 21, 8, 0, 0, DateTimeKind.Utc) : null,
        CheckedOutAt = collected ? new DateTime(2026, 12, 21, 17, 0, 0, DateTimeKind.Utc) : null
    };

    [Fact]
    public void A_walk_in_child_still_inside_after_the_pickup_window_is_late_and_a_camper_never_is()
    {
        var evening = Mon.ToDateTime(new TimeOnly(18, 30));
        CustodyRules.Status(Row(), Mon, Mon.ToDateTime(new TimeOnly(17, 0)), new TimeOnly(18, 0)).Should().Be(CustodyStatus.CheckedIn);
        CustodyRules.Status(Row(), Mon, evening, new TimeOnly(18, 0)).Should().Be(CustodyStatus.LatePickup);
        CustodyRules.Status(Row(), Mon, evening, null).Should().Be(CustodyStatus.LatePickup);           // NLWC's 6pm when the edition sets none
        CustodyRules.Status(Row(), Mon, evening, new TimeOnly(19, 0)).Should().Be(CustodyStatus.CheckedIn);
        CustodyRules.Status(Row(), Mon, Mon.AddDays(1).ToDateTime(new TimeOnly(9, 0)), new TimeOnly(18, 0)).Should().Be(CustodyStatus.LatePickup);   // an earlier day
        CustodyRules.Status(Row(ParticipationMode.Camp), Mon, evening, new TimeOnly(18, 0)).Should().Be(CustodyStatus.CheckedIn);
        CustodyRules.Status(Row(collected: true), Mon, evening, new TimeOnly(18, 0)).Should().Be(CustodyStatus.CheckedOut);
        CustodyRules.Status(Row(inside: false), Mon, evening, new TimeOnly(18, 0)).Should().Be(CustodyStatus.NotArrived);
    }

    [Fact]
    public void Only_confirmed_walk_ins_and_approved_campers_can_be_checked_in()
    {
        CustodyRules.Blocked(Row()).Should().BeNull();
        CustodyRules.Blocked(Row(state: RegistrationState.NeedsAction)).Should().Contain("not confirmed");
        CustodyRules.Blocked(Row(ParticipationMode.Camp, state: RegistrationState.Submitted, camp: CampDecisionKind.Approved)).Should().BeNull();
        CustodyRules.Blocked(Row(ParticipationMode.Camp, state: RegistrationState.Submitted)).Should().Contain("not reviewed");
        CustodyRules.Blocked(Row(ParticipationMode.Camp, camp: CampDecisionKind.Waitlisted)).Should().Contain("waitlist");
        CustodyRules.Blocked(Row(ParticipationMode.Camp, camp: CampDecisionKind.Declined)).Should().Contain("declined");
    }

    [Fact]
    public void The_parent_email_says_what_happened_in_local_time_and_encodes_names()
    {
        var at = new DateTime(2026, 12, 21, 17, 5, 0);
        var model = new CustodyEmailModel(CustodyEmailKind.CheckedOut, "Chioma", "Tobi", "Tobi Egwu", "BB26-0001-A7", "Bible Bootcamp 2026", "Faith Plaza", at,
            null, "Emeka <Obi>", "Uncle");
        CustodyEmail.Subject(model).Should().Be("Tobi has been checked out: Bible Bootcamp 2026");
        CustodyEmail.Sentence(model).Should().Be("Tobi Egwu was checked out at 5:05pm on Mon 21 December 2026 and collected by Emeka <Obi> (Uncle).");
        var html = CustodyEmail.Render(model, "https://events.test/");
        html.Should().Contain("Hello Chioma").And.Contain("Emeka &lt;Obi&gt;").And.NotContain("Emeka <Obi>").And.Contain("BB26-0001-A7");

        var arrival = model with { Kind = CustodyEmailKind.ArrivedAtCamp, LocalTime = new DateTime(2026, 12, 21, 8, 42, 0), BroughtBy = "Chioma" };
        CustodyEmail.Sentence(arrival).Should().Be("Tobi Egwu arrived at camp at Faith Plaza at 8:42am on Mon 21 December 2026. Brought by Chioma.");
    }
}
