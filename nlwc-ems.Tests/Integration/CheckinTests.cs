using System.Net;
using System.Text.Json;
using Dapper;
using Staff = nlwc.ems.Tests.Integration.Harness.Session;

namespace nlwc.ems.Tests.Integration;

[Collection("app")]
public sealed class CheckinTests(TestApp app)
{
    private readonly Harness h = new(app);
    private const string Url = "/api/v1/admin/checkin";

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>Today where the event is, which is the day the API checks children in for.</summary>
    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Lagos")));

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    /// <summary>An edition running from yesterday to tomorrow (or starting <paramref name="startOffset"/> days from today), open for
    /// registration so the desk can register children, with check-in on unless <paramref name="checkin"/> is false. Pick-up runs to
    /// midnight, so a child checked in today is never late whatever time the tests run.</summary>
    private async Task<Guid> Edition(bool checkin = true, int startOffset = -1)
    {
        var admin = await h.StaffWith("super_admin");
        var tag = Tag();
        var start = Today().AddDays(startOffset);
        var created = await h.Send(HttpMethod.Post, "/api/v1/edition", admin.Headers, new
        {
            templateCode = "BB", slug = $"ck-{tag}", code = $"C{tag[..4]}", name = "Bible Bootcamp 2026", startsOn = Iso(start), endsOn = Iso(start.AddDays(2)),
            venueName = "Faith Plaza", venueAddress = "Bariga, Lagos", campMinAge = 10, campMaxAge = 16, campCapacity = 10,
            pickupWindowStart = "16:00:00", pickupWindowEnd = "23:59:59"
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var id = (await Harness.Data(created)).GetProperty("id").GetGuid();
        await using var c = await app.Db.OpenConnectionAsync();
        await c.ExecuteAsync("UPDATE event_editions SET registration_window = 'Open' WHERE id = @id", new { id });
        if (checkin) await c.ExecuteAsync("UPDATE edition_capabilities SET enabled = 1 WHERE edition_id = @id AND capability = 'DailyCheckin'", new { id });
        return id;
    }

    private sealed record Child(Guid RegistrationId, Guid PersonId, Guid ParentPersonId, string ParentEmail, string Family);

    /// <summary>A parent registers one child at the desk, naming an emergency contact (a pick-up person) and a collector.</summary>
    private async Task<Child> Register(Guid edition, string mode = "Day", int age = 9)
    {
        var officer = await h.StaffWith("registration_officer");
        var family = $"Gate{Tag()}";
        var email = $"gate-{Tag()}@example.com";
        var response = await h.Send(HttpMethod.Post, "/api/v1/admin/registration/desk", officer.Headers, new
        {
            editionId = edition,
            contact = new { givenName = "Chioma", familyName = family, dateOfBirth = "1985-05-17", gender = "Female", email },
            children = new[]
            {
                new { givenName = "Tobi", familyName = family, dateOfBirth = Iso(Today().AddDays(-1).AddYears(-age).AddDays(-30)), gender = "Male",
                      relationship = "Parent", participationMode = mode, health = new { none = true }, mediaConsent = (bool?)true,
                      collectors = new[] { new { fullName = "Ngozi Obi", relationship = "Aunt", phone = "08012345678" } } }
            },
            emergencyContacts = new[] { new { fullName = "Emeka Obi", relationship = "Uncle", phone = "08087654321" } },
            consentCapture = "Verbal", consentsGiven = true
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var data = await Harness.Data(response);
        var reg = data.GetProperty("registrations")[0];
        return new Child(reg.GetProperty("registrationId").GetGuid(), reg.GetProperty("personId").GetGuid(), data.GetProperty("contactPersonId").GetGuid(), email, family);
    }

    private List<(string To, string Subject, string Html)> SentTo(string address)
    {
        lock (app.Email.Sent) return app.Email.Sent.Where(e => e.To == address).ToList();
    }

    private static async Task<JsonElement> Row(HttpResponseMessage response) => (await Harness.Data(response)).GetProperty("child");

    private async Task<JsonElement> Collector(Staff officer, Guid registrationId, string source)
    {
        var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/{registrationId}", officer.Headers));
        return detail.GetProperty("collectors").EnumerateArray().First(c => c.GetProperty("source").GetString() == source);
    }

    [Fact]
    public async Task A_walk_in_child_is_checked_in_and_out_and_the_parent_is_emailed_each_time()
    {
        var edition = await Edition();
        var child = await Register(edition);
        var usher = await h.StaffWith("volunteer_usher");
        var officer = await h.StaffWith("checkin_officer");

        // The usher finds the child by the parent's name and checks them in.
        var roster = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={edition}&q=Chioma {child.Family}", usher.Headers));
        roster.GetProperty("day").GetString().Should().Be(Iso(Today()));
        roster.GetProperty("isEventDay").GetBoolean().Should().BeTrue();
        var row = roster.GetProperty("rows").EnumerateArray().Should().ContainSingle().Subject;
        row.GetProperty("status").GetString().Should().Be("NotArrived");
        row.TryGetProperty("dateOfBirth", out _).Should().BeFalse();

        var checkIn = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", usher.Headers, new { broughtBy = "Chioma" });
        checkIn.StatusCode.Should().Be(HttpStatusCode.OK, await checkIn.Content.ReadAsStringAsync());
        (await Row(checkIn)).GetProperty("status").GetString().Should().Be("CheckedIn");
        (await Harness.Data(checkIn)).GetProperty("emailMessage").GetString().Should().Contain(child.ParentEmail);
        var inMail = SentTo(child.ParentEmail).Should().ContainSingle(e => e.Subject.StartsWith("Tobi has been checked in")).Subject;
        inMail.Html.Should().Contain("Brought by Chioma").And.Contain("Faith Plaza");

        var again = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", usher.Headers, new { });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(again)).Should().Be("already_checked_in");

        // An usher can check in, not release a child or see who may collect them.
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", usher.Headers, new { source = "Guardian", sourceId = child.ParentPersonId, identityVerified = true }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Get, $"{Url}/{child.RegistrationId}", usher.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // The officer sees the guardian, the family's pick-up person and the collector, and that read is logged.
        var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/{child.RegistrationId}", officer.Headers));
        detail.GetProperty("broughtBy").GetString().Should().Be("Chioma");
        var collectors = detail.GetProperty("collectors").EnumerateArray().Select(c => (c.GetProperty("source").GetString(), c.GetProperty("name").GetString())).ToList();
        collectors.Should().BeEquivalentTo([("Guardian", $"Chioma {child.Family}"), ("PickupPerson", "Emeka Obi"), ("Collector", "Ngozi Obi")]);
        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM access_logs WHERE actor_account_id = @a AND resource = 'collectors' AND subject_person_id = @p",
            new { a = officer.AccountId, p = child.PersonId })).Should().Be(1);

        // Never on a scan alone: the identity check is required, and the adult must be on the list.
        var pickup = await Collector(officer, child.RegistrationId, "PickupPerson");
        var noId = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", officer.Headers, new { source = "PickupPerson", sourceId = pickup.GetProperty("id").GetGuid() });
        noId.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(noId)).Should().Be("identity_not_verified");
        var stranger = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", officer.Headers, new { source = "PickupPerson", sourceId = Guid.NewGuid(), identityVerified = true });
        stranger.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(stranger)).Should().Be("collector_not_allowed");

        var checkOut = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", officer.Headers,
            new { source = "PickupPerson", sourceId = pickup.GetProperty("id").GetGuid(), identityVerified = true });
        checkOut.StatusCode.Should().Be(HttpStatusCode.OK, await checkOut.Content.ReadAsStringAsync());
        var outRow = await Row(checkOut);
        outRow.GetProperty("status").GetString().Should().Be("CheckedOut");
        outRow.GetProperty("collectedBy").GetString().Should().Be("Emeka Obi");
        SentTo(child.ParentEmail).Should().ContainSingle(e => e.Subject.StartsWith("Tobi has been checked out")).Which.Html.Should().Contain("Emeka Obi (Uncle)");

