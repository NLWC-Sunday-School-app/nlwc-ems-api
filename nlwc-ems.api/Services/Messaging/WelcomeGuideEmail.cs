using System.Net;
using System.Reflection;
using System.Text;

namespace nlwc.ems.Services.Messaging;

/// <summary>The open event the welcome guide is written around.</summary>
public record WelcomeGuideEdition(string Name, string Slug, DateOnly StartsOn, DateOnly EndsOn, string? VenueName, string? VenueAddress,
    TimeOnly? PickupStart, TimeOnly? PickupEnd, int? CampMinAge, int? CampMaxAge);

/// <summary>Fills the welcome-guide template (copied from documentation/design/email/welcome-guide.html) for a new account holder.
/// Everything that varies is HTML-encoded here.</summary>
public static class WelcomeGuideEmail
{
    private const string Template = "Templates/welcome-guide.html";

    public static string Subject(string editionName) => $"Welcome to NLWC Events: register your children for {editionName}";

    /// <summary>"Walk-in, Camp (ages 10–16, by request) or Online". Camp is listed only when the event has a camp age range.</summary>
    public static string Modes(WelcomeGuideEdition e)
    {
        if (e.CampMinAge is null && e.CampMaxAge is null) return "Walk-in or Online";
        var ages = e.CampMaxAge is null ? $"{e.CampMinAge}+" : $"{e.CampMinAge ?? 0}–{e.CampMaxAge}";
        return $"Walk-in, Camp (ages {ages}, by request) or Online";
    }

    public static string Render(string givenName, WelcomeGuideEdition edition, string webBaseUrl)
    {
        var web = webBaseUrl.TrimEnd('/');
        var venue = string.Join(", ", new[] { edition.VenueName, edition.VenueAddress }.Where(v => !string.IsNullOrWhiteSpace(v)));
        var values = new Dictionary<string, string>
        {
            ["given_name"] = Enc(givenName),
            ["event_name"] = Enc(edition.Name),
            ["dates"] = Enc(RegistrationConfirmationEmail.FormatDates(edition.StartsOn, edition.EndsOn)),
            ["venue_phrase"] = venue.Length > 0 ? Enc($" at {venue}") : "",
            ["pickup_phrase"] = edition.PickupStart is { } a && edition.PickupEnd is { } b ? Enc($", with walk-in pick-up {RegistrationConfirmationEmail.FormatWindow(a, b)} daily") : "",
            ["modes"] = Enc(Modes(edition)),
            ["logo_url"] = Enc($"{web}/nlwc-logo-coloured.png"),
            ["profile_url"] = Enc($"{web}/profile"),
            ["event_url"] = Enc($"{web}/events/{Uri.EscapeDataString(edition.Slug)}"),
            ["dashboard_url"] = Enc($"{web}/dashboard"),
            ["privacy_url"] = Enc($"{web}/privacy"),
        };
        var html = LoadTemplate();
        foreach (var (key, value) in values) html = html.Replace("{{" + key + "}}", value);
        return html;
    }

    private static string Enc(string value) => WebUtility.HtmlEncode(value);

    private static string LoadTemplate()
    {
        using var stream = typeof(WelcomeGuideEmail).Assembly.GetManifestResourceStream(Template)
            ?? throw new InvalidOperationException($"The email template {Template} is not embedded in the API.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
