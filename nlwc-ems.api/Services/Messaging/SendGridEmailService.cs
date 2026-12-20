using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using nlwc.ems.Services.Options;

namespace nlwc.ems.Services.Messaging;

/// <summary>Sends through SendGrid's v3 Mail Send API (<c>POST /v3/mail/send</c>), one message per recipient. SendGrid answers
/// 202 Accepted when it has queued the message; anything else is a refusal whose body says why, and that body is logged.
/// Matches the Registrar API's sender: same configuration keys, the same key cleaning and the same "[EmailSend]" log lines. Unlike
/// Registrar it does not BCC a registration mailbox, so parents' details are not copied to anyone else.</summary>
public class SendGridEmailService(IHttpClientFactory httpClientFactory, IOptions<EmailOptions> options, ILogger<SendGridEmailService> logger) : IEmailService
{
    public async Task<bool> SendEmailAsync(Mailer emailto, Mailer? emailfrom, string subject, string htmlcontent, Dictionary<string, byte[]>? attachments = null)
    {
        // As in Registrar, every outcome is logged with the "[EmailSend]" prefix, the recipient and the subject, so one grep for an
        // address shows: ATTEMPT -> SENT / FAILED / SKIPPED.
        var recipient = emailto.Address?.Trim();
        if (string.IsNullOrEmpty(recipient))
        {
            logger.LogError("[EmailSend] SKIPPED - recipient has no email address. name={Name} subject={Subject}", emailto.Name, subject);
            return false;
        }
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogWarning("[EmailSend] SKIPPED - email is not configured (ExternalApiKeys:SendgriApiKey and ExternalApiKeys:EmailFromAddress). to={To} subject={Subject}",
                recipient, subject);
            return false;
        }

        var apiKey = CleanApiKey(settings.ApiKey);
        var (fromAddress, fromName) = emailfrom is { Address.Length: > 0 } ? (emailfrom.Address, emailfrom.Name) : settings.ResolveSender();
        var body = new Dictionary<string, object?>
        {
            ["personalizations"] = new[] { new { to = new[] { Address(recipient, emailto.Name) } } },
            ["from"] = Address(fromAddress, fromName),
            ["subject"] = subject,
            ["content"] = new[] { new { type = "text/html", value = htmlcontent } },
        };
        if (attachments is { Count: > 0 })
            body["attachments"] = attachments.Select(a => new { content = Convert.ToBase64String(a.Value), filename = a.Key, type = ContentTypeFor(a.Key), disposition = "attachment" }).ToArray();

        try
        {
            logger.LogInformation("[EmailSend] ATTEMPT to={To} from={From} subject={Subject}", recipient, fromAddress, subject);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.BaseUrl.TrimEnd('/')}/mail/send") { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var response = await httpClientFactory.CreateClient().SendAsync(request);
            var messageId = response.Headers.TryGetValues("X-Message-Id", out var ids) ? ids.FirstOrDefault() : null;
            if (response.IsSuccessStatusCode)
            {
                logger.LogInformation("[EmailSend] SENT (accepted by SendGrid, not proof of inbox delivery) to={To} subject={Subject} status={Status} sendgridMessageId={MessageId}",
                    recipient, subject, (int)response.StatusCode, messageId);
                return true;
            }
            logger.LogError("[EmailSend] FAILED to={To} from={From} subject={Subject} status={Status} body={Body}",
                recipient, fromAddress, subject, (int)response.StatusCode, await response.Content.ReadAsStringAsync());
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                logger.LogError("[EmailSend] AUTH DIAGNOSTIC (key used for this request): {Key}", DescribeKey(settings.ApiKey));
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[EmailSend] FAILED (exception) to={To} subject={Subject}", recipient, subject);
            return false;
        }
    }

    public async Task SendEmailAsync(List<Mailer> emailto, Mailer? emailfrom, string subject, string htmlcontent, Dictionary<string, byte[]>? attachments = null)
    {
        foreach (var recipient in emailto) await SendEmailAsync(recipient, emailfrom, subject, htmlcontent, attachments);
    }

    /// <summary>A key pasted from a document can carry a byte-order mark or other non-ASCII characters, which .NET refuses in a header.
    /// They are stripped, with a warning, as Registrar does.</summary>
    private string CleanApiKey(string key)
    {
        var clean = new string(key.Where(c => c < 128).ToArray()).Trim();
        if (clean != key.Trim()) logger.LogWarning("The SendGrid API key contained non-ASCII characters; they were stripped. Fix the key in configuration.");
        return clean;
    }

    /// <summary>A safe one-line description of a key for the log: its length, whether it starts with "SG.", any stray characters,
    /// a short SHA-256 fingerprint and its last 4 characters. Compare fingerprints to tell whether two places hold the same key.</summary>
    public static string DescribeKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return key is null ? "key=<null>" : "key=<empty>";
        var odd = key.Where(c => c > 127 || char.IsWhiteSpace(c)).Select(c => $"U+{(int)c:X4}");
        var clean = new string(key.Where(c => c < 128).ToArray()).Trim();
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clean)))[..10];
        return $"rawLength={key.Length} cleanedLength={clean.Length} startsWithSG.={clean.StartsWith("SG.", StringComparison.Ordinal)} " +
               $"stray=[{string.Join(",", odd)}] sha256Prefix={fingerprint} last4={(clean.Length >= 4 ? clean[^4..] : "n/a")}";
    }

    /// <summary>SendGrid wants <c>{ email, name }</c>; an empty name is left out, and line breaks never reach a header.</summary>
    private static Dictionary<string, string> Address(string email, string? name)
    {
        var a = new Dictionary<string, string> { ["email"] = email.Trim() };
        var clean = name?.Replace("\r", " ").Replace("\n", " ").Trim();
        if (!string.IsNullOrEmpty(clean)) a["name"] = clean;
        return a;
    }

    private static string ContentTypeFor(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".csv" => "text/csv",
        ".txt" => "text/plain",
        _ => "application/octet-stream"
    };
}
