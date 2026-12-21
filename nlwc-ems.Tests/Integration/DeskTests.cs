using System.Net;
using Dapper;
using Staff = nlwc.ems.Tests.Integration.Harness.Session;

namespace nlwc.ems.Tests.Integration;

[Collection("app")]
public sealed class DeskTests(TestApp app)
{
    private readonly Harness h = new(app);
    private const string Url = "/api/v1/admin/registration/desk";
    private const string NineOnReference = "2017-05-01";

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<Guid> Edition(string window = "Open", string live = "NotLive")
    {
        var admin = await h.StaffWith("super_admin");
        var tag = Tag();
        var created = await h.Send(HttpMethod.Post, "/api/v1/edition", admin.Headers, new
        {
            templateCode = "BB", slug = $"dk-{tag}", code = $"D{tag[..4]}", name = "Bible Bootcamp 2026", startsOn = "2026-12-21", endsOn = "2026-12-23",
            venueName = "Faith Plaza", venueAddress = "Bariga, Lagos", campMinAge = 10, campMaxAge = 16, campCapacity = 10, pickupWindowStart = "16:00:00", pickupWindowEnd = "18:00:00"
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var id = (await Harness.Data(created)).GetProperty("id").GetGuid();
        await using var c = await app.Db.OpenConnectionAsync();
        await c.ExecuteAsync("UPDATE event_editions SET registration_window = @window, live_state = @live WHERE id = @id", new { id, window, live });
        return id;
    }

    private static object Health => new { none = true };

    private static object NewParty(Guid edition, string family, string? email = null, string childDob = NineOnReference, string capture = "Verbal") => new
    {
        editionId = edition,
        contact = new { givenName = "Chioma", familyName = family, dateOfBirth = "1985-05-17", gender = "Female", email, phone = (string?)null },
        children = new[]
        {
            new { givenName = "Tobi", familyName = family, dateOfBirth = childDob, gender = "Male", relationship = "Parent", participationMode = "Day", health = Health, mediaConsent = (bool?)true,
                  collectors = new[] { new { fullName = "Ngozi Obi", relationship = "Aunt", phone = "08012345678" } } }
        },
        emergencyContacts = new[] { new { fullName = "Emeka Obi", relationship = "Uncle", phone = "08087654321" } },
        consentCapture = capture,
        consentsGiven = true
    };

    private List<(string To, string Subject, string Html)> SentTo(string address)
    {
        lock (app.Email.Sent) return app.Email.Sent.Where(e => e.To == address).ToList();
    }

    [Fact]
    public async Task A_walk_in_parent_with_no_account_registers_a_child_at_the_desk()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        var family = $"Walkin{Tag()}";
        var email = $"walkin-{Tag()}@example.com";

        var response = await h.Send(HttpMethod.Post, Url, officer.Headers, NewParty(edition, family, email));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var data = await Harness.Data(response);
        var contact = data.GetProperty("contactPersonId").GetGuid();
        var reg = data.GetProperty("registrations").EnumerateArray().Should().ContainSingle().Subject;
        reg.GetProperty("state").GetString().Should().Be("Confirmed");
        reg.GetProperty("holdsPass").GetBoolean().Should().BeFalse();
        reg.GetProperty("reference").GetString().Should().NotBeNullOrEmpty();
        var regId = reg.GetProperty("registrationId").GetGuid();

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM accounts WHERE person_id = @contact", new { contact })).Should().Be(0);   // no sign-in account
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM verified_contacts WHERE person_id = @contact AND kind = 'Email' AND verified_at IS NULL", new { contact })).Should().Be(1);
        var roles = (await c.QueryAsync<(Guid, string)>("SELECT person_id, role FROM registration_actors WHERE registration_id = @regId", new { regId })).ToList();
        roles.Should().Contain((contact, "Registrant")).And.Contain((officer.PersonId, "Staff"));
        var consents = (await c.QueryAsync<(string Kind, Guid AnsweredBy, string? Via, string? CreatedBy)>(
            "SELECT kind, answered_by, captured_via, created_by FROM consent_records WHERE registration_id = @regId", new { regId })).ToList();
        consents.Select(x => x.Kind).Should().BeEquivalentTo(["Terms", "GuardianAuthorization", "MedicalEmergency", "Media"]);
        consents.Should().OnlyContain(x => x.AnsweredBy == contact && x.Via == "Verbal" && x.CreatedBy == officer.AccountId.ToString());
        (await c.ExecuteScalarAsync<Guid>("SELECT actor_person_id FROM registration_status_histories WHERE registration_id = @regId AND to_state = 'Confirmed'", new { regId }))
            .Should().Be(officer.PersonId);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM emergency_contacts WHERE person_id = @contact", new { contact })).Should().Be(1);

        SentTo(email).Should().ContainSingle().Which.Html.Should().Contain("Tobi");
        data.GetProperty("emailMessage").GetString().Should().Contain(email);

        // Staff see how the consent was given.
        var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/{regId}", officer.Headers));
        detail.GetProperty("consents").EnumerateArray().Should().OnlyContain(x => x.GetProperty("capturedVia").GetString() == "Verbal");
    }

    [Fact]
    public async Task A_camper_registered_at_the_desk_is_accepted_without_camp_review()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        var family = $"Camper{Tag()}";
        var email = $"camper-{Tag()}@example.com";
        var party = System.Text.Json.JsonSerializer.SerializeToNode(NewParty(edition, family, email, childDob: "2014-05-01"))!;   // 12 at the event
        party["children"]![0]!["participationMode"] = "Camp";

        var response = await h.Send(HttpMethod.Post, Url, officer.Headers, party);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var reg = (await Harness.Data(response)).GetProperty("registrations").EnumerateArray().Should().ContainSingle().Subject;
        reg.GetProperty("campApproved").GetBoolean().Should().BeTrue();
        var regId = reg.GetProperty("registrationId").GetGuid();

        // The camp list shows the place as approved by the officer at the desk; nobody has to review it.
        var queue = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}", officer.Headers));
        var row = queue.GetProperty("rows").EnumerateArray().Should().ContainSingle(r => r.GetProperty("registrationId").GetGuid() == regId).Subject;
        row.GetProperty("decision").GetString().Should().Be("Approved");
        row.GetProperty("decisionReason").GetString().Should().Be("Registered on site at the registration desk");
        queue.GetProperty("approved").GetInt32().Should().Be(1);

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<Guid>("SELECT decided_by FROM camp_decisions WHERE registration_id = @regId", new { regId })).Should().Be(officer.PersonId);
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM audit_events WHERE record_id = @r AND action = 'camp.approved'", new { r = regId.ToString() })).Should().Be(1);

        // One email: the confirmation, which already says the camp place is confirmed. No separate approval email.
        SentTo(email).Should().ContainSingle().Which.Html.Should().Contain("Camp place confirmed");
    }

    [Fact]
    public async Task An_adult_who_only_registers_children_may_leave_out_their_date_of_birth()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        var family = $"NoDob{Tag()}";
        var party = System.Text.Json.JsonSerializer.SerializeToNode(NewParty(edition, family))!;
        party["contact"]!.AsObject().Remove("dateOfBirth");

        var response = await h.Send(HttpMethod.Post, Url, officer.Headers, party);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var data = await Harness.Data(response);
        data.GetProperty("registrations").EnumerateArray().Should().ContainSingle().Which.GetProperty("state").GetString().Should().Be("Confirmed");
        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<DateTime?>("SELECT date_of_birth FROM people WHERE id = @id", new { id = data.GetProperty("contactPersonId").GetGuid() }))
            .Should().BeNull();

        // The same adult registers another child later, still without a date of birth on file.
        var again = System.Text.Json.JsonSerializer.SerializeToNode(new
        {
            editionId = edition, contact = new { personId = data.GetProperty("contactPersonId").GetGuid() },
            children = new[] { new { givenName = "Kemi", familyName = family, dateOfBirth = "2016-02-01", gender = "Female", relationship = "Parent", participationMode = "Day", health = Health, mediaConsent = (bool?)true } },
            consentCapture = "Verbal", consentsGiven = true
        })!;
        var second = await h.Send(HttpMethod.Post, Url, officer.Headers, again);
        second.StatusCode.Should().Be(HttpStatusCode.Created, await second.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_camp_list_can_be_searched_by_camper_reference_or_parent()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        async Task<(string Family, string Reference)> Camper(string family, string dob)
        {
            var party = System.Text.Json.JsonSerializer.SerializeToNode(NewParty(edition, family, childDob: dob))!;
            party["children"]![0]!["participationMode"] = "Camp";
            party["contact"]!["givenName"] = $"Parent{family}";
            var r = await h.Send(HttpMethod.Post, Url, officer.Headers, party);
            r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
            return (family, (await Harness.Data(r)).GetProperty("registrations")[0].GetProperty("reference").GetString()!);
        }
        var one = await Camper($"Alpha{Tag()}", "2014-05-01");
        var two = await Camper($"Beta{Tag()}", "2013-05-01");

        async Task<System.Text.Json.JsonElement> Search(string q)
            => await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}&q={Uri.EscapeDataString(q)}", officer.Headers));

        var byName = await Search($"Tobi {one.Family}");
        byName.GetProperty("rows").EnumerateArray().Should().ContainSingle().Which.GetProperty("reference").GetString().Should().Be(one.Reference);
        byName.GetProperty("count").GetInt32().Should().Be(1);
        byName.GetProperty("approved").GetInt32().Should().Be(2);   // places used stay counted over the whole camp
        (await Search(two.Reference)).GetProperty("rows").EnumerateArray().Should().ContainSingle().Which.GetProperty("reference").GetString().Should().Be(two.Reference);
        (await Search($"Parent{two.Family}")).GetProperty("rows").EnumerateArray().Should().ContainSingle().Which.GetProperty("reference").GetString().Should().Be(two.Reference);
        (await Search("nobody-by-this-name")).GetProperty("count").GetInt32().Should().Be(0);
        (await Search("")).GetProperty("count").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Desk_campers_registered_before_desk_approvals_are_approved_once_by_the_migration()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        async Task<Guid> Camper()
        {
            var party = System.Text.Json.JsonSerializer.SerializeToNode(NewParty(edition, $"Old{Tag()}", childDob: "2014-05-01"))!;
            party["children"]![0]!["participationMode"] = "Camp";
            var r = await h.Send(HttpMethod.Post, Url, officer.Headers, party);
            r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
            return (await Harness.Data(r)).GetProperty("registrations")[0].GetProperty("registrationId").GetGuid();
        }
        var waiting = await Camper();
        var waitlisted = await Camper();
        await using var c = await app.Db.OpenConnectionAsync();
        // As before desk approvals: no decision for one, and a reviewer's waitlisting for the other.
        await c.ExecuteAsync("DELETE FROM camp_decisions WHERE registration_id IN (@waiting, @waitlisted)", new { waiting, waitlisted });
        (await h.Send(HttpMethod.Post, $"/api/v1/admin/camp/{waitlisted}/decision", officer.Headers, new { decision = "Waitlisted", reason = "Full" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var sql = new nlwc.ems.Data.EFCore.Migrations.ApproveEarlierDeskCampers().UpOperations
            .OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>().Single().Sql;
        await c.ExecuteAsync(sql);
        await c.ExecuteAsync(sql);   // running twice changes nothing

        var decisions = (await c.QueryAsync<(string Decision, Guid DecidedBy)>("SELECT decision, decided_by FROM camp_decisions WHERE registration_id = @waiting", new { waiting })).ToList();
        decisions.Should().ContainSingle().Which.Should().Be(("Approved", officer.PersonId));
        (await c.QueryAsync<string>("SELECT decision FROM camp_decisions WHERE registration_id = @waitlisted", new { waitlisted })).Should().Equal("Waitlisted");
    }

    [Fact]
    public async Task A_day_attendee_registered_at_the_desk_gets_no_camp_decision()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        var response = await h.Send(HttpMethod.Post, Url, officer.Headers, NewParty(edition, $"Day{Tag()}"));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var reg = (await Harness.Data(response)).GetProperty("registrations")[0];
        reg.GetProperty("campApproved").GetBoolean().Should().BeFalse();
        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM camp_decisions WHERE registration_id = @r", new { r = reg.GetProperty("registrationId").GetGuid() })).Should().Be(0);
    }

    [Fact]
    public async Task An_existing_parent_registers_themself_and_an_existing_child_and_the_family_view_shows_it()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        var parent = await h.NewUser();
        (await h.Send(HttpMethod.Put, "/api/v1/profile", parent.Headers, new { givenName = "Ada", familyName = "Obi", dateOfBirth = "1985-05-17" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var kid = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", parent.Headers,
            new { givenName = "Tobi", familyName = "Obi", dateOfBirth = NineOnReference, gender = "Male", relationship = "Parent" }))).GetProperty("id").GetGuid();

        var response = await h.Send(HttpMethod.Post, Url, officer.Headers, new
        {
            editionId = edition, contact = new { personId = parent.PersonId }, self = new { participationMode = "Online" },
            children = new[] { new { personId = kid, participationMode = "Day", health = Health } },
            consentCapture = "Paper", consentsGiven = true
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var regs = (await Harness.Data(response)).GetProperty("registrations").EnumerateArray().ToList();
        regs.Should().HaveCount(2);
        regs.Single(r => r.GetProperty("personId").GetGuid() == kid).GetProperty("holdsPass").GetBoolean().Should().BeTrue();   // media left unanswered

        // The parent sees both registrations in the portal, as if they had made them.
        (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/registration", parent.Headers))).GetArrayLength().Should().Be(2);

        var family = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/family/{parent.PersonId}?editionId={edition}", officer.Headers));
        family.GetProperty("hasEmail").GetBoolean().Should().BeTrue();
        family.GetProperty("reference").GetString().Should().NotBeNull();
        family.GetProperty("dependants")[0].GetProperty("reference").GetString().Should().NotBeNull();
    }

    [Fact]
    public async Task A_refusal_part_way_leaves_nothing_behind()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        var family = $"Atomic{Tag()}";

        // The second child is too old to be a dependant: the adult, the first child and the contacts must not be saved either.
        var response = await h.Send(HttpMethod.Post, Url, officer.Headers, new
        {
            editionId = edition,
            contact = new { givenName = "Chioma", familyName = family, dateOfBirth = "1985-05-17" },
            children = new object[]
            {
                new { givenName = "Tobi", familyName = family, dateOfBirth = NineOnReference, gender = "Male", relationship = "Parent", participationMode = "Day", health = Health },
                new { givenName = "Kemi", familyName = family, dateOfBirth = "2000-01-01", gender = "Female", relationship = "Parent", participationMode = "Day", health = Health }
            },
            emergencyContacts = new[] { new { fullName = "Emeka Obi", relationship = "Uncle", phone = "08087654321" } },
            consentCapture = "Verbal", consentsGiven = true
        });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await Harness.Code(response)).Should().Be("too_old_for_dependant");
        (await response.Content.ReadAsStringAsync()).Should().Contain("Kemi");

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM people WHERE family_name = @family", new { family })).Should().Be(0);
        (await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM registrations r JOIN people p ON p.id = r.person_id WHERE p.family_name = @family", new { family })).Should().Be(0);
    }

    [Fact]
    public async Task An_already_registered_child_is_refused_by_name()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        var parent = await h.NewUser();
        (await h.Send(HttpMethod.Put, "/api/v1/profile", parent.Headers, new { givenName = "Ada", familyName = "Obi", dateOfBirth = "1985-05-17" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var kid = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", parent.Headers,
            new { givenName = "Tobi", familyName = "Obi", dateOfBirth = NineOnReference, gender = "Male", relationship = "Parent" }))).GetProperty("id").GetGuid();
        object Body() => new
        {
            editionId = edition, contact = new { personId = parent.PersonId },
            children = new[] { new { personId = kid, participationMode = "Online" } }, consentCapture = "Verbal", consentsGiven = true
        };
        (await h.Send(HttpMethod.Post, Url, officer.Headers, Body())).StatusCode.Should().Be(HttpStatusCode.Created);
        var again = await h.Send(HttpMethod.Post, Url, officer.Headers, Body());
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(again)).Should().Be("already_registered");
        (await again.Content.ReadAsStringAsync()).Should().Contain("Tobi Obi");
    }

    [Fact]
    public async Task The_desk_checks_its_inputs()
    {
        var edition = await Edition();
        var officer = await h.StaffWith("registration_officer");
        var family = $"Checks{Tag()}";

        async Task<string?> Refusal(object body) => await Harness.Code(await h.Send(HttpMethod.Post, Url, officer.Headers, body));

        (await Refusal(new { editionId = edition, contact = new { givenName = "A", familyName = family, dateOfBirth = "1985-05-17" }, consentCapture = "Verbal", consentsGiven = true }))
            .Should().Be("nothing_to_register");
        (await Refusal(new { editionId = edition, contact = new { givenName = "A", familyName = family, dateOfBirth = "1985-05-17" }, self = new { participationMode = "Online" }, consentCapture = "Verbal", consentsGiven = false }))
            .Should().Be("consents_required");
        (await Refusal(new { editionId = edition, contact = new { givenName = "A", familyName = family, dateOfBirth = "1985-05-17" }, self = new { participationMode = "Day" }, consentCapture = "Verbal", consentsGiven = true }))
            .Should().Be("health_required");
        (await Refusal(new { editionId = edition, contact = new { givenName = "A", familyName = family, dateOfBirth = "2012-05-17" }, self = new { participationMode = "Online" }, consentCapture = "Verbal", consentsGiven = true }))
            .Should().Be("contact_must_be_adult");
        (await Refusal(new { editionId = edition, contact = new { familyName = family }, self = new { participationMode = "Online" }, consentCapture = "Verbal", consentsGiven = true }))
            .Should().Be("contact_details_required");

        // The adult's date of birth is needed only when they register themself.
        (await Refusal(new { editionId = edition, contact = new { givenName = "A", familyName = family }, self = new { participationMode = "Online" }, consentCapture = "Verbal", consentsGiven = true }))
            .Should().Be("dob_required");

        var taken = await h.NewUser();
        (await Refusal(new { editionId = edition, contact = new { givenName = "A", familyName = family, dateOfBirth = "1985-05-17", email = taken.Email }, self = new { participationMode = "Online" }, consentCapture = "Verbal", consentsGiven = true }))
            .Should().Be("contact_exists");

        var stranger = await h.NewUser();
        var kid = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", stranger.Headers,
            new { givenName = "Tobi", familyName = "Obi", dateOfBirth = NineOnReference, gender = "Male", relationship = "Parent" }))).GetProperty("id").GetGuid();
        (await Refusal(new { editionId = edition, contact = new { givenName = "A", familyName = family, dateOfBirth = "1985-05-17" }, children = new[] { new { personId = kid, participationMode = "Online" } }, consentCapture = "Verbal", consentsGiven = true }))
            .Should().Be("not_a_dependant");
    }

    [Fact]
    public async Task On_event_day_the_desk_is_open_only_when_the_edition_allows_onsite_registration()
    {
        var edition = await Edition(window: "Closed", live: "Live");
        var officer = await h.StaffWith("registration_officer");

        var closed = await h.Send(HttpMethod.Post, Url, officer.Headers, NewParty(edition, $"Day{Tag()}"));
        closed.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(closed)).Should().Be("desk_closed");

        var admin = await h.StaffWith("super_admin");
        (await h.Send(HttpMethod.Put, $"/api/v1/edition/{edition}/capability/OnsiteRegistration", admin.Headers, new { enabled = true, reason = "Event day" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var open = await h.Send(HttpMethod.Post, Url, officer.Headers, NewParty(edition, $"Day{Tag()}"));
        open.StatusCode.Should().Be(HttpStatusCode.Created, await open.Content.ReadAsStringAsync());

        // Families still cannot register themselves online.
        var parent = await h.NewUser();
        (await h.Send(HttpMethod.Put, "/api/v1/profile", parent.Headers, new { givenName = "Ada", familyName = "Obi", dateOfBirth = "1985-05-17" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var self = await h.Send(HttpMethod.Post, "/api/v1/registration", parent.Headers, new { editionId = edition, participationMode = "Online" });
        (await Harness.Code(self)).Should().Be("registration_closed");
    }

    [Fact]
    public async Task Only_staff_who_can_edit_registrations_and_people_for_the_edition_may_use_the_desk()
    {
        var edition = await Edition();
        var other = await Edition();
        var family = $"Perm{Tag()}";

        var outsider = await h.NewUser("admin");
        (await h.Send(HttpMethod.Post, Url, outsider.Headers, NewParty(edition, family))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var viewer = await h.StaffWith("auditor");
        (await h.Send(HttpMethod.Post, Url, viewer.Headers, NewParty(edition, family))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Get, $"{Url}/family/{viewer.PersonId}?editionId={edition}", viewer.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var scoped = await h.NewUser("admin", "s");
        await h.Grant(scoped.AccountId, "registration_officer", other);
        await h.VerifyMfa(scoped);
        (await h.Send(HttpMethod.Post, Url, scoped.Headers, NewParty(edition, family))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Post, Url, scoped.Headers, NewParty(other, family))).StatusCode.Should().Be(HttpStatusCode.Created);

        // Writing health at the desk does not let the officer read it back.
        var regId = (await Harness.Data(await h.Send(HttpMethod.Post, Url, scoped.Headers, NewParty(other, $"Perm{Tag()}"))))
            .GetProperty("registrations")[0].GetProperty("registrationId").GetGuid();
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/{regId}/health?reason=check", scoped.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
