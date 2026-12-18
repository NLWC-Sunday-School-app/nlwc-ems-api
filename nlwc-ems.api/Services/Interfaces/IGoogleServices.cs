using nlwc.ems.Core.Models;

namespace nlwc.ems.Services.Interfaces;

/// <summary>What Google vouches for after a successful sign-in.</summary>
public sealed record GoogleIdentity(string Sub, string Email, bool EmailVerified, string GivenName, string FamilyName);

/// <summary>The redirect to Google plus the secrets that must come back with the callback.</summary>
public sealed record GoogleAuthorization(string Url, string State, string Nonce, string CodeVerifier);

/// <summary>Talks to Google: builds the authorization URL (authorization code + PKCE) and trades the code for the person's identity.</summary>
public interface IGoogleOidcClient
{
    /// <summary><paramref name="redirectUri"/> is where Google sends the browser back; the same value must reach <see cref="CompleteAsync"/>.</summary>
    GoogleAuthorization Begin(string redirectUri);

    /// <summary>Exchanges the code server-to-server and checks the ID token's issuer, audience, expiry and nonce. Throws
    /// <see cref="UnauthorizedException"/> (code <c>google_failed</c>) when anything is off.</summary>
    Task<GoogleIdentity> CompleteAsync(string code, string codeVerifier, string nonce, string redirectUri);
}

public interface IGoogleSignInService
{
    /// <summary>Finds or links the account for a Google identity and opens a session on <paramref name="surface"/>. Only a web
    /// sign-in creates an account; the admin console refuses an unknown identity with <c>google_no_account</c>.</summary>
    Task<(string Token, SessionPrincipal Principal)> SignInAsync(GoogleIdentity identity, Surface surface = Surface.Web);
}
