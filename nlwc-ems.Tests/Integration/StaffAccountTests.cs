using System.Net;

namespace nlwc.ems.Tests.Integration;

[Collection("app")]
public sealed class StaffAccountTests(TestApp app)
{
    private readonly Harness h = new(app);

    [Fact]
    public async Task Staff_admins_can_list_every_account_with_its_roles()
    {
        var member = await h.NewUser(tag: "acctlist");
        var officer = await h.StaffWith("registration_officer");
        var admin = await h.StaffWith("super_admin");

        var byEmail = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/account?q={member.Email}", admin.Headers));
        byEmail.GetProperty("count").GetInt32().Should().Be(1);
        var row = byEmail.GetProperty("data")[0];
        row.GetProperty("accountId").GetGuid().Should().Be(member.AccountId);
        row.GetProperty("status").GetString().Should().Be("Active");
        row.GetProperty("hasPassword").GetBoolean().Should().BeTrue();
        row.GetProperty("roles").GetArrayLength().Should().Be(0);
        row.ToString().Should().NotContainEquivalentOf("passwordHash");

        var staff = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/account?q={officer.Email}&staffOnly=true", admin.Headers));
        staff.GetProperty("data")[0].GetProperty("roles")[0].GetString().Should().Be("Registration Officer");
        (await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/account?q={member.Email}&staffOnly=true", admin.Headers)))
            .GetProperty("count").GetInt32().Should().Be(0);
        (await Harness.Data(await h.Send(HttpMethod.Get, "/api/v1/admin/account?q=%25", admin.Headers))).GetProperty("count").GetInt32().Should().Be(0);   // % is not a wildcard

        (await h.Send(HttpMethod.Get, "/api/v1/admin/account", officer.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await h.Send(HttpMethod.Get, "/api/v1/admin/account", member.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Staff_admins_see_an_account_in_full_without_secrets()
    {
        var officer = await h.StaffWith("registration_officer");
        var admin = await h.StaffWith("super_admin");

        var detail = await Harness.Data(await h.Send(HttpMethod.Get, $"/api/v1/admin/account/{officer.AccountId}", admin.Headers));
        detail.GetProperty("account").GetProperty("email").GetString().Should().Be(officer.Email);
        detail.GetProperty("account").GetProperty("roles")[0].GetString().Should().Be("Registration Officer");
        detail.GetProperty("grants").EnumerateArray().Should().Contain(g => g.GetProperty("role").GetString() == "Registration Officer" && g.GetProperty("editionName").ValueKind == System.Text.Json.JsonValueKind.Null);
        detail.GetProperty("contacts").EnumerateArray().Should().Contain(c => c.GetProperty("value").GetString() == officer.Email);
        detail.GetProperty("sessions").GetArrayLength().Should().BeGreaterThan(0);
        detail.ToString().Should().NotContainEquivalentOf("passwordHash").And.NotContainEquivalentOf("secret").And.NotContainEquivalentOf("tokenHash");

        (await h.Send(HttpMethod.Get, $"/api/v1/admin/account/{Guid.NewGuid()}", admin.Headers)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await h.Send(HttpMethod.Get, $"/api/v1/admin/account/{admin.AccountId}", officer.Headers)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
