using System.Globalization;
using System.Net;

namespace nlwc.ems.Services.Messaging;

public enum CustodyEmailKind { CheckedIn, CheckedOut, ArrivedAtCamp, LeftCamp }

/// <summary>What the parent is told after each check-in and check-out. Times are in the edition's timezone.</summary>
public record CustodyEmailModel(CustodyEmailKind Kind, string GuardianFirstName, string ChildFirstName, string ChildFullName, string Reference,
    string EditionName, string? VenueName, DateTime LocalTime, string? BroughtBy, string? CollectorName, string? CollectorRelationship);

/// <summary>The short email a parent gets each time their child is checked in or out. Everything that varies is HTML-encoded.
/// It never names the staff member.</summary>
public static class CustodyEmail
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");

    public static string Subject(CustodyEmailModel m) => m.Kind switch
    {
        CustodyEmailKind.CheckedIn => $"{m.ChildFirstName} has been checked in: {m.EditionName}",
        CustodyEmailKind.CheckedOut => $"{m.ChildFirstName} has been checked out: {m.EditionName}",
        CustodyEmailKind.ArrivedAtCamp => $"{m.ChildFirstName} has arrived at camp: {m.EditionName}",
        _ => $"{m.ChildFirstName} has left camp: {m.EditionName}"
    };

    /// <summary>"8:42am".</summary>
    public static string Time(DateTime local) => local.ToString("h:mm", CultureInfo.InvariantCulture) + (local.Hour < 12 ? "am" : "pm");

    /// <summary>"Mon 21 December 2026".</summary>
    public static string Date(DateTime local) => local.ToString("ddd d MMMM yyyy", En);

    /// <summary>The one sentence that says what happened, as plain text.</summary>
    public static string Sentence(CustodyEmailModel m)
    {
        var when = $"at {Time(m.LocalTime)} on {Date(m.LocalTime)}";
        var place = string.IsNullOrWhiteSpace(m.VenueName) ? "" : $" at {m.VenueName}";
        var collector = string.IsNullOrWhiteSpace(m.CollectorRelationship) ? m.CollectorName : $"{m.CollectorName} ({m.CollectorRelationship})";
        return m.Kind switch
        {
            CustodyEmailKind.CheckedIn => $"{m.ChildFullName} was checked in{place} {when}." + (string.IsNullOrWhiteSpace(m.BroughtBy) ? "" : $" Brought by {m.BroughtBy}."),
            CustodyEmailKind.CheckedOut => $"{m.ChildFullName} was checked out {when} and collected by {collector}.",
            CustodyEmailKind.ArrivedAtCamp => $"{m.ChildFullName} arrived at camp{place} {when}." + (string.IsNullOrWhiteSpace(m.BroughtBy) ? "" : $" Brought by {m.BroughtBy}."),
            _ => $"{m.ChildFullName} left camp {when} with {collector}."
        };
    }

    public static string Render(CustodyEmailModel m, string webBaseUrl)
    {
        var web = webBaseUrl.TrimEnd('/');
        var heading = m.Kind switch
        {
            CustodyEmailKind.CheckedIn => "Checked in",
            CustodyEmailKind.CheckedOut => "Checked out",
            CustodyEmailKind.ArrivedAtCamp => "Arrived at camp",
            _ => "Left camp"
        };
        return $"""
<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{Enc(Subject(m))}</title></head>
<body style="margin:0;padding:0;background:#f4f4f5;font-family:Arial,Helvetica,sans-serif;color:#18181b;">
<table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#f4f4f5;padding:24px 0;"><tr><td align="center">
<table role="presentation" width="560" cellpadding="0" cellspacing="0" style="max-width:560px;width:100%;background:#ffffff;border-radius:8px;">
<tr><td style="padding:24px 28px 8px;"><img src="{Enc($"{web}/nlwc-logo-coloured.png")}" alt="NLWC" height="40" style="display:block;border:0;"></td></tr>
<tr><td style="padding:8px 28px 0;"><p style="margin:0;font-size:13px;color:#52525b;text-transform:uppercase;letter-spacing:.04em;">{Enc(m.EditionName)}</p>
<h1 style="margin:4px 0 16px;font-size:22px;">{Enc(heading)}: {Enc(m.ChildFirstName)}</h1></td></tr>
<tr><td style="padding:0 28px;font-size:16px;line-height:1.5;">
<p style="margin:0 0 12px;">Hello {Enc(m.GuardianFirstName)},</p>
<p style="margin:0 0 12px;">{Enc(Sentence(m))}</p>
<p style="margin:0 0 12px;color:#52525b;font-size:14px;">Reference {Enc(m.Reference)}</p>
<p style="margin:0 0 24px;">If this is not what you expected, contact the event team at the venue straight away.</p>
</td></tr>
<tr><td style="padding:16px 28px 24px;border-top:1px solid #e4e4e7;font-size:12px;color:#71717a;">You get this email each time your child is checked in or out.
<a href="{Enc($"{web}/privacy")}" style="color:#71717a;">Privacy</a></td></tr>
</table></td></tr></table></body></html>
""";
    }

    private static string Enc(string value) => WebUtility.HtmlEncode(value);
}
