using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using nlwc.ems.Dtos;
using nlwc.ems.Services.Options;

namespace nlwc.ems.Controllers;

/// <summary>Sign-up, sign-in and session. Cookie-based: the session token is httpOnly, so scripts never see it.</summary>
[ApiController]
[Route("api/v1/[controller]")]
public class AuthController(IAccountService accountService, ISessionService sessionService, IMfaService mfaService,
    ITokenGenerator tokens, OriginPolicy origins, IOptions<SecurityOptions> security,
    IGoogleOidcClient google, IGoogleSignInService googleSignIn, IFieldEncryptor encryptor, IOptions<GoogleOptions> googleOptions) : ControllerBase
{
    private const string GoogleStateCookie = "nlwc_google_state";
    private static readonly TimeSpan GoogleStateLifetime = TimeSpan.FromMinutes(10);

    [AllowAnonymous]
    [HttpPost("signup")]
    public async Task<ActionResult<ApiResponse>> SignUp([FromBody] SignUpRequest request)
    {
        await accountService.SignUpAsync(request);
        // The same answer whether or not the email already had an account.
        return Accepted(ApiResponse.Ok("Check your email to confirm your address."));
    }

    [AllowAnonymous]
    [HttpPost("verify-email")]
    public async Task<ActionResult<ApiResponse>> VerifyEmail([FromBody] VerifyEmailRequest request)
    {
        await accountService.VerifyEmailAsync(request.Token);
        return Ok(ApiResponse.Ok("Email confirmed."));
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<ActionResult<ApiResponse<LoginResultDto>>> LogIn([FromBody] LogInRequest request)
    {
        if (!origins.Allows(Request.Headers.Origin.ToString()))
            return BadRequest(ApiResponse<LoginResultDto>.Fail("This request was blocked for your protection.", "bad_origin"));

        var (token, principal) = await accountService.LogInAsync(request.Email, request.Password, request.Surface);

        var csrf = StartSession(token, principal.Surface);

        return Ok(ApiResponse<LoginResultDto>.Ok(new LoginResultDto { CsrfToken = csrf, MfaVerified = principal.MfaVerified, EmailVerified = principal.EmailVerified }));
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<ActionResult<ApiResponse>> LogOut()
    {
        await sessionService.LogOutAsync(User.GetSessionId());
        Response.Cookies.Delete(SessionAuthenticationHandler.SessionCookie, new CookieOptions { Path = "/" });
        Response.Cookies.Delete(SessionAuthenticationHandler.CsrfCookie, new CookieOptions { Path = "/" });
        return Ok(ApiResponse.Ok("Signed out."));
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<ApiResponse<MeDto>>> Me() => Ok(ApiResponse<MeDto>.Ok(new MeDto
    {
        PersonId = User.GetPersonId(), Surface = User.GetSurface() ?? "web", MfaVerified = User.IsMfaVerified(), EmailVerified = User.IsEmailVerified(),
        MfaEnrolled = await mfaService.IsEnrolledAsync(User.GetAccountId())
    }));

    [Authorize]
    [HttpPost("mfa/enroll")]
    public async Task<ActionResult<ApiResponse<MfaEnrollmentDto>>> EnrollMfa()
        => Ok(ApiResponse<MfaEnrollmentDto>.Ok(new MfaEnrollmentDto { OtpauthUri = await mfaService.EnrollAsync(User.GetAccountId()) }));

    [Authorize]
    [HttpPost("mfa/verify")]
    public async Task<ActionResult<ApiResponse>> VerifyMfa([FromBody] MfaCodeRequest request)
    {
        await mfaService.VerifyAsync(User.GetAccountId(), User.GetSessionId(), request.Code);
        return Ok(ApiResponse.Ok("Verified."));
    }

    /// <summary>Sets the httpOnly session cookie and the readable CSRF cookie. Returns the CSRF value.</summary>
    private string StartSession(string token, Surface surface)
    {
        var csrf = tokens.NewToken();
        // A portal sign-in survives closing the browser for as long as the session lives; staff and gate cookies stay session-only.
        var lifetime = SessionPolicy.CookieLifetime(surface);
        var session = new CookieOptions { HttpOnly = true, Secure = security.Value.CookieSecure, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = lifetime };
        Response.Cookies.Append(SessionAuthenticationHandler.SessionCookie, token, session);
        // Readable by the page so it can echo the value in X-CSRF-Token (double-submit).
        Response.Cookies.Append(SessionAuthenticationHandler.CsrfCookie, csrf,
            new CookieOptions { HttpOnly = false, Secure = security.Value.CookieSecure, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = lifetime });
        return csrf;
    }

    /// <summary>Which sign-in methods the web app should offer.</summary>
    [AllowAnonymous]
    [HttpGet("providers")]
    public ActionResult<ApiResponse<ProvidersDto>> Providers()
        => Ok(ApiResponse<ProvidersDto>.Ok(new ProvidersDto { Google = googleOptions.Value.Enabled, GoogleAdmin = googleOptions.Value.AdminEnabled }));

    /// <summary>Sends the browser to Google. The state, nonce and PKCE verifier wait in a short-lived encrypted cookie.
    /// <c>surface=admin</c> signs in to the admin console instead of the web app.</summary>
    [AllowAnonymous]
    [HttpGet("google/start")]
    public IActionResult GoogleStart([FromQuery] string? next, [FromQuery] string? surface)
    {
        var admin = string.Equals(surface, "admin", StringComparison.OrdinalIgnoreCase);
        if (admin ? !googleOptions.Value.AdminEnabled : !googleOptions.Value.Enabled) return NotFound();

        var begin = google.Begin(admin ? googleOptions.Value.AdminRedirectUri : googleOptions.Value.RedirectUri);
        var saved = JsonSerializer.Serialize(new GoogleState(begin.State, begin.Nonce, begin.CodeVerifier, SafeNext(next, admin),
            DateTimeOffset.UtcNow.Add(GoogleStateLifetime).ToUnixTimeSeconds(), admin));
        Response.Cookies.Append(GoogleStateCookie, Convert.ToBase64String(encryptor.EncryptString(saved)), new CookieOptions
        {
            HttpOnly = true, Secure = security.Value.CookieSecure, SameSite = SameSiteMode.Lax, Path = "/api/v1/auth/google", MaxAge = GoogleStateLifetime
        });
        return Redirect(begin.Url);
    }

    /// <summary>Google sends the browser back here after a web app sign-in. Every outcome is a redirect to the web app; failures carry
    /// only a short code.</summary>
    [AllowAnonymous]
    [HttpGet("google/callback")]
    public Task<IActionResult> GoogleCallback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error)
        => CompleteGoogleAsync(admin: false, code, state, error);

    /// <summary>The admin console's own callback (<see cref="GoogleOptions.AdminRedirectUri"/>). A separate address so that even when
    /// the state cookie has expired or gone missing, the person is sent back to the console, not the web app.</summary>
    [AllowAnonymous]
    [HttpGet("google/admin/callback")]
    public Task<IActionResult> GoogleAdminCallback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error)
        => CompleteGoogleAsync(admin: true, code, state, error);

    private async Task<IActionResult> CompleteGoogleAsync(bool admin, string? code, string? state, string? error)
    {
        if (admin ? !googleOptions.Value.AdminEnabled : !googleOptions.Value.Enabled) return NotFound();

        var saved = ReadGoogleState();
        Response.Cookies.Delete(GoogleStateCookie, new CookieOptions { Path = "/api/v1/auth/google" });
        // A sign-in started for the other surface never completes here: the redirect URI it was issued for would not match anyway.
        if (saved is not null && saved.Admin != admin) saved = null;
        var next = saved?.Next ?? SafeNext(null, admin);

        if (error is not null) return Back(admin, error == "access_denied" ? "google_cancelled" : "google_failed", next);
        if (saved is null || code is null || state is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(saved.State)))
            return Back(admin, "google_failed", next);

        try
        {
            var o = googleOptions.Value;
            var identity = await google.CompleteAsync(code, saved.Verifier, saved.Nonce, admin ? o.AdminRedirectUri : o.RedirectUri);
            var surface = admin ? Surface.Admin : Surface.Web;
            var (token, _) = await googleSignIn.SignInAsync(identity, surface);
            StartSession(token, surface);
            return Redirect(BaseUrl(admin) + next);
        }
        catch (UnauthorizedException e)
        {
            return Back(admin, e.Code ?? "google_failed", next);
        }
    }

    private string BaseUrl(bool admin) => (admin ? googleOptions.Value.AdminBaseUrl : googleOptions.Value.WebBaseUrl).TrimEnd('/');

    // The web app has a /login page; the admin console shows its sign-in form at any path while signed out.
    private RedirectResult Back(bool admin, string error, string next)
        => Redirect($"{BaseUrl(admin)}{(admin ? next : "/login")}{(admin && next.Contains('?') ? '&' : '?')}error={Uri.EscapeDataString(error)}{(admin ? "" : $"&next={Uri.EscapeDataString(next)}")}");

    private GoogleState? ReadGoogleState()
    {
        try
        {
            if (!Request.Cookies.TryGetValue(GoogleStateCookie, out var raw)) return null;
            var state = JsonSerializer.Deserialize<GoogleState>(encryptor.DecryptString(Convert.FromBase64String(raw)));
            return state is not null && state.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? state : null;
        }
        catch (Exception e) when (e is FormatException or JsonException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Only a path on this site: starts with one slash, so never another host.</summary>
    private static string SafeNext(string? next, bool admin = false)
        => next is { Length: > 0 and <= 300 } && next[0] == '/' && !next.StartsWith("//") && !next.Contains('\\') && !next.Contains('\r') && !next.Contains('\n') ? next : admin ? "/" : "/dashboard";

    private sealed record GoogleState(string State, string Nonce, string Verifier, string Next, long ExpiresAt, bool Admin = false);
}
