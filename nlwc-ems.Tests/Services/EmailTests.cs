using System.Text;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using nlwc.ems.Services.Messaging;
using nlwc.ems.Services.Options;

namespace nlwc.ems.Tests.Services;

public class EmailTests
{
    private sealed class FakeHandler(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string Body { get; private set; } = "";
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Request = request;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent("{\"message\":\"Queued\"}") };
        }
    }

    private static readonly EmailOptions On = new() { ApiKey = "SG.key-123", FromAddress = "events@mails.test", FromName = "NLWC Events" };

    private static SendGridEmailService Service(FakeHandler handler, EmailOptions options)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler));
        return new SendGridEmailService(factory.Object, Options.Create(options), NullLogger<SendGridEmailService>.Instance);
    }

    [Fact]
    public async Task Nothing_is_sent_until_both_the_key_and_the_sender_are_set()
    {
        var handler = new FakeHandler();
        (await Service(handler, new EmailOptions()).SendEmailAsync(new Mailer("a@example.com"), null, "Hi", "<p>x</p>")).Should().BeFalse();
        (await Service(handler, new EmailOptions { ApiKey = "SG.k" }).SendEmailAsync(new Mailer("a@example.com"), null, "Hi", "<p>x</p>")).Should().BeFalse();
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task A_message_is_posted_to_mail_send_with_a_bearer_key_and_the_configured_sender()
    {
        var handler = new FakeHandler(HttpStatusCode.Accepted);
        (await Service(handler, On).SendEmailAsync(new Mailer("ada@example.com", "Ada Obi"), null, "Subject line", "<p>Hello</p>")).Should().BeTrue();

        handler.Request!.RequestUri!.ToString().Should().Be("https://api.sendgrid.com/v3/mail/send");
        handler.Request.Method.Should().Be(HttpMethod.Post);
        handler.Request.Headers.Authorization!.Scheme.Should().Be("Bearer");
        handler.Request.Headers.Authorization.Parameter.Should().Be("SG.key-123");
        var json = System.Text.Json.JsonDocument.Parse(handler.Body).RootElement;
        json.GetProperty("from").GetProperty("email").GetString().Should().Be("events@mails.test");
        json.GetProperty("from").GetProperty("name").GetString().Should().Be("NLWC Events");
        var to = json.GetProperty("personalizations")[0].GetProperty("to")[0];
        to.GetProperty("email").GetString().Should().Be("ada@example.com");
        to.GetProperty("name").GetString().Should().Be("Ada Obi");
        json.GetProperty("subject").GetString().Should().Be("Subject line");
        json.GetProperty("content")[0].GetProperty("type").GetString().Should().Be("text/html");
        json.GetProperty("content")[0].GetProperty("value").GetString().Should().Be("<p>Hello</p>");
        json.TryGetProperty("attachments", out _).Should().BeFalse();
    }

    [Fact]
    public async Task A_named_sender_overrides_the_default_and_attachments_are_base64_with_their_type()
    {
        var handler = new FakeHandler(HttpStatusCode.Accepted);
        await Service(handler, On).SendEmailAsync(new Mailer("a@example.com"), new Mailer("team@mails.test", "Events Team"), "S", "<p>x</p>",
            new Dictionary<string, byte[]> { ["pass.pdf"] = [1, 2, 3], ["notes.bin"] = [4] });
        var json = System.Text.Json.JsonDocument.Parse(handler.Body).RootElement;
        json.GetProperty("from").GetProperty("email").GetString().Should().Be("team@mails.test");
        json.GetProperty("from").GetProperty("name").GetString().Should().Be("Events Team");
        json.GetProperty("personalizations")[0].GetProperty("to")[0].TryGetProperty("name", out _).Should().BeFalse();   // no empty name
        var files = json.GetProperty("attachments").EnumerateArray().ToList();
        files.Should().HaveCount(2);
        files[0].GetProperty("filename").GetString().Should().Be("pass.pdf");
        files[0].GetProperty("type").GetString().Should().Be("application/pdf");
        files[0].GetProperty("content").GetString().Should().Be(Convert.ToBase64String([1, 2, 3]));
        files[1].GetProperty("type").GetString().Should().Be("application/octet-stream");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]      // e.g. the sender is not a verified identity
    [InlineData(HttpStatusCode.Unauthorized)]   // a wrong or revoked key
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task A_refusal_from_sendgrid_is_reported_as_not_sent(HttpStatusCode status) => (await Service(new FakeHandler(status), On)
        .SendEmailAsync(new Mailer("a@example.com"), null, "S", "<p>x</p>")).Should().BeFalse();

    [Fact]
    public void The_registrar_keys_supply_the_sendgrid_key_and_sender_and_win_over_the_older_email_settings()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Email:ApiKey"] = "SG.old", ["Email:FromAddress"] = "events@nlwc.church", ["Email:WebBaseUrl"] = "https://events.test",
            ["ExternalApiKeys:SendgriApiKey"] = "SG.shared", ["ExternalApiKeys:EmailFromAddress"] = "info@fountainstream.com", ["ExternalApiKeys:EmailFromName"] = "EGFM",
        }).Build();
        var options = config.GetSection(EmailOptions.SectionName).Get<EmailOptions>()!;
        config.GetSection(ExternalApiKeys.SectionName).Get<ExternalApiKeys>()!.ApplyTo(options);

        options.ApiKey.Should().Be("SG.shared");
        options.ResolveSender().Should().Be(("info@fountainstream.com", "EGFM"));
        options.WebBaseUrl.Should().Be("https://events.test");

        var older = new EmailOptions { ApiKey = "SG.old", FromAddress = "events@nlwc.church" };
        new ExternalApiKeys().ApplyTo(older);   // nothing set under ExternalApiKeys: the older settings still send
        older.ApiKey.Should().Be("SG.old");
        older.FromAddress.Should().Be("events@nlwc.church");
    }

    [Fact]
    public async Task A_key_with_a_stray_byte_order_mark_is_cleaned_before_use()
    {
        var handler = new FakeHandler(HttpStatusCode.Accepted);
        (await Service(handler, new EmailOptions { ApiKey = "\uFEFFSG.key-123 ", FromAddress = "events@mails.test" })
            .SendEmailAsync(new Mailer("a@example.com"), null, "S", "<p>x</p>")).Should().BeTrue();
        handler.Request!.Headers.Authorization!.Parameter.Should().Be("SG.key-123");
    }

    [Fact]
    public async Task A_recipient_with_no_address_is_skipped_and_a_network_failure_is_not_sent()
    {
        var handler = new FakeHandler(HttpStatusCode.Accepted);
        (await Service(handler, On).SendEmailAsync(new Mailer("  "), null, "S", "<p>x</p>")).Should().BeFalse();
        handler.Calls.Should().Be(0);

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Throws(new InvalidOperationException("boom"));
        (await new SendGridEmailService(factory.Object, Options.Create(On), NullLogger<SendGridEmailService>.Instance)
            .SendEmailAsync(new Mailer("a@example.com"), null, "S", "<p>x</p>")).Should().BeFalse();
    }

    [Fact]
    public void The_key_is_described_for_the_log_without_revealing_it()
    {
        var text = SendGridEmailService.DescribeKey("SG.abcdefghijklmnop.qrstuvwxyz1234");
        text.Should().Contain("startsWithSG.=True").And.Contain("last4=1234").And.NotContain("abcdefghijklmnop");
        SendGridEmailService.DescribeKey("").Should().Be("key=<empty>");
    }

    [Fact]
    public async Task A_list_is_sent_one_message_per_recipient()
    {
        var handler = new FakeHandler(HttpStatusCode.Accepted);
        await Service(handler, On).SendEmailAsync([new Mailer("a@example.com"), new Mailer("b@example.com")], null, "S", "<p>x</p>");
        handler.Calls.Should().Be(2);
    }

    [Fact]
    public void A_display_name_cannot_inject_header_lines() => new Mailer("a@example.com", "Ada\r\nBcc: x@evil.test \"Obi\"").Format().Should().NotContain("\r").And.NotContain("\n").And.NotContain("\"");

    // ---- templates ----
    private static (EmailTemplateMailer Sut, Mock<IEmailService> Email) Templates(EmailOptions options)
    {
        var email = new Mock<IEmailService>();
        email.Setup(e => e.SendEmailAsync(It.IsAny<Mailer>(), It.IsAny<Mailer?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, byte[]>?>())).ReturnsAsync(true);
        var env = new Mock<IHostEnvironment>();
        env.SetupGet(e => e.EnvironmentName).Returns("Production");
        return (new EmailTemplateMailer(email.Object, Options.Create(options), env.Object, NullLogger<EmailTemplateMailer>.Instance), email);
    }

    [Fact]
    public async Task The_verification_email_links_to_the_portal_with_the_token_encoded()
    {
        var (sut, email) = Templates(new EmailOptions { ApiKey = "k", FromAddress = "f@d.test", WebBaseUrl = "https://events.test/" });
        await sut.SendAsync("ada@example.com", "verify_email", new Dictionary<string, string> { ["token"] = "a+b/c=" });
        email.Verify(e => e.SendEmailAsync(It.Is<Mailer>(m => m.Address == "ada@example.com"), null, "Confirm your email address",
            It.Is<string>(html => html.Contains("https://events.test/verify-email?token=a%2Bb%2Fc%3D")), null), Times.Once);
    }

    [Fact]
    public async Task The_account_exists_email_points_to_sign_in()
    {
        var (sut, email) = Templates(new EmailOptions { ApiKey = "k", FromAddress = "f@d.test", WebBaseUrl = "https://events.test" });
        await sut.SendAsync("ada@example.com", "account_exists", new Dictionary<string, string>());
        email.Verify(e => e.SendEmailAsync(It.IsAny<Mailer>(), null, It.IsAny<string>(), It.Is<string>(h => h.Contains("https://events.test/login")), null), Times.Once);
    }

    [Fact]
    public async Task Nothing_is_sent_for_an_unknown_template_or_while_email_is_off()
    {
        var (on, onEmail) = Templates(new EmailOptions { ApiKey = "k", FromAddress = "f@d.test" });
        await on.SendAsync("a@example.com", "no_such_template", new Dictionary<string, string>());
        var (off, offEmail) = Templates(new EmailOptions());
        await off.SendAsync("a@example.com", "verify_email", new Dictionary<string, string> { ["token"] = "t" });
        onEmail.VerifyNoOtherCalls();
        offEmail.VerifyNoOtherCalls();
    }
}

public class EmailSenderTests
{
    [Theory]
    [InlineData("events@nlwc.church", "events@nlwc.church", "NLWC Events")]
    [InlineData("NLWC Events <events@nlwc.church>", "events@nlwc.church", "NLWC Events")]
    [InlineData("Events Team <events@nlwc.church>", "events@nlwc.church", "Events Team")]
    public void The_sender_is_one_address_and_one_name_whichever_form_the_setting_takes(string setting, string address, string name)
        => new EmailOptions { FromAddress = setting, FromName = "NLWC Events" }.ResolveSender().Should().Be((address, name));
}
