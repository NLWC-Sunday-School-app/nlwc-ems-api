using System.Net;
using System.Net.Http.Json;
using Dapper;

namespace nlwc.ems.Tests.Integration;

[Collection("app")]
public sealed class DefaultAdminRoleTests(TestApp app)
{
    private readonly Harness h = new(app);

    private static Task<HttpResponseMessage> LogIn(HttpClient client, string email, string surface)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = JsonContent.Create(new { email, password = Harness.Password, surface }) };
        request.Headers.Add("Origin", Harness.Origin);
        return client.SendAsync(request);
    }

    private async Task<List<(string Role, bool Revoked, string Reason)>> Grants(Guid accountId)
    {
        await using var c = await app.Db.OpenConnectionAsync();
        return (await c.QueryAsync<(string, bool, string)>(
            "SELECT r.`key`, g.revoked_at IS NOT NULL, g.reason FROM role_grants g JOIN roles r ON r.id = g.role_id WHERE g.account_id = @accountId",
            new { accountId })).ToList();
    }

    [Fact]
    public async Task A_first_admin_sign_in_without_any_role_gets_registration_officer_once()
    {
        var (factory, client) = app.WithSettings(new() { ["Security:DefaultAdminRole"] = "registration_officer" });
        using var _ = factory;
        var user = await h.NewUser("web", "auto");

        (await LogIn(client, user.Email, "web")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Grants(user.AccountId)).Should().BeEmpty();   // the public site never grants anything

        (await LogIn(client, user.Email, "admin")).StatusCode.Should().Be(HttpStatusCode.OK);
        var grants = await Grants(user.AccountId);
        grants.Should().ContainSingle().Which.Role.Should().Be("registration_officer");
        grants[0].Reason.Should().Contain("Automatic");

        (await LogIn(client, user.Email, "admin")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Grants(user.AccountId)).Should().ContainSingle();   // not granted twice

        await using (var c = await app.Db.OpenConnectionAsync())
            await c.ExecuteAsync("UPDATE role_grants SET revoked_at = UTC_TIMESTAMP(6) WHERE account_id = @id", new { id = user.AccountId });
        (await LogIn(client, user.Email, "admin")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Grants(user.AccountId)).Should().ContainSingle().Which.Revoked.Should().BeTrue();   // a revoked role stays revoked
    }

    [Fact]
    public async Task Someone_who_already_holds_a_role_gets_nothing_extra()
    {
        var (factory, client) = app.WithSettings(new() { ["Security:DefaultAdminRole"] = "registration_officer" });
        using var _ = factory;
        var user = await h.NewUser("web", "auditor");
        await h.Grant(user.AccountId, "auditor");

        (await LogIn(client, user.Email, "admin")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Grants(user.AccountId)).Select(g => g.Role).Should().Equal("auditor");
    }
}
