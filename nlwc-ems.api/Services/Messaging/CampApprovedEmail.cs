using System.Net;
using System.Text;

namespace nlwc.ems.Services.Messaging;

public record CampApprovedChild(string GivenName, string FullName, int? Age, string Reference);

/// <summary>Fills the camp-approval template for one parent or guardian, sent when staff approve a camp request.
/// Everything that varies is HTML-encoded here.</summary>
public static class CampApprovedEmail
{
    private const string Template = "Templates/camp-approved.html";

    public static string Subject(string childFirstName, string editionName) => $"Camp place confirmed: {childFirstName} is going to camp at {editionName}";

    public static string Render(string guardianFirstName, CampApprovedChild child, ConfirmationEdition edition, string webBaseUrl)
    {
        var html = LoadTemplate();
        var web = webBaseUrl.TrimEnd('/');
        var venue = string.Join(", ", new[] { edition.VenueName, edition.VenueAddress }.Where(v => !string.IsNullOrWhiteSpace(v)));
        var values = new Dictionary<string, string>
        {
            ["guardian_first_name"] = Enc(guardianFirstName),
            ["child_first_name"] = Enc(child.GivenName),
            ["child_full_name"] = Enc(child.FullName),
            ["age_suffix"] = child.Age is { } age ? Enc($" (age {age})") : "",
            ["reference"] = Enc(child.Reference),
            ["edition_name"] = Enc(edition.Name),
            ["dates"] = Enc(RegistrationConfirmationEmail.FormatDates(edition.StartsOn, edition.EndsOn)),
            ["venue"] = Enc(venue.Length > 0 ? venue : "To be announced"),
            ["logo_url"] = Enc($"{web}/nlwc-logo-coloured.png"),
            ["passes_url"] = Enc($"{web}/dashboard"),
            ["privacy_url"] = Enc($"{web}/privacy"),
            ["hashtag"] = Enc(Hashtag(edition.Name)),
        };
        foreach (var (key, value) in values) html = html.Replace("{{" + key + "}}", value);
        return html;
    }

    /// <summary>"Bible Bootcamp 2026" becomes "#BibleBootcamp2026".</summary>
    public static string Hashtag(string editionName) => "#" + string.Concat(editionName.Where(char.IsLetterOrDigit));

    private static string Enc(string value) => WebUtility.HtmlEncode(value);

    private static string LoadTemplate()
    {
        using var stream = typeof(CampApprovedEmail).Assembly.GetManifestResourceStream(Template)
            ?? throw new InvalidOperationException($"The email template {Template} is not embedded in the API.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
