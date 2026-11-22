namespace nlwc.ems.Services.Interfaces;

/// <summary>The welcome email a new account holder gets, explaining how to register their children for the event that is open now.</summary>
public interface IWelcomeGuideService
{
    /// <summary>Sends the guide. Never throws: a failed or skipped email must not stop anyone signing up. Nothing is sent when no event is open for registration.</summary>
    Task SendAsync(string email, string givenName);
}
