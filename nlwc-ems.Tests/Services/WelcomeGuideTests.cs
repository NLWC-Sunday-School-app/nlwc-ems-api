using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using nlwc.ems.Core.Models;
using nlwc.ems.Services.Implementations;
using nlwc.ems.Services.Messaging;
using nlwc.ems.Services.Options;

namespace nlwc.ems.Tests.Services;

public class WelcomeGuideTests
{
    private static readonly WelcomeGuideEdition Bootcamp = new("Bible Bootcamp 2026", "bible-bootcamp-2026", new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 23),
        "Faith Plaza", "Bariga, Lagos", new TimeOnly(16, 0), new TimeOnly(18, 0), 10, 16);

    [Fact]
    public void The_guide_names_the_event_and_leaves_no_placeholder_behind()
    {
        var html = WelcomeGuideEmail.Render("Ada", Bootcamp, "https://events.example.org/");
        html.Should().Contain("Welcome, Ada!").And.Contain("Bible Bootcamp 2026").And.Contain("Faith Plaza, Bariga, Lagos").And.Contain("4 – 6pm daily")
            .And.Contain("Walk-in, Camp (ages 10–16, by request) or Online")
            .And.Contain("https://events.example.org/events/bible-bootcamp-2026").And.Contain("https://events.example.org/profile");
        html.Should().NotContain("{{");
    }

    [Fact]
    public void A_name_cannot_inject_markup()
    {
        WelcomeGuideEmail.Render("<script>x</script>", Bootcamp, "https://events.example.org").Should().NotContain("<script>x");
    }

    [Fact]
    public void Camp_and_pick_up_are_left_out_when_the_event_has_none()
    {
        var plain = Bootcamp with { CampMinAge = null, CampMaxAge = null, PickupStart = null, PickupEnd = null, VenueName = null, VenueAddress = null };
        var html = WelcomeGuideEmail.Render("Ada", plain, "https://events.example.org");
        html.Should().Contain("Walk-in or Online").And.NotContain("Camp (").And.NotContain("pick-up").And.NotContain(" at ,");
        html.Should().NotContain("{{");
    }

    private static EventEdition Edition(string name, DateOnly start, RegistrationWindow window = RegistrationWindow.Open) => new()
    {
        Name = name, Slug = name.ToLowerInvariant().Replace(' ', '-'), StartsOn = start, EndsOn = start.AddDays(2), RegistrationWindow = window, Visibility = EditionVisibility.Public
    };

    private static (WelcomeGuideService Sut, Mock<IEmailService> Email) Build(params EventEdition[] editions)
    {
        var dao = new Mock<IEditionDao>();
        dao.Setup(d => d.RetrievePublicAsync()).ReturnsAsync(editions.ToList());
        var email = new Mock<IEmailService>();
        email.Setup(e => e.SendEmailAsync(It.IsAny<Mailer>(), It.IsAny<Mailer?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, byte[]>?>())).ReturnsAsync(true);
        return (new WelcomeGuideService(dao.Object, email.Object, Options.Create(new MailgunOptions()), NullLogger<WelcomeGuideService>.Instance), email);
    }

    [Fact]
    public async Task The_guide_is_about_the_soonest_event_that_is_open_for_registration()
    {
        var future = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30);
        var (sut, email) = Build(Edition("Later Event", future.AddDays(60)), Edition("Closed Event", future.AddDays(-5), RegistrationWindow.Closed), Edition("Soon Event", future));
        await sut.SendAsync("ada@example.com", "Ada");
        email.Verify(e => e.SendEmailAsync(It.Is<Mailer>(m => m.Address == "ada@example.com"), null, It.Is<string>(s => s.Contains("Soon Event")), It.IsAny<string>(), null), Times.Once);
    }

    [Fact]
    public async Task Nothing_is_sent_when_no_event_is_open()
    {
        var (sut, email) = Build(Edition("Not Yet", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), RegistrationWindow.NotOpen));
        await sut.SendAsync("ada@example.com", "Ada");
        email.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task A_failure_sending_never_stops_sign_up()
    {
        var (sut, email) = Build(Edition("Soon Event", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30)));
        email.Setup(e => e.SendEmailAsync(It.IsAny<Mailer>(), It.IsAny<Mailer?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, byte[]>?>())).ThrowsAsync(new HttpRequestException("down"));
        await sut.Invoking(s => s.SendAsync("ada@example.com", "Ada")).Should().NotThrowAsync();
    }
}
