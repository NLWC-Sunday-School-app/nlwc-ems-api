using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using nlwc.ems.Services.Options;

namespace nlwc.ems.Services.Messaging;

/// <summary>Sends through SendGrid's v3 Mail Send API (<c>POST /v3/mail/send</c>), one message per recipient. SendGrid answers
/// 202 Accepted when it has queued the message; anything else is a refusal whose body says why, and that body is logged.</summary>
public class SendGridEmailService(IHttpClientFactory httpClientFactory, IOptions<EmailOptions> options, ILogger<SendGridEmailService> logger) : IEmailService
{
    public async Task<bool> SendEmailAsync(Mailer emailto, Mailer? emailfrom, string subject, string htmlcontent, Dictionary<string, byte[]>? attachments = null)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            logger.LogWarning("Email to {To} was not sent: email is not configured (Email:ApiKey and Email:FromAddress).", emailto.Address);
            return false;
        }

        var (fromAddress, fromName) = emailfrom is { Address.Length: > 0 } ? (emailfrom.Address, emailfrom.Name) : settings.ResolveSender();
        var body = new Dictionary<string, object?>
        {
            ["personalizations"] = new[] { new { to = new[] { Address(emailto.Address, emailto.Name) } } },
            ["from"] = Address(fromAddress, fromName),
            ["subject"] = subject,
            ["content"] = new[] { new { type = "text/html", value = htmlcontent } },
        };
        if (attachments is { Count: > 0 })
            body["attachments"] = attachments.Select(a => new { content = Convert.ToBase64String(a.Value), filename = a.Key, type = ContentTypeFor(a.Key), disposition = "attachment" }).ToArray();

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.BaseUrl.TrimEnd('/')}/mail/send") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());

        try
        {
            using var response = await httpClientFactory.CreateClient().SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogError("SendGrid refused the email to {To} from {From}: {StatusCode} {Body}", emailto.Address, fromAddress, (int)response.StatusCode,
                    await response.Content.ReadAsStringAsync());
                return false;
            }
            logger.LogInformation("Email to {To} accepted by SendGrid ({MessageId})", emailto.Address,
                response.Headers.TryGetValues("X-Message-Id", out var ids) ? ids.FirstOrDefault() : null);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "Could not reach SendGrid to send the email to {To}", emailto.Address);
            return false;
        }
    }

    public async Task SendEmailAsync(List<Mailer> emailto, Mailer? emailfrom, string subject, string htmlcontent, Dictionary<string, byte[]>? attachments = null)
    {
        foreach (var recipient in emailto) await SendEmailAsync(recipient, emailfrom, subject, htmlcontent, attachments);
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
