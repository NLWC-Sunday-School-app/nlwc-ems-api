using System.Net;
using Dapper;
using Staff = nlwc.ems.Tests.Integration.Harness.Session;

namespace nlwc.ems.Tests.Integration;

[Collection("app")]
public sealed class RegistrationEmailTests(TestApp app)
{
    private readonly Harness h = new(app);

    private async Task<Guid> BootcampEdition(string templateCode = "BB")
    {
        var admin = await h.StaffWith("super_admin");
        var tag = Guid.NewGuid().ToString("N")[..8];
        var created = await h.Send(HttpMethod.Post, "/api/v1/edition", admin.Headers, new
        {
            templateCode, slug = $"em-{tag}", code = $"E{tag[..4]}", name = "Bible Bootcamp 2026", startsOn = "2026-12-21", endsOn = "2026-12-23",
            venueName = "Faith Plaza", venueAddress = "Bariga, Lagos", campMinAge = 10, campMaxAge = 16, campCapacity = 10, pickupWindowStart = "16:00:00", pickupWindowEnd = "18:00:00"
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var id = (await Harness.Data(created)).GetProperty("id").GetGuid();
        await using var c = await app.Db.OpenConnectionAsync();
        await c.ExecuteAsync("UPDATE event_editions SET registration_window = 'Open' WHERE id = @id", new { id });
        return id;
    }

    private async Task<Staff> Guardian(string given = "Chioma")
    {
        var u = await h.NewUser();
        (await h.Send(HttpMethod.Put, "/api/v1/profile", u.Headers, new { givenName = given, familyName = "Egwu", dateOfBirth = "1985-05-17" })).StatusCode.Should().Be(HttpStatusCode.OK);
        return u;
    }

    /// <summary>Registers one child, completes every required step and submits. Returns the registration id.</summary>
    private async Task<Guid> SubmitChild(Staff parent, Guid edition, string name, string mode = "Day", string dob = "2017-05-01")
    {
        var kid = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", parent.Headers,
            new { givenName = name, familyName = "Egwu", dateOfBirth = dob, gender = "Male", relationship = "Parent" }))).GetProperty("id").GetGuid();
        var reg = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/registration", parent.Headers, new { editionId = edition, personId = kid, participationMode = mode }))).GetProperty("id").GetGuid();
        (await h.Send(HttpMethod.Post, "/api/v1/emergency-contacts", parent.Headers, new { fullName = "Ngozi Obi", relationship = "Aunt", phone = "08012345678" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await h.Send(HttpMethod.Put, $"/api/v1/registration/{reg}/health", parent.Headers, new { none = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        foreach (var kind in new[] { "Terms", "GuardianAuthorization", "MedicalEmergency" })
            (await h.Send(HttpMethod.Put, $"/api/v1/registration/{reg}/consent/{kind}", parent.Headers, new { accepted = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await h.Send(HttpMethod.Post, $"/api/v1/registration/{reg}/submit", parent.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);
        return reg;
    }

    private List<(string To, string Subject, string Html)> SentTo(string address)
    {
        lock (app.Email.Sent) return app.Email.Sent.Where(e => e.To == address).ToList();
    }

    [Fact]
    public async Task The_parent_is_emailed_when_a_child_is_registered()
    {
        var edition = await BootcampEdition();
        var parent = await Guardian();
        await SubmitChild(parent, edition, "Tobi");

        var mail = SentTo(parent.Email).Should().ContainSingle().Subject;
        mail.Subject.Should().Be("Registration confirmed: Bible Bootcamp 2026");
        mail.Html.Should().Contain("Congratulations, Chioma!").And.Contain("Tobi Egwu").And.Contain("Faith Plaza, Bariga, Lagos").And.Contain("4 – 6pm daily for walk-in participants").And.Contain("Walk-in");
        mail.Html.Should().Contain("Chioma Egwu, Ngozi Obi");   // the parent first, then the pick-up persons the family named
        mail.Html.Should().NotContain("What to bring to camp").And.NotContain("{{");
    }

    [Fact]
    public async Task Staff_can_resend_the_confirmation_with_a_reason_and_only_with_edit_access()
    {
        var edition = await BootcampEdition();
        var parent = await Guardian();
        var reg = await SubmitChild(parent, edition, "Tobi");
        var before = SentTo(parent.Email).Count;
        var url = $"/api/v1/admin/registration/{reg}/resend-confirmation";

        var viewer = await h.StaffWith("finance_officer");   // can view, cannot edit
        var admin = await h.StaffWith("super_admin");
        (await h.Send(HttpMethod.Post, url, viewer.Headers, new { reason = "Parent says it never arrived" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Post, url, admin.Headers, new { reason = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        SentTo(parent.Email).Count.Should().Be(before);

        var ok = await h.Send(HttpMethod.Post, url, admin.Headers, new { reason = "Parent says it never arrived" });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        SentTo(parent.Email).Count.Should().Be(before + 1);

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM audit_events WHERE action = 'registration.confirmation_resent' AND record_id = @id", new { id = reg.ToString() })).Should().Be(1);
    }

    [Fact]
    public async Task A_second_child_gets_one_more_email_that_lists_both()
    {
        var edition = await BootcampEdition();
        var parent = await Guardian();
        await SubmitChild(parent, edition, "Tobi");
        await SubmitChild(parent, edition, "Dara", "Camp", "2014-06-01");

        var mails = SentTo(parent.Email);
        mails.Should().HaveCount(2);
        mails[1].Html.Should().Contain("Tobi and Dara").And.Contain("Tobi Egwu").And.Contain("Dara Egwu").And.Contain("What to bring to camp").And.Contain("Pending our team&#39;s review");
    }

    [Fact]
    public async Task Approving_a_camp_request_emails_the_parent_once_and_other_decisions_do_not()
    {
        var edition = await BootcampEdition();
        var parent = await Guardian();
        var dara = await SubmitChild(parent, edition, "Dara", "Camp", "2014-06-01");
        var officer = await h.StaffWith("registration_officer");
        string Decide() => $"/api/v1/admin/camp/{dara}/decision";
        List<(string To, string Subject, string Html)> Approvals() => SentTo(parent.Email).Where(m => m.Subject.StartsWith("Camp place confirmed")).ToList();

        (await h.Send(HttpMethod.Post, Decide(), officer.Headers, new { decision = "Waitlisted", reason = "Checking numbers" })).StatusCode.Should().Be(HttpStatusCode.OK);
        Approvals().Should().BeEmpty();

        var approved = await h.Send(HttpMethod.Post, Decide(), officer.Headers, new { decision = "Approved", reason = "Fit to camp" });
        approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
        (await Harness.Data(approved)).GetProperty("emailMessage").GetString().Should().Be($"Approval email sent to {parent.Email}.");
        var mail = Approvals().Should().ContainSingle().Subject;
        mail.Subject.Should().Be("Camp place confirmed: Dara is going to camp at Bible Bootcamp 2026");
        mail.Html.Should().Contain("Dear Chioma").And.Contain("Dara Egwu").And.Contain("Faith Plaza, Bariga, Lagos")
            .And.Contain("tell our medical team at check-in").And.Contain("cookers, laptops or iPads, phones, sharp objects and pets")
            .And.Contain("Check-in opens at <strong style=\"color:#17120F;\">7:00 AM</strong>").And.Contain("#BibleBootcamp2026").And.NotContain("{{");

        // Re-saving the approval does not email the family a second time.
        var again = await h.Send(HttpMethod.Post, Decide(), officer.Headers, new { decision = "Approved", reason = "Re-confirmed" });
        (await Harness.Data(again)).GetProperty("emailMessage").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        Approvals().Should().ContainSingle();
    }

    [Fact]
    public async Task Staff_can_resend_the_approval_email_for_approved_requests_only()
    {
        var edition = await BootcampEdition();
        var parent = await Guardian();
        var dara = await SubmitChild(parent, edition, "Dara", "Camp", "2014-06-01");
        var tolu = await SubmitChild(parent, edition, "Tolu", "Camp", "2014-07-01");
        var officer = await h.StaffWith("registration_officer");
        var auditor = await h.StaffWith("auditor");
        (await h.Send(HttpMethod.Post, $"/api/v1/admin/camp/{dara}/decision", officer.Headers, new { decision = "Approved", reason = "Fit to camp" })).StatusCode.Should().Be(HttpStatusCode.OK);
        int Approvals() => SentTo(parent.Email).Count(m => m.Subject.StartsWith("Camp place confirmed: Dara"));
        Approvals().Should().Be(1);

        const string url = "/api/v1/admin/camp/approval-emails";
        var body = new { editionId = edition, registrationIds = new[] { dara, tolu }, reason = "The email service was down" };
        (await h.Send(HttpMethod.Post, url, auditor.Headers, body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var resent = await h.Send(HttpMethod.Post, url, officer.Headers, body);
        resent.StatusCode.Should().Be(HttpStatusCode.OK, await resent.Content.ReadAsStringAsync());
        var result = await Harness.Data(resent);
        result.GetProperty("sent").GetInt32().Should().Be(1);
        result.GetProperty("notApproved").GetInt32().Should().Be(1);   // Tolu is still pending: nothing to confirm
        result.GetProperty("failed").GetArrayLength().Should().Be(0);
        Approvals().Should().Be(2);
        SentTo(parent.Email).Should().NotContain(m => m.Subject.StartsWith("Camp place confirmed: Tolu"));

        var stranger = await h.Send(HttpMethod.Post, url, officer.Headers, new { editionId = edition, registrationIds = new[] { Guid.NewGuid() }, reason = "x" });
        stranger.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(stranger)).Should().Be("camp_not_reviewable");

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM audit_events WHERE action = 'camp.approval_email_resent' AND record_id = @id", new { id = dara.ToString() })).Should().Be(1);
    }

    /// <summary>Registers one child and completes every step, without submitting. Returns the registration id.</summary>
    private async Task<Guid> PrepareChild(Staff parent, Guid edition, string name, string mode = "Day", string dob = "2017-05-01")
    {
        var kid = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", parent.Headers,
            new { givenName = name, familyName = "Egwu", dateOfBirth = dob, gender = "Male", relationship = "Parent" }))).GetProperty("id").GetGuid();
        var reg = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/registration", parent.Headers, new { editionId = edition, personId = kid, participationMode = mode }))).GetProperty("id").GetGuid();
        (await h.Send(HttpMethod.Put, $"/api/v1/registration/{reg}/health", parent.Headers, new { none = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        foreach (var kind in new[] { "Terms", "GuardianAuthorization", "MedicalEmergency" })
            (await h.Send(HttpMethod.Put, $"/api/v1/registration/{reg}/consent/{kind}", parent.Headers, new { accepted = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        return reg;
    }

    [Fact]
    public async Task Children_submitted_together_get_one_email_listing_all_and_a_later_child_gets_one_listing_everyone()
    {
        var edition = await BootcampEdition();
        var parent = await Guardian();
        (await h.Send(HttpMethod.Post, "/api/v1/emergency-contacts", parent.Headers, new { fullName = "Ngozi Obi", relationship = "Aunt", phone = "08012345678" })).StatusCode.Should().Be(HttpStatusCode.OK);

        // First visit: two children, one submit, one email that names both.
        var tobi = await PrepareChild(parent, edition, "Tobi");
        var dara = await PrepareChild(parent, edition, "Dara", "Camp", "2014-06-01");
        var first = await h.Send(HttpMethod.Post, "/api/v1/registration/submit", parent.Headers, new { registrationIds = new[] { tobi, dara } });
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        (await Harness.Data(first)).EnumerateArray().Should().HaveCount(2).And.OnlyContain(o => o.GetProperty("ok").GetBoolean());

        var mails = SentTo(parent.Email);
        mails.Should().ContainSingle();
        mails[0].Html.Should().Contain("Tobi and Dara").And.Contain("Tobi Egwu").And.Contain("Dara Egwu");

        // Later visit: a new child is added and registered. The new email names everyone registered for the edition.
        var ife = await PrepareChild(parent, edition, "Ife");
        (await h.Send(HttpMethod.Post, "/api/v1/registration/submit", parent.Headers, new { registrationIds = new[] { ife } })).StatusCode.Should().Be(HttpStatusCode.OK);

        mails = SentTo(parent.Email);
        mails.Should().HaveCount(2);
        mails[1].Html.Should().Contain("Tobi, Dara and Ife").And.Contain("Tobi Egwu").And.Contain("Dara Egwu").And.Contain("Ife Egwu");
    }

    [Fact]
    public async Task A_child_that_cannot_be_submitted_does_not_stop_the_others_in_the_batch()
    {
        var edition = await BootcampEdition();
        var parent = await Guardian();
        (await h.Send(HttpMethod.Post, "/api/v1/emergency-contacts", parent.Headers, new { fullName = "Ngozi Obi", relationship = "Aunt", phone = "08012345678" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var tobi = await PrepareChild(parent, edition, "Tobi");
        var kid = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", parent.Headers,
            new { givenName = "Dara", familyName = "Egwu", dateOfBirth = "2016-01-01", gender = "Male", relationship = "Parent" }))).GetProperty("id").GetGuid();
        var unfinished = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/registration", parent.Headers, new { editionId = edition, personId = kid, participationMode = "Day" }))).GetProperty("id").GetGuid();

        var res = await h.Send(HttpMethod.Post, "/api/v1/registration/submit", parent.Headers, new { registrationIds = new[] { tobi, unfinished } });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var outcomes = (await Harness.Data(res)).EnumerateArray().ToList();
        outcomes.Single(o => o.GetProperty("registrationId").GetGuid() == tobi).GetProperty("ok").GetBoolean().Should().BeTrue();
        var bad = outcomes.Single(o => o.GetProperty("registrationId").GetGuid() == unfinished);
        bad.GetProperty("ok").GetBoolean().Should().BeFalse();
        bad.GetProperty("code").GetString().Should().Be("registration_incomplete");

        var mail = SentTo(parent.Email).Should().ContainSingle().Subject;
        mail.Html.Should().Contain("Tobi Egwu").And.NotContain("Dara Egwu");
    }

    [Fact]
    public async Task An_adult_registering_themself_gets_no_guardian_email()
    {
        var edition = await BootcampEdition();
        var adult = await Guardian("Emeka");
        var reg = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/registration", adult.Headers, new { editionId = edition, participationMode = "Online" }))).GetProperty("id").GetGuid();
        (await h.Send(HttpMethod.Post, "/api/v1/emergency-contacts", adult.Headers, new { fullName = "Ngozi Obi", relationship = "Aunt", phone = "08012345678" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await h.Send(HttpMethod.Put, $"/api/v1/registration/{reg}/consent/Terms", adult.Headers, new { accepted = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await h.Send(HttpMethod.Post, $"/api/v1/registration/{reg}/submit", adult.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);
        SentTo(adult.Email).Should().BeEmpty();
    }

    [Fact]
    public async Task A_programme_without_a_template_sends_nothing_but_the_registration_still_succeeds()
    {
        var edition = await BootcampEdition("SS");   // Singlz: no confirmation email has been designed yet
        var parent = await Guardian();
        await SubmitChild(parent, edition, "Tobi");   // asserts the submit returned 200
        SentTo(parent.Email).Should().BeEmpty();
    }
}
