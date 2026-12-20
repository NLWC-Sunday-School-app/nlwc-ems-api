namespace nlwc.ems.Services.Options;

/// <summary>Outbound email, sent through SendGrid. The key and sender are normally set under <see cref="ExternalApiKeys"/>
/// (<c>ExternalApiKeys__SendgriApiKey</c>, shared with the Registrar API), which overrides <c>Email:ApiKey</c>, <c>Email:FromAddress</c>
/// and <c>Email:FromName</c>. The key is a secret: never put it in a committed file.</summary>
public class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>A SendGrid API key with the "Mail Send" permission (starts with <c>SG.</c>).</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>The sender. SendGrid only accepts an address it has verified: a Single Sender, or any address on a domain
    /// authenticated in SendGrid. A bare address (<c>events@nlwc.church</c>) or one with a name (<c>NLWC Events &lt;events@nlwc.church&gt;</c>).</summary>
    public string FromAddress { get; set; } = string.Empty;

    public string FromName { get; set; } = "NLWC Events";

    public string BaseUrl { get; set; } = "https://api.sendgrid.com/v3";

    /// <summary>Where the portal lives, for the links inside emails (no trailing slash).</summary>
    public string WebBaseUrl { get; set; } = "https://events.nlwc.church";

    public bool Enabled => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(FromAddress);

    /// <summary>The sender as one address plus one display name, whichever form <see cref="FromAddress"/> takes.</summary>
    public (string Address, string Name) ResolveSender()
        => System.Net.Mail.MailAddress.TryCreate(FromAddress.Trim(), out var parsed)
            ? (parsed.Address, string.IsNullOrWhiteSpace(parsed.DisplayName) ? FromName : parsed.DisplayName)
            : (FromAddress.Trim(), FromName);
}
