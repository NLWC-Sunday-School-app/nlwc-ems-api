using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using nlwc.ems.Core.Security;
using nlwc.ems.Data.EFCore;
using nlwc.ems.Dtos;
using nlwc.ems.Services.Implementations;
using nlwc.ems.Services.Messaging;
using nlwc.ems.Services.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseEmsSerilog();

builder.Services
    .AddControllers(options => options.Filters.Add<AuditDenialFilter>())
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
    .AddEmsInvalidModelResponse();

// MySQL via Pomelo. The server version is read once at startup (AutoDetect opens a connection, so it must not run per request).
var emsConnection = nlwc.ems.Data.EFCore.ConnectionStrings.Normalize(builder.Configuration.GetConnectionString("EmsDatabase"));
var emsServerVersion = ServerVersion.AutoDetect(emsConnection);
builder.Services.AddDbContext<EmsDbContext>(options => options
    .UseMySql(emsConnection, emsServerVersion)
    .UseSnakeCaseNamingConvention());

// Read by BaseDao to stamp CreatedBy/CreatedByIp/ModifiedBy/ModifiedByIp on every save.
builder.Services.AddHttpContextAccessor();

builder.Services.AddEmsCors(builder.Configuration);
builder.Services.AddSingleton(new OriginPolicy(builder.Configuration.GetAllowedOrigins()));
// Checked before anything else (including migrations) so a wrong key stops the app with a clear message, not a 500 at first sign-up.
if (!SecurityOptions.IsValidMasterKey(builder.Configuration[$"{SecurityOptions.SectionName}:MasterKey"]))
    throw new InvalidOperationException("Security:MasterKey must be 64 hex characters (32 bytes). Generate one with: openssl rand -hex 32");
builder.Services.Configure<SecurityOptions>(builder.Configuration.GetSection(SecurityOptions.SectionName));

builder.Services.Configure<GoogleOptions>(builder.Configuration.GetSection(GoogleOptions.SectionName));
builder.Services.AddHttpClient();

// Email: SendGrid sends it; EmailTemplateMailer turns the app's named messages into emails (and only logs while email is unconfigured).
// The account (key and sender) comes from ExternalApiKeys, the same keys the Registrar API uses; Email keeps the links and endpoint.
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.PostConfigure<EmailOptions>(o => (builder.Configuration.GetSection(ExternalApiKeys.SectionName).Get<ExternalApiKeys>() ?? new()).ApplyTo(o));
builder.Services.AddSingleton<IEmailService, SendGridEmailService>();

// Everything under these namespaces is registered against the interfaces it implements.
builder.Services
    .AddImplementationsFromNamespace<EmsDbContext>("nlwc.ems.Data.EFCore.Implementations")
    .AddImplementationsFromNamespace<EditionService>("nlwc.ems.Services.Implementations");
// Registered after the scan so it replaces the placeholder ConsoleMailer.
builder.Services.AddScoped<IMailer, EmailTemplateMailer>();
builder.Services.AddSingleton(TimeProvider.System);

// Cookie-session authentication; permissions arrive as claims, so RequirePermission and the base controllers read one thing.
builder.Services.AddAuthentication(SessionAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationHandler.SchemeName, null);
builder.Services.AddEmsPermissionAuthorization();
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, EmsAuthorizationResultHandler>();

builder.Services.AddHealthChecks();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new() { Title = "nlwc-ems-api", Version = "v1" });
    options.AddSecurityDefinition("Session", new OpenApiSecurityScheme
    {
        Name = SessionAuthenticationHandler.SessionCookie,
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Cookie,
        Description = "The httpOnly session cookie set by POST /api/v1/auth/login. Mutations also need X-CSRF-Token."
    });
});

var app = builder.Build();

if (!app.Configuration.GetValue("Security:RequireMfa", true))
    app.Logger.LogWarning("Security:RequireMfa is OFF: every session counts as MFA-verified. Never run production like this.");

using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<EmsDbContext>().Database.Migrate();
}

// First super admin: no one else can grant the first role. Sign up first, then run once with the account's email.
var bootstrap = Array.IndexOf(args, "--bootstrap-admin");
if (bootstrap >= 0)
{
    var email = args[bootstrap + 1].Trim().ToLowerInvariant();
    using var scope = app.Services.CreateScope();
    var account = await scope.ServiceProvider.GetRequiredService<IAccountDao>().RetrieveByEmailAsync(email)
        ?? throw new InvalidOperationException("No account with that email. Sign up first.");
    // --password-only: the role is already granted; just set the password (below) without adding a second grant.
    if (!args.Contains("--password-only"))
    {
        await scope.ServiceProvider.GetRequiredService<IRoleGrantService>()
            .GrantAsync(account.Id, new GrantRoleRequest { AccountId = account.Id, Role = "super_admin", Reason = "bootstrap" });
        Console.WriteLine($"Granted super_admin to {email}");
    }

    // A Google-only account has no password, and the staff console signs in with one. BOOTSTRAP_PASSWORD (an environment variable, so it
    // never lands in shell history or the process list) sets it for this account.
    var newPassword = Environment.GetEnvironmentVariable("BOOTSTRAP_PASSWORD");
    if (!string.IsNullOrEmpty(newPassword))
    {
        if (newPassword.Length < 12) throw new InvalidOperationException("BOOTSTRAP_PASSWORD must be at least 12 characters.");
        account.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(newPassword);
        await scope.ServiceProvider.GetRequiredService<IAccountDao>().UpdateAsync(account);
        Console.WriteLine($"Password set for {email}");
    }
    return;
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseEmsForwardedHeaders();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseHttpsRedirection();
app.UseCors("EmsWeb");

app.UseAuthentication();
app.UseMiddleware<CsrfProtectionMiddleware>();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health");

app.Run();

// Lets the test project boot the real app.
public partial class Program;
