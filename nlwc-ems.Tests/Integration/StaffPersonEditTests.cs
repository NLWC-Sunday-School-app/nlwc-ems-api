using System.Net;
using Dapper;

namespace nlwc.ems.Tests.Integration;

/// <summary>Staff correcting someone's profile from the People page, above all their email.</summary>
[Collection("app")]
public sealed class StaffPersonEditTests(TestApp app)
{
    private readonly Harness h = new(app);
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];
    private static string Url(Guid id) => $"/api/v1/admin/person/{id}";

    private static object Body(string email, string? phone = null, string given = "Ada", string family = "Obi", string? dob = "1990-05-17", string? gender = "Female")
        => new { givenName = given, familyName = family, dateOfBirth = dob, gender, email, phone, reason = "Parent asked at the desk" };

    private List<(string To, string Template, IReadOnlyDictionary<string, string> Data)> Mail(string to)
    {
        lock (app.Mail.Sent) return app.Mail.Sent.Where(m => m.To == to).ToList();
    }

    [Fact]
    public async Task An_officer_corrects_a_parents_details_and_sign_in_email_and_both_addresses_are_told()
    {
        var parent = await h.NewUser();
        var officer = await h.StaffWith("registration_officer");
        var newEmail = $"fixed-{Tag()}@example.com";

        var saved = await h.Send(HttpMethod.Put, Url(parent.PersonId), officer.Headers, Body(newEmail.ToUpperInvariant(), "0803 123 4567", given: "Adaeze", family: "Obi-Eze"));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await Harness.Data(saved)).GetProperty("emailMessage").GetString().Should().Contain(newEmail);

        var detail = await Harness.Data(await h.Send(HttpMethod.Get, Url(parent.PersonId), officer.Headers));
        detail.GetProperty("person").GetProperty("givenName").GetString().Should().Be("Adaeze");
        detail.GetProperty("person").GetProperty("familyName").GetString().Should().Be("Obi-Eze");
        detail.GetProperty("person").GetProperty("dateOfBirth").GetString().Should().Be("1990-05-17");
        detail.GetProperty("gender").GetString().Should().Be("Female");
        detail.GetProperty("email").GetString().Should().Be(newEmail);
        detail.GetProperty("emailVerified").GetBoolean().Should().BeFalse();
        detail.GetProperty("phone").GetString().Should().Be("+2348031234567");
        detail.GetProperty("hasAccount").GetBoolean().Should().BeTrue();

        // The parent now signs in with the new address, and the old one no longer works.
        (await h.Send(HttpMethod.Post, "/api/v1/auth/login", null, new { email = newEmail, password = Harness.Password, surface = "web" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await h.Send(HttpMethod.Post, "/api/v1/auth/login", null, new { email = parent.Email, password = Harness.Password, surface = "web" })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        Mail(parent.Email).Should().ContainSingle(m => m.Template == "email_changed");
        Mail(newEmail).Should().ContainSingle(m => m.Template == "email_changed");

        await using var c = await app.Db.OpenConnectionAsync();
        (await c.QuerySingleAsync<string>("SELECT reason FROM audit_events WHERE record_id = @r AND action = 'person.updated_by_staff'", new { r = parent.PersonId.ToString() }))
            .Should().Be("Parent asked at the desk");
    }

    [Fact]
    public async Task An_email_already_used_by_someone_else_or_a_blank_sign_in_email_is_refused()
    {
        var parent = await h.NewUser();
        var other = await h.NewUser();
        var officer = await h.StaffWith("registration_officer");

        var taken = await h.Send(HttpMethod.Put, Url(parent.PersonId), officer.Headers, Body(other.Email));
        taken.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Harness.Code(taken)).Should().Be("contact_exists");

        var blank = await h.Send(HttpMethod.Put, Url(parent.PersonId), officer.Headers, Body(""));
        blank.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Harness.Code(blank)).Should().Be("email_required");

        var noReason = await h.Send(HttpMethod.Put, Url(parent.PersonId), officer.Headers, new { givenName = "Ada", familyName = "Obi", email = parent.Email, reason = "" });
        noReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_a_super_admin_changes_a_staff_members_sign_in_email()
    {
        var colleague = await h.StaffWith("checkin_officer");
        var officer = await h.StaffWith("registration_officer");
        var superAdmin = await h.StaffWith("super_admin");

        var refused = await h.Send(HttpMethod.Put, Url(colleague.PersonId), officer.Headers, Body($"mine-{Tag()}@example.com", dob: null, gender: null));
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Harness.Code(refused)).Should().Be("staff_email_protected");
        // Their name can still be corrected.
        (await h.Send(HttpMethod.Put, Url(colleague.PersonId), officer.Headers, Body(colleague.Email, given: "Adaobi", dob: null, gender: null)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await h.Send(HttpMethod.Put, Url(colleague.PersonId), superAdmin.Headers, Body($"moved-{Tag()}@example.com", dob: null, gender: null)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Someone_without_an_account_gets_an_email_with_no_notice_a_child_keeps_a_gender_and_only_people_editors_may_edit()
    {
        var parent = await h.NewUser();
        var kid = (await Harness.Data(await h.Send(HttpMethod.Post, "/api/v1/dependant", parent.Headers,
            new { givenName = "Tobi", familyName = "Obi", dateOfBirth = "2016-05-01", gender = "Male", relationship = "Parent" }))).GetProperty("id").GetGuid();
        var officer = await h.StaffWith("registration_officer");
        var email = $"tobi-{Tag()}@example.com";

        var saved = await h.Send(HttpMethod.Put, Url(kid), officer.Headers, Body(email, given: "Tobi", dob: "2016-05-01", gender: "Male"));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await Harness.Data(saved)).GetProperty("emailMessage").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        var detail = await Harness.Data(await h.Send(HttpMethod.Get, Url(kid), officer.Headers));
        detail.GetProperty("email").GetString().Should().Be(email);
        detail.GetProperty("hasAccount").GetBoolean().Should().BeFalse();
        Mail(email).Should().BeEmpty();

        // Removing it is fine when it is not a sign-in name.
        (await h.Send(HttpMethod.Put, Url(kid), officer.Headers, Body("", given: "Tobi", dob: "2016-05-01", gender: "Male"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Harness.Data(await h.Send(HttpMethod.Get, Url(kid), officer.Headers))).GetProperty("email").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        var noGender = await h.Send(HttpMethod.Put, Url(kid), officer.Headers, Body("", given: "Tobi", dob: "2016-05-01", gender: null));
        (await Harness.Code(noGender)).Should().Be("gender_required");
        var noDob = await h.Send(HttpMethod.Put, Url(kid), officer.Headers, Body("", given: "Tobi", dob: null, gender: "Male"));
        (await Harness.Code(noDob)).Should().Be("dob_required");

        var usher = await h.StaffWith("checkin_officer");
        (await h.Send(HttpMethod.Put, Url(kid), usher.Headers, Body("", given: "Tobi", dob: "2016-05-01", gender: "Male"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
