using nlwc.ems.Services.Messaging;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MySqlConnector;
using Testcontainers.MySql;

namespace nlwc.ems.Tests.Integration;

public sealed class CapturingMailer : IMailer
{
    public readonly List<(string To, string Template, IReadOnlyDictionary<string, string> Data)> Sent = [];

    public Task SendAsync(string to, string template, IReadOnlyDictionary<string, string> data)
    {
        lock (Sent) Sent.Add((To: to, Template: template, Data: data));
        return Task.CompletedTask;
    }
}

public sealed class CapturingEmailService : IEmailService
{
    public readonly List<(string To, string Subject, string Html)> Sent = [];

    public Task<bool> SendEmailAsync(Mailer emailto, Mailer? emailfrom, string subject, string htmlcontent, Dictionary<string, byte[]>? attachments = null)
    {
        lock (Sent) Sent.Add((emailto.Address, subject, htmlcontent));
        return Task.FromResult(true);
    }

    public async Task SendEmailAsync(List<Mailer> emailto, Mailer? emailfrom, string subject, string htmlcontent, Dictionary<string, byte[]>? attachments = null)
    {
        foreach (var to in emailto) await SendEmailAsync(to, emailfrom, subject, htmlcontent, attachments);
    }
}

/// <summary>Stands in for Google: <see cref="Identity"/> is who the next callback signs in.</summary>
public sealed class FakeGoogle : IGoogleOidcClient
{
    public GoogleIdentity? Identity { get; set; }

    /// <summary>The redirect URI the last <see cref="CompleteAsync"/> was given.</summary>
    public string? LastRedirectUri { get; private set; }

    public GoogleAuthorization Begin(string redirectUri)
    {
        var state = Guid.NewGuid().ToString("N");
        return new GoogleAuthorization($"https://accounts.google.com/o/oauth2/v2/auth?state={state}&code_challenge=abc", state, "nonce", "verifier");
    }

    public Task<GoogleIdentity> CompleteAsync(string code, string codeVerifier, string nonce, string redirectUri)
        => (LastRedirectUri = redirectUri) is not null && code == "good" && codeVerifier == "verifier" && nonce == "nonce" && Identity is not null
            ? Task.FromResult(Identity)
            : throw new UnauthorizedException("no", "google_failed");
}

/// <summary>The real app on a real MySQL 8 in a container. The app applies its own EF migrations at startup, exactly as in
/// production, so these tests also prove the migrations.</summary>
public sealed class TestApp : IAsyncLifetime
{
    private readonly MySqlContainer _pg = new MySqlBuilder("mysql:8.0")
        .WithCommand("--log-bin-trust-function-creators=1", "--character-set-server=utf8mb4")   // the migrations create triggers
        .Build();
    private WebApplicationFactory<Program> _factory = null!;

    public CapturingMailer Mail { get; } = new();
    public CapturingEmailService Email { get; } = new();
    public MySqlDataSource Db { get; private set; } = null!;
    public HttpClient Client { get; private set; } = null!;
    public FakeGoogle Google { get; } = new();

    /// <summary>For tests that need to see a redirect rather than follow it.</summary>
    public HttpClient NoRedirectClient { get; private set; } = null!;
    public IServiceProvider Services => _factory.Services;

    public async Task InitializeAsync()
    {
        await _pg.StartAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__EmsDatabase", _pg.GetConnectionString());
        Environment.SetEnvironmentVariable("Security__MasterKey", new string('a', 64));
        Environment.SetEnvironmentVariable("Security__CookieSecure", "false");
        Environment.SetEnvironmentVariable("Security__RequireMfa", "true");   // pinned so a local appsettings.json cannot switch MFA off under the tests
        Environment.SetEnvironmentVariable("Security__DefaultAdminRole", "");   // off, so each test's staff hold exactly the roles it grants; see WithSettings
        Environment.SetEnvironmentVariable("Security__RequireSeparationOfDuties", "true");   // off by default; the rule itself is tested
        // Never send real email from tests, whatever the appsettings carry.
        Environment.SetEnvironmentVariable("Email__ApiKey", "");
        Environment.SetEnvironmentVariable("Email__FromAddress", "");
        Environment.SetEnvironmentVariable("ExternalApiKeys__SendgriApiKey", "");   // the shared Registrar keys override Email:*; user-secrets may hold a real one
        Environment.SetEnvironmentVariable("ExternalApiKeys__EmailFromAddress", "");
        Environment.SetEnvironmentVariable("Cors__AllowedOrigins__0", "http://localhost:3000");
        Environment.SetEnvironmentVariable("Google__ClientId", "test-client");
        Environment.SetEnvironmentVariable("Google__ClientSecret", "test-secret");
        Environment.SetEnvironmentVariable("Google__RedirectUri", "http://localhost:3000/api/v1/auth/google/callback");
        Environment.SetEnvironmentVariable("Google__WebBaseUrl", "http://localhost:3000");
        Environment.SetEnvironmentVariable("Google__AdminRedirectUri", "http://localhost:3001/api/v1/auth/google/admin/callback");
        Environment.SetEnvironmentVariable("Google__AdminBaseUrl", "http://localhost:3001");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<IMailer>(); s.AddSingleton<IMailer>(Mail);
                s.RemoveAll<IEmailService>(); s.AddSingleton<IEmailService>(Email);
                s.RemoveAll<IGoogleOidcClient>(); s.AddSingleton<IGoogleOidcClient>(Google);
            }));
        NoRedirectClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        Client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        Db = new MySqlDataSource(_pg.GetConnectionString());
    }

    /// <summary>A client on the same database and fakes with some settings changed. Dispose the factory when done.</summary>
    public (WebApplicationFactory<Program> Factory, HttpClient Client) WithSettings(Dictionary<string, string?> settings)
    {
        var factory = _factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings)));
        return (factory, factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }));
    }

    public async Task DisposeAsync()
    {
        await Db.DisposeAsync();
        _factory.Dispose();
        await _pg.DisposeAsync();
    }
}

[CollectionDefinition("app")]
public sealed class AppCollection : ICollectionFixture<TestApp>;
