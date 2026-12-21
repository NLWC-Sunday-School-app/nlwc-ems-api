using System.Net;
using Dapper;
using Staff = nlwc.ems.Tests.Integration.Harness.Session;

namespace nlwc.ems.Tests.Integration;

[Collection("app")]
public sealed class StaffReviewTests(TestApp app)
{
    private readonly Harness h = new(app);

    private async Task<Staff> Adult(string family, string given = "Ada", string dob = "1990-05-17")
    {
        var u = await h.NewUser();
        (await h.Send(HttpMethod.Put, "/api/v1/profile", u.Headers, new { givenName = given, familyName = family, dateOfBirth = dob })).StatusCode.Should().Be(HttpStatusCode.OK);
        return u;
    }

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    // ---- people ----
    [Fact]
    public async Task People_search_and_detail_need_people_access()
    {
        var family = $"Searchable{Tag()}";
        var person = await Adult(family);
        var officer = await h.StaffWith("registration_officer");
        var outsider = await h.NewUser();

        var found = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person?q={family.ToLowerInvariant()}", officer.Headers));
        found.GetProperty("count").GetInt32().Should().Be(1);
        found.GetProperty("data")[0].GetProperty("id").GetGuid().Should().Be(person.PersonId);
        (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/admin/person?q=%25", officer.Headers))).GetProperty("count").GetInt32().Should().Be(0);   // % is not a wildcard

        var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{person.PersonId}", officer.Headers));
        detail.GetProperty("person").GetProperty("familyName").GetString().Should().Be(family);
        detail.GetProperty("email").GetString().Should().Be(person.Email);   // staff who can correct contact details see them

        // Staff who may only look at people (here a view-only grant) do not see how to reach them.
        var viewer = await h.NewUser("admin", "s");
        var viewerRole = $"test_people_viewer_{Tag()}";   // test_ roles are left out of the seed count
        await using (var c = await app.Db.OpenConnectionAsync())
        {
            var roleId = Guid.NewGuid();
            await c.ExecuteAsync("INSERT INTO roles (id, `key`, name, status, date_created, date_modified) VALUES (@roleId, @viewerRole, 'People viewer', 'Active', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))",
                new { roleId, viewerRole });
            await c.ExecuteAsync("INSERT INTO role_permissions (id, role_id, resource, level, status, date_created, date_modified) VALUES (UUID(), @roleId, 'people', 'view', 'Active', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))", new { roleId });
        }
        await h.Grant(viewer.AccountId, viewerRole);
        await h.VerifyMfa(viewer);
        var limited = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{person.PersonId}", viewer.Headers));
        limited.ToString().Should().NotContain(person.Email);

        (await h.Send(HttpMethod.Get, "/api/v1/admin/person", outsider.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{Guid.NewGuid()}", officer.Headers)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_guardian_and_their_dependant_see_each_other_in_the_detail()
    {
        var guardian = await Adult($"Guard{Tag()}");
        var kid = await h.Send(HttpMethod.Post, "/api/v1/dependant", guardian.Headers,
            new { givenName = "Tobi", familyName = "Obi", dateOfBirth = "2017-05-01", gender = "Male", relationship = "Parent" });
        var kidId = (await Harness.Data(kid)).GetProperty("id").GetGuid();
        var officer = await h.StaffWith("registration_officer");

        var asGuardian = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{guardian.PersonId}", officer.Headers));
        asGuardian.GetProperty("relations").EnumerateArray().Should().ContainSingle(r => r.GetProperty("relation").GetString() == "Dependant" && r.GetProperty("personId").GetGuid() == kidId);
        var asKid = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{kidId}", officer.Headers));
        asKid.GetProperty("relations").EnumerateArray().Should().ContainSingle(r => r.GetProperty("relation").GetString() == "Guardian" && r.GetProperty("personId").GetGuid() == guardian.PersonId);
    }

    [Fact]
    public async Task Look_alikes_are_offered_until_staff_say_they_are_different_people()
    {
        var family = $"Twin{Tag()}";
        var a = await Adult(family, "Adaeze");
        var b = await Adult(family, "Ada");
        var different = await Adult(family, "Zainab");   // same birthday and family name, but a different first name
        var officer = await h.StaffWith("registration_officer");
        var viewer = await h.StaffWith("auditor");   // can't edit people

        async Task<List<(Guid, Guid)>> Mine() => (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/admin/person/duplicates", officer.Headers))).EnumerateArray()
            .Select(p => (p.GetProperty("a").GetProperty("id").GetGuid(), p.GetProperty("b").GetProperty("id").GetGuid()))
            .Where(p => new[] { a.PersonId, b.PersonId, different.PersonId }.Contains(p.Item1)).ToList();

        var offered = await Mine();
        offered.Should().ContainSingle();
        new[] { offered[0].Item1, offered[0].Item2 }.Should().BeEquivalentTo([a.PersonId, b.PersonId]);

        var url = "/api/v1/admin/person/duplicates/dismiss";
        (await h.Send(HttpMethod.Post, url, viewer.Headers, new { personAId = a.PersonId, personBId = b.PersonId, reason = "Different" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Post, url, officer.Headers, new { personAId = a.PersonId, personBId = a.PersonId, reason = "Same" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await h.Send(HttpMethod.Post, url, officer.Headers, new { personAId = a.PersonId, personBId = b.PersonId, reason = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await h.Send(HttpMethod.Post, url, officer.Headers, new { personAId = b.PersonId, personBId = a.PersonId, reason = "Cousins, not the same person" })).StatusCode.Should().Be(HttpStatusCode.OK);   // either way round
        (await Mine()).Should().BeEmpty();
        var again = await h.Send(HttpMethod.Post, url, officer.Headers, new { personAId = a.PersonId, personBId = b.PersonId, reason = "Again" });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(again)).Should().Be("already_reviewed");
    }

    // ---- merging ----
    private async Task<Guid> OpenEdition()
    {
        var admin = await h.StaffWith("super_admin");
        var tag = Tag();
        var created = await h.Send(HttpMethod.Post, "/api/v1/edition", admin.Headers, new
        {
            templateCode = "BB", slug = $"bb-{tag}", code = $"M{tag[..4]}", name = $"Merge test {tag}", startsOn = "2026-12-21", endsOn = "2026-12-23", venueName = "Faith Plaza"
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var edition = (await Harness.Data(created)).GetProperty("id").GetGuid();
        await using var c = await app.Db.OpenConnectionAsync();
        await c.ExecuteAsync("UPDATE event_editions SET registration_window = 'Open' WHERE id = @edition", new { edition });
        return edition;
    }

    private async Task<Guid> Child(Staff guardian, string family, string given = "Tobi", string dob = "2017-05-01") =>
        (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", guardian.Headers,
            new { givenName = given, familyName = family, dateOfBirth = dob, gender = "Male", relationship = "Parent" }))).GetProperty("id").GetGuid();

    private async Task<Guid> Register(Staff guardian, Guid edition, Guid person)
    {
        var r = await h.Send(HttpMethod.Post, "/api/v1/registration", guardian.Headers, new { editionId = edition, personId = person, participationMode = "Day" });
        r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        return (await Harness.Data(r)).GetProperty("id").GetGuid();
    }

    private const string MergeUrl = "/api/v1/admin/person/duplicates/merge";

    [Fact]
    public async Task A_child_recorded_by_two_guardians_is_merged_into_one_record()
    {
        var family = $"Merge{Tag()}";
        var mum = await Adult($"Mum{Tag()}");
        var dad = await Adult($"Dad{Tag()}");
        var keep = await Child(mum, family);
        var drop = await Child(dad, family);
        var cousin = await Child(dad, family, "Tobias");   // looks like both, but staff already said it isn't the dropped one
        var edition = await OpenEdition();
        var registration = await Register(dad, edition, drop);
        var officer = await h.StaffWith("registration_officer");
        var admin = await h.StaffWith("super_admin");
        (await h.Send(HttpMethod.Post, "/api/v1/admin/person/duplicates/dismiss", officer.Headers, new { personAId = drop, personBId = cousin, reason = "Cousin" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var body = new { survivorPersonId = keep, mergedPersonId = drop, reason = "Same child, both parents added him" };
        (await h.Send(HttpMethod.Post, MergeUrl, officer.Headers, body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);   // people:edit is not enough
        var merged = await h.Send(HttpMethod.Post, MergeUrl, admin.Headers, body);
        merged.StatusCode.Should().Be(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());
        (await Harness.Data(merged)).GetProperty("moved").GetProperty("registrations").GetInt32().Should().Be(1);

        // One child left: both parents see him, and he has the registration.
        var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{keep}", officer.Headers));
        detail.GetProperty("relations").EnumerateArray().Where(r => r.GetProperty("relation").GetString() == "Guardian").Select(r => r.GetProperty("personId").GetGuid())
            .Should().BeEquivalentTo([mum.PersonId, dad.PersonId]);
        detail.GetProperty("registrations").EnumerateArray().Should().ContainSingle(r => r.GetProperty("id").GetGuid() == registration);
        foreach (var parent in new[] { mum, dad })
            (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/dependant", parent.Headers))).EnumerateArray().Select(d => d.GetProperty("personId").GetGuid())
                .Should().Contain(keep).And.NotContain(drop);

        // The dropped record is a pointer, out of search and out of the look-alike list; the cousin dismissal carried over.
        var old = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{drop}", officer.Headers));
        old.GetProperty("mergedInto").GetProperty("personId").GetGuid().Should().Be(keep);
        var found = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person?q={family}", officer.Headers));
        found.GetProperty("data").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).Should().BeEquivalentTo([keep, cousin]);
        var pairs = (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/admin/person/duplicates", officer.Headers))).EnumerateArray()
            .SelectMany(p => new[] { p.GetProperty("a").GetProperty("id").GetGuid(), p.GetProperty("b").GetProperty("id").GetGuid() });
        pairs.Should().NotContain([keep, drop, cousin]);

        await using (var c = await app.Db.OpenConnectionAsync())
            (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM audit_events WHERE action = 'person.merged' AND record_id = @id", new { id = keep.ToString() })).Should().Be(1);

        var again = await h.Send(HttpMethod.Post, MergeUrl, admin.Headers, body);
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(again)).Should().Be("already_merged");
    }

    [Fact]
    public async Task A_child_a_parent_entered_twice_ends_up_listed_once_under_that_parent()
    {
        var family = $"Twice{Tag()}";
        var mum = await Adult($"Mum{Tag()}");
        var keep = await Child(mum, family);
        var drop = await Child(mum, family);
        var admin = await h.StaffWith("super_admin");

        var merged = await h.Send(HttpMethod.Post, MergeUrl, admin.Headers, new { survivorPersonId = keep, mergedPersonId = drop, reason = "Entered twice" });
        merged.StatusCode.Should().Be(HttpStatusCode.OK, await merged.Content.ReadAsStringAsync());

        (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/dependant", mum.Headers))).EnumerateArray().Select(d => d.GetProperty("personId").GetGuid())
            .Where(id => id == keep || id == drop).Should().Equal(keep);
        var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{keep}", admin.Headers));
        detail.GetProperty("relations").EnumerateArray().Should().ContainSingle(r => r.GetProperty("relation").GetString() == "Guardian");

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM guardian_authorizations WHERE dependant_person_id = @keep AND revoked_at IS NULL", new { keep })).Should().Be(1);
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM guardian_authorizations WHERE dependant_person_id = @keep AND revoked_at IS NOT NULL", new { keep })).Should().Be(1);   // the duplicate's, kept as history
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM person_relationships WHERE from_person_id = @drop OR to_person_id = @drop", new { drop })).Should().Be(0);
    }

    [Fact]
    public async Task A_merge_that_would_lose_something_is_refused_and_changes_nothing()
    {
        var admin = await h.StaffWith("super_admin");
        async Task Refused(Guid survivor, Guid merged, HttpStatusCode status, string code)
        {
            var r = await h.Send(HttpMethod.Post, MergeUrl, admin.Headers, new { survivorPersonId = survivor, mergedPersonId = merged, reason = "Test" });
            r.StatusCode.Should().Be(status, await r.Content.ReadAsStringAsync());
            (await Harness.Code(r)).Should().Be(code);
        }

        var family = $"Refuse{Tag()}";
        var one = await Adult(family);
        var two = await Adult(family);
        await Refused(one.PersonId, two.PersonId, HttpStatusCode.Conflict, "both_have_accounts");
        await Refused(one.PersonId, one.PersonId, HttpStatusCode.BadRequest, "same_person");
        await Refused(admin.PersonId, one.PersonId, HttpStatusCode.Conflict, "own_record");

        var mum = await Adult($"Mum{Tag()}");
        var dad = await Adult($"Dad{Tag()}");
        var a = await Child(mum, family);
        var b = await Child(dad, family);
        var older = await Child(dad, family, dob: "2016-05-01");
        await Refused(a, older, HttpStatusCode.BadRequest, "different_birth_dates");

        var edition = await OpenEdition();
        await Register(mum, edition, a);
        var registration = await Register(dad, edition, b);
        await Refused(a, b, HttpStatusCode.Conflict, "registration_clash");

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<Guid>("SELECT person_id FROM registrations WHERE id = @registration", new { registration })).Should().Be(b);
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM people WHERE id = @b AND merged_into_person_id IS NULL", new { b })).Should().Be(1);
    }

    // ---- spouses ----
    [Fact]
    public async Task Staff_pair_two_adult_spouses_and_can_remove_the_link()
    {
        var husband = await Adult($"Pair{Tag()}", "Emeka", "1985-03-02");
        var wife = await Adult($"Pair{Tag()}", "Ngozi", "1987-09-09");
        var third = await Adult($"Pair{Tag()}", "Chidi", "1988-01-01");
        var officer = await h.StaffWith("registration_officer");
        var viewer = await h.StaffWith("auditor");
        var pair = $"/api/v1/admin/person/{husband.PersonId}/spouse";

        (await h.Send(HttpMethod.Post, pair, viewer.Headers, new { spousePersonId = wife.PersonId, reason = "Married" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Post, pair, officer.Headers, new { spousePersonId = husband.PersonId, reason = "Self" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await h.Send(HttpMethod.Post, pair, officer.Headers, new { spousePersonId = wife.PersonId, reason = "Marriage certificate seen" })).StatusCode.Should().Be(HttpStatusCode.OK);

        foreach (var (p, other) in new[] { (husband, wife), (wife, husband) })
        {
            var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{p.PersonId}", officer.Headers));
            detail.GetProperty("relations").EnumerateArray().Should().ContainSingle(r => r.GetProperty("relation").GetString() == "Spouse" && r.GetProperty("personId").GetGuid() == other.PersonId);
        }
        var taken = await h.Send(HttpMethod.Post, $"/api/v1/admin/person/{third.PersonId}/spouse", officer.Headers, new { spousePersonId = wife.PersonId, reason = "Second spouse?" });
        taken.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(taken)).Should().Be("already_paired");

        var remove = $"/api/v1/admin/person/{husband.PersonId}/spouse/remove";
        (await h.Send(HttpMethod.Post, remove, officer.Headers, new { reason = "Entered in error" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/person/{wife.PersonId}", officer.Headers))).GetProperty("relations").GetArrayLength().Should().Be(0);
        (await h.Send(HttpMethod.Post, remove, officer.Headers, new { reason = "Again" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM audit_events WHERE action IN ('spouse.paired','spouse.unpaired') AND record_id = @id", new { id = husband.PersonId.ToString() })).Should().Be(2);
    }

    [Fact]
    public async Task A_child_cannot_be_paired_as_a_spouse()
    {
        var parent = await Adult($"Kid{Tag()}");
        var adult = await Adult($"Kid{Tag()}", "Emeka");
        var kid = await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", parent.Headers,
            new { givenName = "Tobi", familyName = "Obi", dateOfBirth = "2017-05-01", gender = "Male", relationship = "Parent" }));
        var officer = await h.StaffWith("registration_officer");
        var response = await h.Send(HttpMethod.Post, $"/api/v1/admin/person/{adult.PersonId}/spouse", officer.Headers, new { spousePersonId = kid.GetProperty("id").GetGuid(), reason = "No" });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(response)).Should().Be("spouse_must_be_adult");
    }

    // ---- camp review ----
    private async Task<(Guid Edition, Staff Family, Guid RegistrationA, Guid RegistrationB)> CampEdition(int? capacity, int kids = 2)
    {
        var admin = await h.StaffWith("super_admin");
        var tag = Tag();
        var created = await h.Send(HttpMethod.Post, "/api/v1/edition", admin.Headers, new
        {
            templateCode = "BB", slug = $"bb-{tag}", code = $"C{tag[..4]}", name = "Bible Bootcamp 2026", startsOn = "2026-12-21", endsOn = "2026-12-23",
            venueName = "Faith Plaza", campMinAge = 10, campMaxAge = 16, campCapacity = capacity
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var edition = (await Harness.Data(created)).GetProperty("id").GetGuid();
        await using (var c = await app.Db.OpenConnectionAsync())
            await c.ExecuteAsync("UPDATE event_editions SET registration_window = 'Open' WHERE id = @edition", new { edition });

        var family = await Adult($"Camp{Tag()}");
        var ids = new List<Guid>();
        for (var i = 0; i < kids; i++)
        {
            var kid = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", family.Headers,
                new { givenName = $"Kid{i}", familyName = "Camper", dateOfBirth = "2014-06-01", gender = "Male", relationship = "Parent" }))).GetProperty("id").GetGuid();
            var registration = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/registration", family.Headers, new { editionId = edition, personId = kid, participationMode = "Camp" }))).GetProperty("id").GetGuid();
            (await h.Send(HttpMethod.Post, "/api/v1/emergency-contacts", family.Headers, new { fullName = "Ngozi Obi", relationship = "Aunt", phone = "08012345678" })).StatusCode.Should().Be(HttpStatusCode.OK);
            (await h.Send(HttpMethod.Put, $"/api/v1/registration/{registration}/health", family.Headers, new { none = true })).StatusCode.Should().Be(HttpStatusCode.OK);
            foreach (var kind in new[] { "Terms", "GuardianAuthorization", "MedicalEmergency" })
                (await h.Send(HttpMethod.Put, $"/api/v1/registration/{registration}/consent/{kind}", family.Headers, new { accepted = true })).StatusCode.Should().Be(HttpStatusCode.OK);
            (await h.Send(HttpMethod.Post, $"/api/v1/registration/{registration}/submit", family.Headers, new { })).StatusCode.Should().Be(HttpStatusCode.OK);
            ids.Add(registration);
        }
        return (edition, family, ids[0], ids.Count > 1 ? ids[1] : ids[0]);
    }

    [Fact]
    public async Task The_camp_queue_lists_requests_with_no_decision_and_hides_flags_without_access()
    {
        var (edition, _, a, _) = await CampEdition(capacity: 10);
        var officer = await h.StaffWith("registration_officer");   // health:flags
        var finance = await h.StaffWith("finance_officer");       // no flags

        var queue = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}", officer.Headers));
        queue.GetProperty("capacity").GetInt32().Should().Be(10);
        queue.GetProperty("approved").GetInt32().Should().Be(0);
        var rows = queue.GetProperty("rows").EnumerateArray().ToList();
        rows.Should().HaveCount(2);
        rows.Should().OnlyContain(r => r.GetProperty("decision").ValueKind == System.Text.Json.JsonValueKind.Null && r.GetProperty("guardianConsentGiven").GetBoolean() && r.GetProperty("age").GetInt32() == 12);
        rows.Should().Contain(r => r.GetProperty("registrationId").GetGuid() == a);

        var asFinance = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}", finance.Headers));
        asFinance.GetProperty("rows")[0].GetProperty("hasHealthFlags").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}", (await h.NewUser()).Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_camp_queue_is_paged_and_counts_approvals_across_every_page()
    {
        var (edition, _, a, b) = await CampEdition(capacity: 10, kids: 3);
        var officer = await h.StaffWith("registration_officer");
        (await h.Send(HttpMethod.Post, $"/api/v1/admin/camp/{a}/decision", officer.Headers, new { decision = "Approved", reason = "Fit to camp" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var first = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}&page=0&max=2", officer.Headers));
        first.GetProperty("count").GetInt32().Should().Be(3);
        first.GetProperty("page").GetInt32().Should().Be(0);
        first.GetProperty("max").GetInt32().Should().Be(2);
        first.GetProperty("approved").GetInt32().Should().Be(1);
        first.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("registrationId").GetGuid()).Should().Equal(a, b);

        var second = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}&page=1&max=2", officer.Headers));
        second.GetProperty("rows").GetArrayLength().Should().Be(1);
        second.GetProperty("approved").GetInt32().Should().Be(1);
        second.GetProperty("rows")[0].GetProperty("registrationId").GetGuid().Should().NotBe(a).And.NotBe(b);
    }

    [Fact]
    public async Task Approval_needs_capacity_and_room_but_waitlisting_does_not()
    {
        var (edition, _, a, b) = await CampEdition(capacity: null);
        var officer = await h.StaffWith("registration_officer");
        var viewer = await h.StaffWith("finance_officer");   // can view, cannot edit
        string Decide(Guid id) => $"/api/v1/admin/camp/{id}/decision";

        (await h.Send(HttpMethod.Post, Decide(a), viewer.Headers, new { decision = "Approved", reason = "Fit" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Post, Decide(a), officer.Headers, new { decision = "Approved", reason = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var noCapacity = await h.Send(HttpMethod.Post, Decide(a), officer.Headers, new { decision = "Approved", reason = "Fit to camp" });
        noCapacity.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(noCapacity)).Should().Be("camp_capacity_not_set");
        (await h.Send(HttpMethod.Post, Decide(a), officer.Headers, new { decision = "Waitlisted", reason = "Capacity not set yet" })).StatusCode.Should().Be(HttpStatusCode.OK);

        await using var c = await app.Db.OpenConnectionAsync();
        await c.ExecuteAsync("UPDATE event_editions SET camp_capacity = 1 WHERE id = @edition", new { edition });
        (await h.Send(HttpMethod.Post, Decide(a), officer.Headers, new { decision = "Approved", reason = "Space now" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await h.Send(HttpMethod.Post, Decide(a), officer.Headers, new { decision = "Approved", reason = "Re-saving the same place" })).StatusCode.Should().Be(HttpStatusCode.OK);   // keeps its own place
        var full = await h.Send(HttpMethod.Post, Decide(b), officer.Headers, new { decision = "Approved", reason = "One more" });
        full.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(full)).Should().Be("camp_full");
        (await h.Send(HttpMethod.Post, Decide(b), officer.Headers, new { decision = "Waitlisted", reason = "Camp is full" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var queue = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}", officer.Headers));
        queue.GetProperty("approved").GetInt32().Should().Be(1);
        var rows = queue.GetProperty("rows").EnumerateArray().ToDictionary(r => r.GetProperty("registrationId").GetGuid());
        rows[a].GetProperty("decision").GetString().Should().Be("Approved");
        rows[b].GetProperty("decision").GetString().Should().Be("Waitlisted");
        rows[b].GetProperty("decisionReason").GetString().Should().Be("Camp is full");

        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM camp_decisions WHERE registration_id = @a", new { a })).Should().Be(3);   // every decision stays on record
        (await h.Send(HttpMethod.Post, Decide(Guid.NewGuid()), officer.Headers, new { decision = "Declined", reason = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Many_requests_can_be_decided_at_once_all_or_nothing()
    {
        var (edition, _, a, b) = await CampEdition(capacity: 2, kids: 3);
        var officer = await h.StaffWith("registration_officer");
        var viewer = await h.StaffWith("finance_officer");
        const string Url = "/api/v1/admin/camp/decisions";
        var queue = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}", officer.Headers));
        var all = queue.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("registrationId").GetGuid()).ToList();
        var third = all.Single(id => id != a && id != b);
        await using var c = await app.Db.OpenConnectionAsync();
        Task<int> Decisions() => c.ExecuteScalarAsync<int>("SELECT count(*) FROM camp_decisions WHERE registration_id IN @all", new { all });

        (await h.Send(HttpMethod.Post, Url, viewer.Headers, new { editionId = edition, registrationIds = all, decision = "Waitlisted", reason = "x" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Post, Url, officer.Headers, new { editionId = edition, registrationIds = Array.Empty<Guid>(), decision = "Waitlisted", reason = "x" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Three cannot fit in two places: nobody is approved.
        var tooMany = await h.Send(HttpMethod.Post, Url, officer.Headers, new { editionId = edition, registrationIds = all, decision = "Approved", reason = "Fit to camp" });
        tooMany.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(tooMany)).Should().Be("camp_full");
        (await Decisions()).Should().Be(0);

        // One unknown request spoils the whole selection.
        var stranger = await h.Send(HttpMethod.Post, Url, officer.Headers, new { editionId = edition, registrationIds = new[] { a, Guid.NewGuid() }, decision = "Waitlisted", reason = "x" });
        stranger.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(stranger)).Should().Be("camp_not_reviewable");
        (await Decisions()).Should().Be(0);

        var approved = await Harness.Data(await h.Send(HttpMethod.Post, Url, officer.Headers, new { editionId = edition, registrationIds = new[] { a, b }, decision = "Approved", reason = "Fit to camp" }));
        approved.GetProperty("decided").GetInt32().Should().Be(2);
        approved.GetProperty("unchanged").GetInt32().Should().Be(0);
        approved.GetProperty("emailMessages").GetArrayLength().Should().Be(2);

        // Re-approving the two approved ones fits (they keep their places) and records nothing new; the third still does not fit.
        var again = await Harness.Data(await h.Send(HttpMethod.Post, Url, officer.Headers, new { editionId = edition, registrationIds = new[] { a, b }, decision = "Approved", reason = "Still fit" }));
        again.GetProperty("decided").GetInt32().Should().Be(0);
        again.GetProperty("unchanged").GetInt32().Should().Be(2);
        (await Harness.Code(await h.Send(HttpMethod.Post, Url, officer.Headers, new { editionId = edition, registrationIds = new[] { a, third }, decision = "Approved", reason = "x" }))).Should().Be("camp_full");

        var waitlisted = await Harness.Data(await h.Send(HttpMethod.Post, Url, officer.Headers, new { editionId = edition, registrationIds = new[] { b, third }, decision = "Waitlisted", reason = "Camp is full" }));
        waitlisted.GetProperty("decided").GetInt32().Should().Be(2);
        (await Decisions()).Should().Be(4);

        var after = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}", officer.Headers));
        after.GetProperty("approved").GetInt32().Should().Be(1);
        var rows = after.GetProperty("rows").EnumerateArray().ToDictionary(r => r.GetProperty("registrationId").GetGuid());
        rows[a].GetProperty("decision").GetString().Should().Be("Approved");
        rows[b].GetProperty("decision").GetString().Should().Be("Waitlisted");
        rows[third].GetProperty("decisionReason").GetString().Should().Be("Camp is full");
    }

    [Fact]
    public async Task Only_a_submitted_camp_request_can_be_reviewed()
    {
        var (edition, family, a, _) = await CampEdition(capacity: 5, kids: 1);
        var officer = await h.StaffWith("registration_officer");
        // A confirmed registration can't be cancelled by its owner any more; staff still can.
        var owner = await h.Send(HttpMethod.Post, $"/api/v1/registration/{a}/cancel", family.Headers, new { reason = "Changed mind" });
        owner.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(owner)).Should().Be("registration_not_cancellable");
        var admin = await h.StaffWith("super_admin");
        (await h.Send(HttpMethod.Post, $"/api/v1/admin/registration/{a}/cancel", admin.Headers, new { reason = "Changed mind" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var response = await h.Send(HttpMethod.Post, $"/api/v1/admin/camp/{a}/decision", officer.Headers, new { decision = "Approved", reason = "Fit" });
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(response)).Should().Be("camp_not_reviewable");
        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/camp?editionId={edition}", officer.Headers))).GetProperty("rows").GetArrayLength().Should().Be(0);
    }
}
