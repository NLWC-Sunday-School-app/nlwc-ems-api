namespace nlwc.ems.Services.Options;

/// <summary>The SendGrid account settings, under the same section and key names the Registrar API uses, so both apps share one
/// configuration. The key is a secret: set <c>ExternalApiKeys__SendgriApiKey</c> in the server's <c>.env</c>, or user-secrets
/// locally, never in a committed file. ("Sendgri" is Registrar's spelling and is kept so the keys match.)</summary>
public class ExternalApiKeys
{
    public const string SectionName = "ExternalApiKeys";

    public string SendgriApiKey { get; set; } = string.Empty;
    public string EmailFromAddress { get; set; } = string.Empty;
    public string EmailFromName { get; set; } = string.Empty;

    /// <summary>Copies whatever is set here over the <see cref="EmailOptions"/> the rest of the API reads. Empty values leave the
    /// older <c>Email:*</c> settings in place, so a server that still has <c>Email__ApiKey</c> keeps sending.</summary>
    public void ApplyTo(EmailOptions email)
    {
        if (!string.IsNullOrWhiteSpace(SendgriApiKey)) email.ApiKey = SendgriApiKey;
        if (!string.IsNullOrWhiteSpace(EmailFromAddress)) email.FromAddress = EmailFromAddress;
        if (!string.IsNullOrWhiteSpace(EmailFromName)) email.FromName = EmailFromName;
    }
}
