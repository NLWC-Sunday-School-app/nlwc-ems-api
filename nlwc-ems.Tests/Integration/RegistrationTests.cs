using System.Net;
using System.Text.RegularExpressions;
using Dapper;
using Staff = nlwc.ems.Tests.Integration.Harness.Session;

namespace nlwc.ems.Tests.Integration;

[Collection("app")]
public sealed class RegistrationTests(TestApp app)
{
    private readonly Harness h = new(app);

    // Fixed birth dates, because the edition's age reference date is fixed: 2017-05-01 is 9 on 21 Dec 2026, 2015-06-01 is 11.
    private const string NineOnReference = "2017-05-01";
    private const string ElevenOnReference = "2015-06-01";

    private async Task<(Guid Id, string Code)> NewEdition(bool open = true, int campMin = 10, int campMax = 16, DateOnly? startsOn = null, int? maxAge = null)
    {
        var admin = await h.StaffWith("super_admin");
        var tag = Guid.NewGuid().ToString("N")[..4];
        var response = await h.Send(HttpMethod.Post, "/api/v1/edition", admin.Headers, new
        {
            templateCode = "BB", slug = $"bb-{tag}", code = $"B{tag}", name = "Bible Bootcamp 2026", startsOn = (startsOn ?? new DateOnly(2026, 12, 21)).ToString("yyyy-MM-dd"), endsOn = (startsOn ?? new DateOnly(2026, 12, 21)).AddDays(2).ToString("yyyy-MM-dd"),
            venueName = "Faith Plaza", campMinAge = campMin, campMaxAge = campMax, maxAge
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var id = (await Harness.Data(response)).GetProperty("id").GetGuid();
        if (open)
        {
            await using var c = await app.Db.OpenConnectionAsync();
            await c.ExecuteAsync("UPDATE event_editions SET visibility = 'Public', registration_window = 'Open' WHERE id = @id", new { id });
        }
        return (id, $"B{tag}".ToUpperInvariant());
    }

    private async Task<Guid> Kid(Staff s, string dob = NineOnReference, string name = "Tobi")
    {
        var response = await h.Send(HttpMethod.Post, "/api/v1/dependant", s.Headers,
            new { givenName = name, familyName = "Obi", dateOfBirth = dob, gender = "Male", relationship = "Parent" });
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await Harness.Data(response)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> Register(Staff s, Guid edition, Guid? person, string mode = "Day") =>
        h.Send(HttpMethod.Post, "/api/v1/registration", s.Headers, new { editionId = edition, personId = person, participationMode = mode });

    private async Task<Guid> Draft(Staff s, Guid edition, Guid person, string mode = "Day")
    {
        var response = await Register(s, edition, person, mode);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await Harness.Data(response)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> Consent(Staff s, Guid registration, string kind, bool? accepted) =>
        h.Send(HttpMethod.Put, $"/api/v1/registration/{registration}/consent/{kind}", s.Headers, new { accepted });

    private async Task CompleteRequired(Staff s, Guid registration, Guid child)
    {
        (await h.Send(HttpMethod.Post, "/api/v1/emergency-contacts", s.Headers,
            new { fullName = "Ngozi Obi", relationship = "Aunt", phone = "08012345678" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await h.Send(HttpMethod.Put, $"/api/v1/registration/{registration}/health", s.Headers, new { none = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        foreach (var kind in new[] { "Terms", "GuardianAuthorization", "MedicalEmergency" })
            (await Consent(s, registration, kind, true)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_guardian_starts_a_draft_with_a_reference_age_and_band()
    {
        var (edition, code) = await NewEdition();
        var u = await h.NewUser();
        var first = await Draft(u, edition, await Kid(u));
        var second = await Draft(u, edition, await Kid(u, ElevenOnReference, "Ife"));

        var one = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{first}", u.Headers));
        one.GetProperty("state").GetString().Should().Be("Draft");
        one.GetProperty("ageOnReferenceDate").GetInt32().Should().Be(9);
        one.GetProperty("ageBand").GetString().Should().Be("3-9");
        one.GetProperty("reference").GetString().Should().MatchRegex($"^{code}-0001-[A-HJ-NP-Z][0-9]$");
        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{second}", u.Headers)))
            .GetProperty("reference").GetString().Should().StartWith($"{code}-0002-");
        (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/registration", u.Headers))).GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Registration_is_refused_without_a_date_of_birth()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();   // sign-up collects no date of birth
        var response = await Register(u, edition, null);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(response)).Should().Be("dob_required");
    }

    [Fact]
    public async Task A_teenager_within_the_event_ages_can_register_themself()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();
        (await h.Send(HttpMethod.Put, "/api/v1/profile", u.Headers, new { givenName = "Teen", familyName = "Obi", dateOfBirth = "2011-01-01", gender = "Female" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var response = await Register(u, edition, null);
        response.IsSuccessStatusCode.Should().BeTrue();
    }

    [Fact]
    public async Task Every_child_needs_a_gender_to_be_added_or_registered()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();

        var noGender = await h.Send(HttpMethod.Post, "/api/v1/dependant", u.Headers, new { givenName = "Tobi", familyName = "Obi", dateOfBirth = NineOnReference, relationship = "Parent" });
        noGender.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // A child saved before gender was required cannot be registered until it is filled in.
        var kid = await Kid(u);
        await using (var c = await app.Db.OpenConnectionAsync())
            await c.ExecuteAsync("UPDATE people SET gender = NULL WHERE id = @kid", new { kid });
        var refused = await Register(u, edition, kid);
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(refused)).Should().Be("gender_required");

        // Editing the child cannot clear it, and setting it lets the registration through.
        (await h.Send(HttpMethod.Put, $"/api/v1/dependant/{kid}", u.Headers, new { givenName = "Tobi", familyName = "Obi", relationship = "Parent" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await h.Send(HttpMethod.Put, $"/api/v1/dependant/{kid}", u.Headers, new { givenName = "Tobi", familyName = "Obi", gender = "Male", relationship = "Parent" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Register(u, edition, kid)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task An_adult_registers_themself_with_only_the_terms_required()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();
        await h.Send(HttpMethod.Put, "/api/v1/profile", u.Headers, new { givenName = "Ada", familyName = "Obi", dateOfBirth = "1990-05-17" });
        var id = (await Harness.Data(await Register(u, edition, null, "Online"))).GetProperty("id").GetGuid();

        var review = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}/review", u.Headers));
        review.GetProperty("openTasks").EnumerateArray().Select(t => t.GetProperty("code").GetString()).Should().Equal("consent_terms");
        review.GetProperty("holdsPass").GetBoolean().Should().BeFalse();   // media only applies to children

        (await h.Send(HttpMethod.Post, "/api/v1/emergency-contacts", u.Headers, new { fullName = "Ngozi Obi", relationship = "Aunt", phone = "08012345678" })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Consent(u, id, "Media", true)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Consent(u, id, "Terms", true)).StatusCode.Should().Be(HttpStatusCode.OK);
        var submitted = await Harness.Data(await h.Send(HttpMethod.Post, $"/api/v1/registration/{id}/submit", u.Headers, new { }));
        submitted.GetProperty("state").GetString().Should().Be("Confirmed");
    }

    [Fact]
    public async Task Registration_needs_an_open_edition()
    {
        var (edition, _) = await NewEdition(open: false);
        var u = await h.NewUser();
        var response = await Register(u, edition, await Kid(u));
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(response)).Should().Be("registration_closed");
        (await Register(u, Guid.NewGuid(), null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_person_has_one_active_registration_per_edition_until_it_is_cancelled()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();
        var child = await Kid(u);
        var id = await Draft(u, edition, child);

        var again = await Register(u, edition, child);
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(again)).Should().Be("already_registered");

        var cancel = await h.Send(HttpMethod.Post, $"/api/v1/registration/{id}/cancel", u.Headers, new { reason = "Family trip" });
        cancel.StatusCode.Should().Be(HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        await Draft(u, edition, child);   // a cancelled registration frees the slot

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.QueryAsync<string?>("SELECT from_state FROM registration_status_histories WHERE registration_id = @id ORDER BY date_created", new { id }))
            .Should().Equal(null, "Draft");
    }

    [Fact]
    public async Task Another_guardian_cannot_see_register_or_change_a_childs_registration()
    {
        var (edition, _) = await NewEdition();
        var owner = await h.NewUser();
        var stranger = await h.NewUser();
        var child = await Kid(owner);
        var id = await Draft(owner, edition, child);

        (await Register(stranger, edition, child)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}", stranger.Headers)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await h.Send(HttpMethod.Put, $"/api/v1/registration/{id}/health", stranger.Headers, new { none = true })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Consent(stranger, id, "Terms", true)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await h.Send(HttpMethod.Post, $"/api/v1/registration/{id}/cancel", stranger.Headers, new { reason = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await h.Send(HttpMethod.Get, "/api/v1/registration", stranger.Headers)).Should().NotBeNull();
        (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/registration", stranger.Headers))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Camp_is_a_request_limited_to_the_edition_age_range_with_a_year_either_side()
    {
        var (edition, _) = await NewEdition(campMin: 10, campMax: 16);
        var u = await h.NewUser();
        var eight = await Kid(u, "2018-05-01", "Dayo");
        var nine = await Kid(u, NineOnReference, "Tobi");          // turns 10 later in the year
        var seventeen = await Kid(u, "2009-05-01", "Femi");       // has just turned 17

        var tooYoung = await Register(u, edition, eight, "Camp");
        tooYoung.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(tooYoung)).Should().Be("camp_age_ineligible");
        (await Register(u, edition, eight, "Day")).StatusCode.Should().Be(HttpStatusCode.Created);   // day attendance is not age-gated
        (await Register(u, edition, nine, "Camp")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await Register(u, edition, seventeen, "Camp")).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task An_edition_age_limit_refuses_anyone_older_in_every_mode()
    {
        var (edition, _) = await NewEdition(maxAge: 20);
        var adult = await h.NewUser();
        (await h.Send(HttpMethod.Put, "/api/v1/profile", adult.Headers, new { givenName = "Ada", familyName = "Obi", dateOfBirth = "1994-01-01" })).StatusCode.Should().Be(HttpStatusCode.OK);
        foreach (var mode in new[] { "Online", "Day" })
        {
            var refused = await Register(adult, edition, null, mode);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await Harness.Code(refused)).Should().Be("age_ineligible");
        }
    }

    [Fact]
    public async Task A_draft_round_trips_and_only_accepts_an_object()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();
        var id = await Draft(u, edition, await Kid(u));

        (await h.Send(HttpMethod.Put, $"/api/v1/registration/{id}/draft", u.Headers, new { draft = new { step = 3, studio = true } })).StatusCode.Should().Be(HttpStatusCode.OK);
        var draft = (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}", u.Headers))).GetProperty("draft");
        draft.GetProperty("step").GetInt32().Should().Be(3);
        draft.GetProperty("studio").GetBoolean().Should().BeTrue();

        (await h.Send(HttpMethod.Put, $"/api/v1/registration/{id}/draft", u.Headers, new { draft = new[] { 1, 2 } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Health_none_is_exclusive_and_the_answers_are_encrypted_at_rest()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();
        var id = await Draft(u, edition, await Kid(u));
        string Url() => $"/api/v1/registration/{id}/health";

        var clash = await h.Send(HttpMethod.Put, Url(), u.Headers, new { none = true, conditions = new[] { "asthma" } });
        clash.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(clash)).Should().Be("health_none_exclusive");
        (await Harness.Code(await h.Send(HttpMethod.Put, Url(), u.Headers, new { none = false }))).Should().Be("health_unanswered");
        (await Harness.Code(await h.Send(HttpMethod.Put, Url(), u.Headers, new { conditions = new[] { "flu" } }))).Should().Be("health_unknown_condition");
        (await Harness.Code(await h.Send(HttpMethod.Put, Url(), u.Headers, new { conditions = new[] { "other" } }))).Should().Be("health_other_needs_notes");
        (await Harness.Data(await h.Send(HttpMethod.Get, Url(), u.Headers))).ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        (await h.Send(HttpMethod.Put, Url(), u.Headers, new { conditions = new[] { "asthma", "Asthma", "fever" }, allergies = "peanuts" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var saved = await Harness.Data(await h.Send(HttpMethod.Get, Url(), u.Headers));
        saved.GetProperty("conditions").EnumerateArray().Select(x => x.GetString()).Should().Equal("asthma", "fever");
        saved.GetProperty("allergies").GetString().Should().Be("peanuts");

        await using var c = await app.Db.OpenConnectionAsync();
        var (text, flags) = await c.QuerySingleAsync<(string, bool)>(
            "SELECT CAST(data_encrypted AS CHAR), has_flags FROM health_disclosures WHERE registration_id = @id", new { id });
        text.Should().NotContain("asthma").And.NotContain("peanuts");
        flags.Should().BeTrue();
        (await c.ExecuteScalarAsync<string>("SELECT detail FROM audit_events WHERE action = 'health.updated' AND record_id = @id ORDER BY seq DESC LIMIT 1", new { id = id.ToString() }))
            .Should().NotContain("asthma");   // the event says health changed, never what it says
    }

    [Fact]
    public async Task Consent_answers_are_append_only_and_unanswered_is_not_a_no()
    {
        var (edition, code) = await NewEdition();
        var u = await h.NewUser();
        var id = await Draft(u, edition, await Kid(u));

        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}/consent", u.Headers))).GetArrayLength().Should().Be(0);
        (await Consent(u, id, "Media", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);   // an answer must be explicit
        (await Consent(u, id, "Media", false)).StatusCode.Should().Be(HttpStatusCode.OK);
        var changed = await Harness.Data(await Consent(u, id, "Media", true));
        changed.GetProperty("documentId").GetString().Should().Be($"{code}-media");
        changed.GetProperty("documentVersion").GetInt32().Should().Be(0);   // no approved wording exists yet

        var current = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}/consent", u.Headers));
        current.GetArrayLength().Should().Be(1);
        current[0].GetProperty("accepted").GetBoolean().Should().BeTrue();

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM consent_records WHERE registration_id = @id", new { id })).Should().Be(2);
        var update = await Assert.ThrowsAsync<MySqlConnector.MySqlException>(() => c.ExecuteAsync("UPDATE consent_records SET accepted = false"));
        update.Message.Should().Contain("append-only");
    }

    [Fact]
    public async Task Submit_lists_what_is_missing_and_a_media_no_never_blocks()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();
        var child = await Kid(u);
        var id = await Draft(u, edition, child);

        var early = await h.Send(HttpMethod.Post, $"/api/v1/registration/{id}/submit", u.Headers, new { });
        early.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(early)).Should().Be("registration_incomplete");
        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}/review", u.Headers))).GetProperty("openTasks").EnumerateArray()
            .Where(t => t.GetProperty("blocking").GetBoolean()).Select(t => t.GetProperty("code").GetString()).Should()
            .BeEquivalentTo("health", "consent_terms", "consent_guardian_authorization", "consent_medical_emergency");

        await CompleteRequired(u, id, child);
        var review = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}/review", u.Headers));
        review.GetProperty("canSubmit").GetBoolean().Should().BeTrue();
        review.GetProperty("holdsPass").GetBoolean().Should().BeTrue();   // media unanswered: the pass stays Pending (Q20)
        review.GetProperty("openTasks").EnumerateArray().Should().ContainSingle(t => t.GetProperty("code").GetString() == "consent_media" && !t.GetProperty("blocking").GetBoolean());

        (await Consent(u, id, "Media", false)).StatusCode.Should().Be(HttpStatusCode.OK);   // an explicit No
        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}/review", u.Headers))).GetProperty("holdsPass").GetBoolean().Should().BeFalse();

        var submitted = await Harness.Data(await h.Send(HttpMethod.Post, $"/api/v1/registration/{id}/submit", u.Headers, new { }));
        submitted.GetProperty("state").GetString().Should().Be("Confirmed");   // no payment step on this edition

        var locked = await h.Send(HttpMethod.Put, $"/api/v1/registration/{id}/health", u.Headers, new { none = true });
        locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(locked)).Should().Be("registration_locked");

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.QueryAsync<string>("SELECT to_state FROM registration_status_histories WHERE registration_id = @id ORDER BY date_created", new { id }))
            .Should().Equal("Draft", "Confirmed");
    }

    [Fact]
    public async Task Declining_the_terms_blocks_submission()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();
        var child = await Kid(u);
        var id = await Draft(u, edition, child);
        await CompleteRequired(u, id, child);
        (await Consent(u, id, "Terms", false)).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await h.Send(HttpMethod.Post, $"/api/v1/registration/{id}/submit", u.Headers, new { });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(response)).Should().Be("registration_incomplete");
        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}/review", u.Headers))).GetProperty("openTasks").EnumerateArray()
            .Select(t => t.GetProperty("code").GetString()).Should().Equal("consent_terms", "consent_media");
    }

    [Fact]
    public async Task With_a_payment_step_a_submitted_registration_waits_for_payment()
    {
        var (edition, _) = await NewEdition();
        await using (var c = await app.Db.OpenConnectionAsync())
            await c.ExecuteAsync("UPDATE edition_capabilities SET enabled = true WHERE edition_id = @edition AND capability = 'PaidRegistration'", new { edition });
        var u = await h.NewUser();
        var child = await Kid(u);
        var id = await Draft(u, edition, child);
        await CompleteRequired(u, id, child);

        var submitted = await Harness.Data(await h.Send(HttpMethod.Post, $"/api/v1/registration/{id}/submit", u.Headers, new { }));
        submitted.GetProperty("state").GetString().Should().Be("Submitted");
    }

    [Fact]
    public async Task A_guardian_registers_a_teen_with_the_same_consents_and_camp_rules()
    {
        var (edition, _) = await NewEdition(campMin: 10, campMax: 16);
        var u = await h.NewUser();
        var teen = await Kid(u, "2012-05-01", "Teen");   // 14 on the reference date, still a minor for consent
        var id = await Draft(u, edition, teen, "Camp");

        var registration = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/registration/{id}", u.Headers));
        registration.GetProperty("ageOnReferenceDate").GetInt32().Should().Be(14);
        registration.GetProperty("ageBand").GetString().Should().Be("10-16");

        await CompleteRequired(u, id, teen);   // the guardian answers the terms, authorisation and medical consents
        (await Consent(u, id, "Media", true)).StatusCode.Should().Be(HttpStatusCode.OK);
        var submitted = await Harness.Data(await h.Send(HttpMethod.Post, $"/api/v1/registration/{id}/submit", u.Headers, new { }));
        submitted.GetProperty("state").GetString().Should().Be("Confirmed");

        // The teen is a person in their own right: their own registration, reference and (later) price.
        (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/registration", u.Headers))).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task A_child_who_is_18_on_the_reference_date_must_register_themself()
    {
        // 17 today, 18 sixty days from now when the event starts: a guardian can add them but not register or consent for them.
        var (edition, _) = await NewEdition(startsOn: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(60)));
        var u = await h.NewUser();
        var almostAdult = await Kid(u, DateTime.UtcNow.AddYears(-18).AddDays(30).ToString("yyyy-MM-dd"), "Ada");

        var response = await Register(u, edition, almostAdult);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(response)).Should().Be("adult_registers_themself");
    }

    private async Task<(Guid Edition, Guid Registration, Guid Child)> FlaggedRegistration()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();
        var child = await Kid(u);
        var id = await Draft(u, edition, child);
        (await h.Send(HttpMethod.Put, $"/api/v1/registration/{id}/health", u.Headers, new { conditions = new[] { "asthma" }, notes = "Inhaler in bag" })).StatusCode.Should().Be(HttpStatusCode.OK);
        return (edition, id, child);
    }

    [Fact]
    public async Task Staff_see_the_queue_for_their_edition_and_flags_only_with_health_access()
    {
        var (edition, registration, _) = await FlaggedRegistration();
        var medical = await h.StaffWith("medical_welfare");
        var finance = await h.StaffWith("finance_officer");

        var asMedical = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration?editionId={edition}", medical.Headers));
        asMedical.GetProperty("count").GetInt32().Should().Be(1);
        var row = asMedical.GetProperty("data")[0];
        row.GetProperty("id").GetGuid().Should().Be(registration);
        row.GetProperty("givenName").GetString().Should().Be("Tobi");
        row.GetProperty("gender").GetString().Should().Be("Male");
        row.GetProperty("registrantName").GetString().Should().NotBeNullOrWhiteSpace();   // who registered the child
        row.GetProperty("hasHealthFlags").GetBoolean().Should().BeTrue();
        row.ToString().Should().NotContain("asthma").And.NotContain("Inhaler");   // the queue never carries health content

        var asFinance = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration?editionId={edition}&state=Draft", finance.Headers));
        asFinance.GetProperty("data")[0].GetProperty("hasHealthFlags").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration?editionId={edition}&state=Cancelled", finance.Headers)))
            .GetProperty("count").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task The_queue_is_forbidden_without_the_permission_for_that_edition()
    {
        var (edition, _, _) = await FlaggedRegistration();
        var family = await h.NewUser();
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/registration?editionId={edition}", family.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (other, _) = await NewEdition();
        var scoped = await h.NewUser("admin", "s");
        await h.Grant(scoped.AccountId, "registration_officer", other);   // a grant for another edition
        await h.VerifyMfa(scoped);
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/registration?editionId={other}", scoped.Headers)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/registration?editionId={edition}", scoped.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Revealing_health_needs_health_access_and_a_reason_and_is_logged()
    {
        var (edition, registration, child) = await FlaggedRegistration();
        var medical = await h.StaffWith("medical_welfare");
        var officer = await h.StaffWith("registration_officer");   // flags only
        var url = $"/api/v1/admin/registration/{registration}/health";

        (await h.Send(HttpMethod.Get, $"{url}?reason=Check", officer.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var noReason = await h.Send(HttpMethod.Get, url, medical.Headers);
        noReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(noReason)).Should().Be("reason_required");
        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM access_logs WHERE subject_person_id = @child", new { child })).Should().Be(0);   // refusals leave no reveal

        var health = await Harness.Data(await h.Send(HttpMethod.Get, $"{url}?reason=Camp%20fitness%20review", medical.Headers));
        health.GetProperty("conditions")[0].GetString().Should().Be("asthma");
        health.GetProperty("notes").GetString().Should().Be("Inhaler in bag");

        var (actor, resource, reason, edition2) = await c.QuerySingleAsync<(Guid, string, string, Guid)>(
            "SELECT actor_account_id, resource, reason, edition_id FROM access_logs WHERE subject_person_id = @child", new { child });
        (actor, resource, reason, edition2).Should().Be((medical.AccountId, "health", "Camp fitness review", edition));
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/{Guid.NewGuid()}/health?reason=x", medical.Headers)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_queue_filters_by_name_reference_mode_and_age_band()
    {
        var (edition, registration, _) = await FlaggedRegistration();   // Tobi, Day, drafted by the family
        var officer = await h.StaffWith("registration_officer");
        async Task<int> Count(string query) => (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration?editionId={edition}{query}", officer.Headers))).GetProperty("count").GetInt32();

        (await Count("&q=tob")).Should().Be(1);        // part of the name, any case
        (await Count("&q=Nobody")).Should().Be(0);
        (await Count("&q=%25")).Should().Be(0);         // a literal percent sign is not a wildcard
        (await Count("&mode=Day")).Should().Be(1);
        (await Count("&mode=Camp")).Should().Be(0);
        var reference = await h.StaffWith("super_admin");
        var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/{registration}", reference.Headers));
        (await Count($"&q={detail.GetProperty("reference").GetString()}")).Should().Be(1);
        (await Count($"&ageBand={detail.GetProperty("ageBand").GetString()}")).Should().Be(1);
        (await Count("&ageBand=NoSuchBand")).Should().Be(0);
    }

    [Fact]
    public async Task Detail_shows_the_registration_without_health_answers_or_phone_numbers()
    {
        var (edition, registration, _) = await FlaggedRegistration();
        var medical = await h.StaffWith("medical_welfare");
        var finance = await h.StaffWith("finance_officer");

        var response = await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/{registration}", medical.Headers);
        var detail = await Harness.Data(response);
        detail.GetProperty("person").GetProperty("givenName").GetString().Should().Be("Tobi");
        detail.GetProperty("hasHealthFlags").GetBoolean().Should().BeTrue();
        detail.GetProperty("actors").GetArrayLength().Should().BeGreaterThan(0);
        detail.GetProperty("history").GetArrayLength().Should().BeGreaterThan(0);
        detail.ToString().Should().NotContain("asthma").And.NotContain("Inhaler").And.NotContain("phone");

        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/{registration}", finance.Headers)))
            .GetProperty("hasHealthFlags").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/{registration}", (await h.NewUser()).Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/{Guid.NewGuid()}", medical.Headers)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Staff_can_cancel_with_a_reason_that_lands_in_the_history()
    {
        var (_, registration, _) = await FlaggedRegistration();
        var url = $"/api/v1/admin/registration/{registration}/cancel";
        var viewer = await h.StaffWith("finance_officer");   // can view, cannot edit
        var admin = await h.StaffWith("super_admin");

        (await h.Send(HttpMethod.Post, url, viewer.Headers, new { reason = "Duplicate" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Post, url, admin.Headers, new { reason = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await h.Send(HttpMethod.Post, url, admin.Headers, new { reason = "Registered twice by mistake" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/{registration}", admin.Headers));
        detail.GetProperty("state").GetString().Should().Be("Cancelled");
        detail.GetProperty("cancellable").GetBoolean().Should().BeFalse();
        var last = detail.GetProperty("history").EnumerateArray().Last();
        last.GetProperty("to").GetString().Should().Be("Cancelled");
        last.GetProperty("reason").GetString().Should().Be("Registered twice by mistake");

        var again = await h.Send(HttpMethod.Post, url, admin.Headers, new { reason = "Again" });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(again)).Should().Be("registration_not_cancellable");
    }

    [Fact]
    public async Task The_dashboard_counts_live_registrations_and_needs_view_access()
    {
        var (edition, _, _) = await FlaggedRegistration();
        var officer = await h.StaffWith("registration_officer");
        var dash = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/dashboard?editionId={edition}", officer.Headers));
        dash.GetProperty("total").GetInt32().Should().Be(1);
        dash.GetProperty("byState").GetProperty("Draft").GetInt32().Should().Be(1);
        dash.GetProperty("byMode").GetProperty("Day").GetInt32().Should().Be(1);
        dash.GetProperty("staleDrafts").GetInt32().Should().Be(0);   // a draft made just now is not stale
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/dashboard?editionId={edition}", (await h.NewUser()).Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_dashboard_counts_each_exact_age_by_mode_and_gender()
    {
        var (edition, _) = await NewEdition();
        var u = await h.NewUser();
        var girlResponse = await h.Send(HttpMethod.Post, "/api/v1/dependant", u.Headers,
            new { givenName = "Ada", familyName = "Obi", dateOfBirth = ElevenOnReference, gender = "Female", relationship = "Parent" });
        girlResponse.StatusCode.Should().Be(HttpStatusCode.Created, await girlResponse.Content.ReadAsStringAsync());
        var girl = (await Harness.Data(girlResponse)).GetProperty("id").GetGuid();
        await Draft(u, edition, girl, "Camp");
        await Draft(u, edition, await Kid(u, ElevenOnReference, "Femi"), "Camp");
        await Draft(u, edition, await Kid(u, ElevenOnReference, "Seun"), "Camp");
        await Draft(u, edition, await Kid(u, NineOnReference, "Tobi"), "Day");

        var dash = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/registration/dashboard?editionId={edition}", (await h.StaffWith("registration_officer")).Headers));
        var rows = dash.GetProperty("byAgeAndGender").EnumerateArray()
            .Select(r => (Mode: r.GetProperty("mode").GetString(), Age: r.GetProperty("age").GetInt32(), Gender: r.GetProperty("gender").GetString(), Count: r.GetProperty("count").GetInt32()))
            .ToList();
        rows.Should().BeEquivalentTo(new[] { ("Camp", 11, "Male", 2), ("Camp", 11, "Female", 1), ("Day", 9, "Male", 1) });
    }

    [Fact]
    public async Task Export_needs_a_reason_is_audited_and_never_carries_health_content()
    {
        var (edition, _, _) = await FlaggedRegistration();
        var medical = await h.StaffWith("medical_welfare");
        var url = $"/api/v1/admin/registration/export?editionId={edition}";

        var noReason = await h.Send(HttpMethod.Get, url, medical.Headers);
        noReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(noReason)).Should().Be("reason_required");
        (await h.Send(HttpMethod.Get, $"{url}&reason=Camp%20list", (await h.NewUser()).Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var ok = await h.Send(HttpMethod.Get, $"{url}&reason=Camp%20list", medical.Headers);
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        ok.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        var csv = await ok.Content.ReadAsStringAsync();
        csv.Should().Contain("Reference,Given name").And.Contain("\"Tobi\"").And.Contain("Health flags");
        csv.Should().NotContain("asthma").And.NotContain("Inhaler");
        await using var c = await app.Db.OpenConnectionAsync();
        (await c.ExecuteScalarAsync<int>("SELECT count(*) FROM audit_events WHERE action = 'registration.exported'")).Should().BeGreaterThan(0);
    }
}