        var twice = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", officer.Headers,
            new { source = "Guardian", sourceId = child.ParentPersonId, identityVerified = true });
        (await Harness.Code(twice)).Should().Be("already_checked_out");
        (await Harness.Code(await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", usher.Headers, new { }))).Should().Be("already_checked_out");

        var record = await c.QuerySingleAsync<(Guid InBy, Guid OutBy, string Source, bool Verified)>(
            "SELECT checked_in_by, checked_out_by, collector_source, identity_verified FROM day_attendances WHERE registration_id = @r AND day = @d",
            new { r = child.RegistrationId, d = Today().ToDateTime(TimeOnly.MinValue) });
        record.Should().Be((usher.PersonId, officer.PersonId, "PickupPerson", true));
        (await c.QueryAsync<string>("SELECT action FROM audit_events WHERE record_id = @r AND action LIKE 'custody.%' ORDER BY seq", new { r = child.RegistrationId.ToString() }))
            .Should().Equal("custody.day_checkin", "custody.day_checkout");
    }

    [Fact]
    public async Task Each_day_is_its_own_record_and_a_child_left_from_an_earlier_day_is_a_late_pickup()
    {
        var edition = await Edition();
        var child = await Register(edition);
        var officer = await h.StaffWith("checkin_officer");
        var yesterday = Today().AddDays(-1);

        // Yesterday's check-in was never closed.
        await using (var c = await app.Db.OpenConnectionAsync())
            await c.ExecuteAsync(
                """
                INSERT INTO day_attendances(id, edition_id, registration_id, person_id, day, checked_in_at, checked_in_by, identity_verified, status, date_created, date_modified)
                VALUES (UUID(), @edition, @reg, @person, @day, UTC_TIMESTAMP(6), @staff, 0, 'Active', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))
                """, new { edition, reg = child.RegistrationId, person = child.PersonId, day = yesterday.ToDateTime(TimeOnly.MinValue), staff = officer.PersonId });

        var earlier = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={edition}&day={Iso(yesterday)}&q={child.Family}", officer.Headers));
        earlier.GetProperty("rows")[0].GetProperty("status").GetString().Should().Be("LatePickup");
        var summary = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/summary?editionId={edition}&day={Iso(yesterday)}", officer.Headers));
        summary.GetProperty("walkIn").GetProperty("latePickup").GetInt32().Should().Be(1);
        summary.GetProperty("onSite")[0].GetProperty("registrationId").GetGuid().Should().Be(child.RegistrationId);

        // Today is untouched by yesterday, and today's check-in does not close yesterday.
        var today = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={edition}&q={child.Family}", officer.Headers));
        today.GetProperty("rows")[0].GetProperty("status").GetString().Should().Be("NotArrived");
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", officer.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        var close = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", officer.Headers,
            new { source = "Guardian", sourceId = child.ParentPersonId, identityVerified = true, day = Iso(yesterday) });
        close.StatusCode.Should().Be(HttpStatusCode.OK, await close.Content.ReadAsStringAsync());
        (await Row(close)).GetProperty("status").GetString().Should().Be("CheckedOut");
        var now = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={edition}&q={child.Family}", officer.Headers));
        now.GetProperty("rows")[0].GetProperty("status").GetString().Should().Be("CheckedIn");

        (await Harness.Code(await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", officer.Headers,
            new { source = "Guardian", sourceId = child.ParentPersonId, identityVerified = true, day = Iso(Today().AddDays(1)) })))
            .Should().Be("future_day");
    }

    [Fact]
    public async Task A_camper_arrives_once_and_leaves_once_and_only_while_camp_is_approved()
    {
        var edition = await Edition();
        var child = await Register(edition, mode: "Camp", age: 12);
        var officer = await h.StaffWith("checkin_officer");
        var reviewer = await h.StaffWith("registration_officer");

        // A camper registered at the desk is approved at once; a camper whose place is later waitlisted cannot arrive.
        (await h.Send(HttpMethod.Post, $"/api/v1/admin/camp/{child.RegistrationId}/decision", reviewer.Headers, new { decision = "Waitlisted", reason = "Over capacity" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var pending = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", officer.Headers, new { });
        pending.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(pending)).Should().Be("not_checkable");
        (await h.Send(HttpMethod.Post, $"/api/v1/admin/camp/{child.RegistrationId}/decision", reviewer.Headers, new { decision = "Approved", reason = "A place opened" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var arrive = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", officer.Headers, new { });
        arrive.StatusCode.Should().Be(HttpStatusCode.OK, await arrive.Content.ReadAsStringAsync());
        SentTo(child.ParentEmail).Should().ContainSingle(e => e.Subject.StartsWith("Tobi has arrived at camp"));
        (await Harness.Code(await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", officer.Headers, new { }))).Should().Be("already_checked_in");

        // The stay spans the event: tomorrow's roster still has the camper on site, and no day record is made.
        var tomorrow = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={edition}&day={Iso(Today().AddDays(1))}&q={child.Family}", officer.Headers));
        tomorrow.GetProperty("rows")[0].GetProperty("status").GetString().Should().Be("CheckedIn");
        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM day_attendances WHERE registration_id = @r", new { r = child.RegistrationId })).Should().Be(0);
        var summary = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/summary?editionId={edition}", officer.Headers));
        summary.GetProperty("camp").GetProperty("onSite").GetInt32().Should().Be(1);

        var depart = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", officer.Headers,
            new { source = "Guardian", sourceId = child.ParentPersonId, identityVerified = true });
        depart.StatusCode.Should().Be(HttpStatusCode.OK, await depart.Content.ReadAsStringAsync());
        SentTo(child.ParentEmail).Should().ContainSingle(e => e.Subject.StartsWith("Tobi has left camp")).Which.Html.Should().Contain($"Chioma {child.Family} (Parent)");
        (await c.QueryAsync<string>("SELECT action FROM audit_events WHERE record_id = @r AND action LIKE 'custody.%' ORDER BY seq", new { r = child.RegistrationId.ToString() }))
            .Should().Equal("custody.camp_arrival", "custody.camp_departure");
    }

    [Fact]
    public async Task The_not_yet_collected_list_exports_with_the_consoles_filters_and_is_audited()
    {
        var edition = await Edition();
        var walkIn = await Register(edition);
        var camper = await Register(edition, mode: "Camp", age: 12);
        var waiting = await Register(edition);   // never arrives, so is never on the list
        var officer = await h.StaffWith("checkin_officer");
        foreach (var child in new[] { walkIn, camper })
            (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", officer.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        async Task<string> Export(string query) =>
            await (await h.Send(HttpMethod.Get, $"{Url}/onsite/export?editionId={edition}&reason=Pick-up%20check{query}", officer.Headers)).Content.ReadAsStringAsync();

        (await Harness.Code(await h.Send(HttpMethod.Get, $"{Url}/onsite/export?editionId={edition}", officer.Headers))).Should().Be("reason_required");
        var all = await Export("");
        all.Should().Contain("Name,Reference,Type,Age,Status,In since").And.Contain(walkIn.Family).And.Contain(camper.Family).And.NotContain(waiting.Family);
        all.Should().Contain("Walk-in").And.Contain("At camp");

        var campOnly = await Export("&mode=Camp");
        campOnly.Should().Contain(camper.Family).And.NotContain(walkIn.Family);
        var byName = await Export($"&q={walkIn.Family.ToLowerInvariant()}");
        byName.Should().Contain(walkIn.Family).And.NotContain(camper.Family);
        (await Export("&status=LatePickup")).Should().NotContain(walkIn.Family).And.NotContain(camper.Family);

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM audit_events WHERE action = 'checkin.onsite_exported' AND edition_id = @edition", new { edition })).Should().Be(4);
        (await h.Send(HttpMethod.Get, $"{Url}/onsite/export?editionId={edition}&reason=x", (await h.StaffWith("volunteer_usher")).Headers)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    private Task<HttpResponseMessage> ChangeMode(Harness.Session staff, Guid registrationId, string mode)
        => h.Send(HttpMethod.Post, $"/api/v1/admin/registration/{registrationId}/mode", staff.Headers, new { participationMode = mode, reason = "Parent asked at the gate" });

    [Fact]
    public async Task A_walk_in_is_changed_to_camp_keeping_the_reference_and_the_camp_place_is_approved_at_once()
    {
        var edition = await Edition();
        var child = await Register(edition, age: 12);
        var registrar = await h.StaffWith("registration_officer");

        var changed = await ChangeMode(registrar, child.RegistrationId, "Camp");
        changed.StatusCode.Should().Be(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        (await Harness.Data(changed)).GetProperty("emailMessage").GetString().Should().Contain(child.ParentEmail);
        SentTo(child.ParentEmail).Should().ContainSingle(e => e.Subject.StartsWith("Camp place confirmed: Tobi"));

        var queue = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}&q={child.Family}", registrar.Headers));
        var row = queue.GetProperty("rows").EnumerateArray().Should().ContainSingle().Subject;
        row.GetProperty("registrationId").GetGuid().Should().Be(child.RegistrationId);
        row.GetProperty("decision").GetString().Should().Be("Approved");

        // The camper can arrive straight away.
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", registrar.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Harness.Code(await ChangeMode(registrar, child.RegistrationId, "Camp"))).Should().Be("mode_unchanged");
        // A camper at camp cannot become a walk-in until they leave.
        (await Harness.Code(await ChangeMode(registrar, child.RegistrationId, "Day"))).Should().Be("at_camp");
    }

    [Fact]
    public async Task The_dashboard_trends_list_each_check_in_by_day_gender_and_age_without_names()
    {
        var edition = await Edition();
        var registrar = await h.StaffWith("registration_officer");
        var walkIn = await Register(edition, age: 7);
        var collected = await Register(edition, age: 12);
        var camper = await Register(edition, "Camp", age: 13);
        foreach (var c in new[] { walkIn, collected, camper })
            (await h.Send(HttpMethod.Post, $"{Url}/{c.RegistrationId}/in", registrar.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await h.Send(HttpMethod.Post, $"{Url}/{collected.RegistrationId}/out", registrar.Headers, new { source = "Guardian", sourceId = collected.ParentPersonId, identityVerified = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await h.Send(HttpMethod.Get, $"{Url}/trends?editionId={edition}", registrar.Headers);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().NotContain(walkIn.Family).And.NotContain("Tobi");
        var trends = await Harness.Data(response);
        trends.GetProperty("today").GetString().Should().Be(Iso(Today()));
        var rows = trends.GetProperty("rows").EnumerateArray().ToList();
        rows.Should().HaveCount(3).And.OnlyContain(r => r.GetProperty("day").GetString() == Iso(Today()) && r.GetProperty("gender").GetString() == "Male");
        rows.Where(r => r.GetProperty("mode").GetString() == "Day").Select(r => (r.GetProperty("age").GetInt32(), r.GetProperty("leftOn").ValueKind == System.Text.Json.JsonValueKind.Null))
            .Should().BeEquivalentTo([(7, true), (12, false)]);
        var stay = rows.Should().ContainSingle(r => r.GetProperty("mode").GetString() == "Camp").Subject;
        stay.GetProperty("age").GetInt32().Should().Be(13);
        stay.GetProperty("ageBand").GetString().Should().Be("10-16");

        // The rooms view: every approved camper, arrived or not, with gender and age.
        var waiting = await Register(edition, "Camp", age: 15);
        var places = (await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/trends?editionId={edition}", registrar.Headers)))
            .GetProperty("campers").EnumerateArray()
            .Select(c => (c.GetProperty("age").GetInt32(), c.GetProperty("gender").GetString(), c.GetProperty("arrivedOn").GetString())).ToList();
        places.Should().BeEquivalentTo([(13, "Male", Iso(Today())), (15, "Male", (string?)null)]);

        // Each room's occupants, named, for the room list: the 13-year-old is in boys' room 2, the 15-year-old is due in room 3.
        var room2 = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/rooms?editionId={edition}&gender=Male&room=2", registrar.Headers));
        room2.GetProperty("roomLabel").GetString().Should().Be("12 to 13");
        var occupant = room2.GetProperty("rows").EnumerateArray().Should().ContainSingle().Subject;
        occupant.GetProperty("name").GetString().Should().Be($"Tobi {camper.Family}");
        occupant.GetProperty("status").GetString().Should().Be("InRoom");
        occupant.GetProperty("parentName").GetString().Should().Be($"Chioma {camper.Family}");
        var room3 = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/rooms?editionId={edition}&gender=Male&room=3", registrar.Headers));
        room3.GetProperty("rows").EnumerateArray().Select(r => (r.GetProperty("name").GetString(), r.GetProperty("status").GetString()))
            .Should().Equal(($"Tobi {waiting.Family}", "NotArrived"));
        (await h.Send(HttpMethod.Get, $"{Url}/rooms?editionId={edition}&gender=Female&room=2", registrar.Headers)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Harness.Code(await h.Send(HttpMethod.Get, $"{Url}/rooms?editionId={edition}&gender=Male&room=9", registrar.Headers))).Should().Be("room_unknown");

        // The export needs a reason and is audited; "in room only" leaves out who has not arrived.
        (await Harness.Code(await h.Send(HttpMethod.Get, $"{Url}/rooms/export?editionId={edition}&gender=Male&room=3", registrar.Headers))).Should().Be("reason_required");
        var csv = await (await h.Send(HttpMethod.Get, $"{Url}/rooms/export?editionId={edition}&gender=Male&room=3&reason=Room%20check", registrar.Headers)).Content.ReadAsStringAsync();
        csv.Should().Contain("Room,Side,Name,Reference,Age,Status").And.Contain($"\"Tobi {waiting.Family}\"").And.Contain("Not arrived");
        var inRoom = await (await h.Send(HttpMethod.Get, $"{Url}/rooms/export?editionId={edition}&gender=Male&room=3&inRoomOnly=true&reason=Room%20check", registrar.Headers)).Content.ReadAsStringAsync();
        inRoom.Should().NotContain(waiting.Family);
        await using (var c = await app.Db.OpenConnectionAsync())
            (await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM audit_events WHERE action = 'checkin.room_exported' AND edition_id = @edition", new { edition })).Should().Be(2);

        (await h.Send(HttpMethod.Get, $"{Url}/trends?editionId={edition}", (await h.StaffWith("volunteer_usher")).Headers)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_online_registration_is_changed_to_walk_in_and_then_appears_at_the_gate()
    {
        var edition = await Edition();
        var registrar = await h.StaffWith("registration_officer");
        var child = await Register(edition, age: 7);
        var other = await Register(edition, age: 12);
        await using (var c = await app.Db.OpenConnectionAsync())
            await c.ExecuteAsync("UPDATE registrations SET participation_mode = 'Online' WHERE id IN (@a, @b)", new { a = child.RegistrationId, b = other.RegistrationId });

        async Task<int> OnRoster(Child x) => (await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={edition}&q={x.Family}", registrar.Headers)))
            .GetProperty("rows").GetArrayLength();
        (await OnRoster(child)).Should().Be(0);

        var changed = await ChangeMode(registrar, child.RegistrationId, "Day");
        changed.StatusCode.Should().Be(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        (await Harness.Data(changed)).GetProperty("emailMessage").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await OnRoster(child)).Should().Be(1);
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", registrar.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        // Online can also go straight to camp, approved at once; nothing moves back to online.
        (await ChangeMode(registrar, other.RegistrationId, "Camp")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await OnRoster(other)).Should().Be(1);
        (await Harness.Code(await ChangeMode(registrar, other.RegistrationId, "Online"))).Should().Be("mode_not_switchable");
    }

    [Fact]
    public async Task Changing_to_camp_respects_check_in_the_camp_age_range_capacity_and_permissions()
    {
        var edition = await Edition();
        var registrar = await h.StaffWith("registration_officer");

        // Checked in as a walk-in today: check out first.
        var child = await Register(edition, age: 12);
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", registrar.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Harness.Code(await ChangeMode(registrar, child.RegistrationId, "Camp"))).Should().Be("checked_in_today");
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", registrar.Headers, new { source = "Guardian", sourceId = child.ParentPersonId, identityVerified = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await ChangeMode(registrar, child.RegistrationId, "Camp")).StatusCode.Should().Be(HttpStatusCode.OK);

        var tooYoung = await Register(edition, age: 8);
        (await Harness.Code(await ChangeMode(registrar, tooYoung.RegistrationId, "Camp"))).Should().Be("camp_age_ineligible");

        var another = await Register(edition, age: 11);
        (await h.Send(HttpMethod.Post, $"/api/v1/admin/registration/{another.RegistrationId}/mode", (await h.StaffWith("checkin_officer")).Headers,
            new { participationMode = "Camp", reason = "x" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await using (var c = await app.Db.OpenConnectionAsync())
            await c.ExecuteAsync("UPDATE event_editions SET camp_capacity = 1 WHERE id = @edition", new { edition });
        (await Harness.Code(await ChangeMode(registrar, another.RegistrationId, "Camp"))).Should().Be("camp_full");

        // And back: a camper who has not arrived can become a walk-in again.
        (await ChangeMode(registrar, child.RegistrationId, "Day")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Only_a_supervisor_releases_a_child_to_an_adult_on_no_list_and_undoes_a_step()
    {
        var edition = await Edition();
        var child = await Register(edition);
        var officer = await h.StaffWith("checkin_officer");
        var supervisor = await h.StaffWith("child_safety_officer");
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", officer.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        var unlisted = new { source = "Unlisted", identityVerified = true, unlistedName = "Bola Ade", unlistedRelationship = "Neighbour", reason = "Mother phoned the safety officer" };
        var byOfficer = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", officer.Headers, unlisted);
        byOfficer.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(byOfficer)).Should().Be("supervisor_required");
        (await Harness.Code(await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", supervisor.Headers,
            new { source = "Unlisted", identityVerified = true, unlistedName = "Bola Ade" }))).Should().Be("unlisted_details_required");

        var released = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", supervisor.Headers, unlisted);
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        await using var c = await app.Db.OpenConnectionAsync();
        (await c.QuerySingleAsync<(Guid?, string?)>("SELECT release_approved_by, release_reason FROM day_attendances WHERE registration_id = @r", new { r = child.RegistrationId }))
            .Should().Be(((Guid?)supervisor.PersonId, "Mother phoned the safety officer"));
        SentTo(child.ParentEmail).Should().Contain(e => e.Subject.StartsWith("Tobi has been checked out") && e.Html.Contains("Bola Ade (Neighbour)"));

        // Undo: officers cannot; a supervisor undoes the checkout, then the check-in, with a reason each time.
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/reverse", officer.Headers, new { reason = "Mistake" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var undoOut = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/reverse", supervisor.Headers, new { reason = "Wrong child" });
        undoOut.StatusCode.Should().Be(HttpStatusCode.OK, await undoOut.Content.ReadAsStringAsync());
        (await Harness.Data(undoOut)).GetProperty("status").GetString().Should().Be("CheckedIn");
        var undoIn = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/reverse", supervisor.Headers, new { reason = "Wrong child" });
        (await Harness.Data(undoIn)).GetProperty("status").GetString().Should().Be("NotArrived");
        (await Harness.Code(await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/reverse", supervisor.Headers, new { reason = "Again" }))).Should().Be("nothing_to_reverse");

        var trail = (await c.QueryAsync<(string Action, string Detail)>("SELECT action, detail FROM audit_events WHERE record_id = @r AND action LIKE 'custody.%' ORDER BY seq",
            new { r = child.RegistrationId.ToString() })).ToList();
        trail.Select(t => t.Action).Should().Equal("custody.day_checkin", "custody.day_checkout", "custody.day_checkout_reversed", "custody.day_checkin_reversed");
        trail[2].Detail.Should().Contain("Bola Ade");   // what was undone stays in the trail
    }

    [Fact]
    public async Task Two_officers_releasing_the_same_child_at_once_only_one_succeeds()
    {
        var edition = await Edition();
        var child = await Register(edition);
        var a = await h.StaffWith("checkin_officer");
        var b = await h.StaffWith("checkin_officer");
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", a.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        var body = new { source = "Guardian", sourceId = child.ParentPersonId, identityVerified = true };
        var results = await Task.WhenAll(
            h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", a.Headers, body),
            h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", b.Headers, body));
        results.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        results.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(1);
    }

    [Fact]
    public async Task Check_in_needs_the_switch_on_an_event_day_and_a_child_on_the_roster()
    {
        var off = await Edition(checkin: false);
        var offChild = await Register(off);
        var officer = await h.StaffWith("checkin_officer");
        var r = await h.Send(HttpMethod.Post, $"{Url}/{offChild.RegistrationId}/in", officer.Headers, new { });
        r.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(r)).Should().Be("checkin_off");
        (await Harness.Code(await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={off}", officer.Headers))).Should().Be("checkin_off");

        var later = await Edition(startOffset: 5);
        var laterChild = await Register(later);
        (await Harness.Code(await h.Send(HttpMethod.Post, $"{Url}/{laterChild.RegistrationId}/in", officer.Headers, new { }))).Should().Be("not_event_day");

        // A 17-year-old walk-in comes and goes on their own; a 17-year-old camper is checked in like every other camper.
        var edition = await Edition();
        var teen = await Register(edition, age: 17);
        (await Harness.Code(await h.Send(HttpMethod.Post, $"{Url}/{teen.RegistrationId}/in", officer.Headers, new { }))).Should().Be("not_on_roster");
        var teenCamper = await Register(edition, mode: "Camp", age: 17);
        var roster = await Harness.Data(await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={edition}&q={teenCamper.Family}", officer.Headers));
        roster.GetProperty("rows").EnumerateArray().Should().ContainSingle(x => x.GetProperty("registrationId").GetGuid() == teenCamper.RegistrationId);
        var arrived = await h.Send(HttpMethod.Post, $"{Url}/{teenCamper.RegistrationId}/in", officer.Headers, new { });
        arrived.StatusCode.Should().Be(HttpStatusCode.OK, await arrived.Content.ReadAsStringAsync());

        // Permissions are per edition.
        var scoped = await h.NewUser("admin", "s");
        await h.Grant(scoped.AccountId, "checkin_officer", off);
        await h.VerifyMfa(scoped);
        var child = await Register(edition);
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", scoped.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={edition}", scoped.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_registration_officer_runs_check_in_as_a_supervisor()
    {
        var edition = await Edition();
        var child = await Register(edition);
        var registrar = await h.StaffWith("registration_officer");

        (await h.Send(HttpMethod.Get, $"{Url}/roster?editionId={edition}", registrar.Headers)).StatusCode.Should().Be(HttpStatusCode.OK);
        var checkIn = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", registrar.Headers, new { broughtBy = "Chioma" });
        checkIn.StatusCode.Should().Be(HttpStatusCode.OK, await checkIn.Content.ReadAsStringAsync());
        (await h.Send(HttpMethod.Get, $"{Url}/{child.RegistrationId}", registrar.Headers)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Harness.Data(checkIn)).GetProperty("emailMessage").GetString().Should().Be($"The parent was emailed at {child.ParentEmail}.");
        SentTo(child.ParentEmail).Should().ContainSingle(e => e.Subject.StartsWith("Tobi has been checked in"))
            .Which.Html.Should().Contain("Brought by Chioma");

        // A supervisor step: undo the check-in, then check the child in again.
        var undo = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/reverse", registrar.Headers, new { reason = "Wrong child" });
        undo.StatusCode.Should().Be(HttpStatusCode.OK, await undo.Content.ReadAsStringAsync());
        (await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/in", registrar.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        // The other supervisor step: release the child to an adult who is not on the list.
        var released = await h.Send(HttpMethod.Post, $"{Url}/{child.RegistrationId}/out", registrar.Headers,
            new { source = "Unlisted", identityVerified = true, unlistedName = "Bola Ade", unlistedRelationship = "Neighbour", reason = "Mother phoned the desk" });
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        SentTo(child.ParentEmail).Should().ContainSingle(e => e.Subject.StartsWith("Tobi has been checked out")).Which.Html.Should().Contain("Bola Ade (Neighbour)");
    }
}
