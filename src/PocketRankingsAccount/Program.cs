using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;

if (args is ["--migrate-database"])
{
    await DatabaseRoleSecurity.MigrateAsync(AccountRepository.ApplyMigrationAsync);
    return;
}
var builder = WebApplication.CreateBuilder(args);
ProductionHostingSecurity.AddSecretFiles(builder.Configuration);
using var hostingSecurity = ProductionHostingSecurity.Configure(builder, "pocketrankings-account");
if (!builder.Environment.IsDevelopment())
{
    ProductionHostingSecurity.RequireHashKey(builder.Configuration, "Security:FoundationHashKey");
    ProductionHostingSecurity.RequireRsaKey(builder.Configuration, "Security:TokenSigningPrivateKeyPem", privateKey: true);
}

// Console logging works consistently for local runs and Docker deployments,
// matching PoolLeagueWeb's Program.cs.
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
// Request-start diagnostics include query strings, including one-time email handoffs; never retain them in deployed logs.
if (!builder.Environment.IsDevelopment())
    builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

// MVC powers the Controllers + Views folders, matching PoolLeagueWeb.
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
});

builder.Services.AddHealthChecks().AddCheck<AccountReadinessCheck>("account_database", tags: ["ready"], timeout: TimeSpan.FromSeconds(3));
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
});

// Singleton, matching PoolLeagueWeb's builder.Services.AddSingleton<LeagueRepository>().
// AccountRepository opens its own NpgsqlConnection per method call rather
// than holding one open connection for the app's lifetime, so a singleton
// is safe here -- there's no per-request state to isolate.
builder.Services.AddSingleton<AccountRepository>(services => new AccountRepository(builder.Configuration, builder.Environment.IsDevelopment()));
builder.Services.AddSingleton<IProductInstallationConnectStore>(services => services.GetRequiredService<AccountRepository>());
builder.Services.AddSingleton<IAccountEmailAccessStore>(services => services.GetRequiredService<AccountRepository>());
builder.Services.AddSingleton<AccountEmailDeliveryOptions>();
builder.Services.AddSingleton<AccountProductConnectOptions>();
builder.Services.AddSingleton<DisabledAccountEmailTransport>();
builder.Services.AddSingleton<DeterministicFakeAccountEmailTransport>();
builder.Services.AddSingleton<SmtpAccountEmailTransport>();
builder.Services.AddSingleton<IAccountEmailTransport>(services =>
{
    var options = services.GetRequiredService<AccountEmailDeliveryOptions>();
    return options.Mode switch
    {
        AccountEmailTransportKinds.Sandbox => services.GetRequiredService<DeterministicFakeAccountEmailTransport>(),
        AccountEmailTransportKinds.Smtp => services.GetRequiredService<SmtpAccountEmailTransport>(),
        _ => services.GetRequiredService<DisabledAccountEmailTransport>()
    };
});
builder.Services.AddSingleton<AccountEmailAccessService>();
builder.Services.AddSingleton<AccountSecurityFoundationService>();
builder.Services.AddSingleton<IPlayerDataPrivacyStore>(services => services.GetRequiredService<AccountRepository>());
builder.Services.AddSingleton<IRecentPasswordVerifier>(services => services.GetRequiredService<AccountSecurityFoundationService>());
builder.Services.AddSingleton<PlayerDataPrivacyService>();
builder.Services.AddSingleton<PrivacyDirectiveSigner>();
builder.Services.AddSingleton<PrivacyDeliveryOptions>();
builder.Services.AddSingleton<TournamentCatalogOptions>();
builder.Services.AddSingleton<TournamentCatalogStore>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode=429;
    options.AddConcurrencyLimiter("billing-webhook",limit=>{limit.PermitLimit=8;limit.QueueLimit=0;});
    options.AddConcurrencyLimiter("provisioning-agent",limit=>{limit.PermitLimit=4;limit.QueueLimit=0;});
    options.AddConcurrencyLimiter("tournament-catalog",limit=>{limit.PermitLimit=32;limit.QueueLimit=0;});
});
builder.Services.AddSingleton<PrivacyDeliveryStore>();
builder.Services.AddHttpClient("PrivacyDelivery",client=>client.Timeout=TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler { AllowAutoRedirect=false,UseCookies=false });
builder.Logging.AddFilter("System.Net.Http.HttpClient.PrivacyDelivery",LogLevel.Warning);
builder.Services.AddHostedService<PrivacyDeliveryWorker>();
builder.Services.AddSingleton<CustomerProductLifecycleService>();
builder.Services.AddSingleton<BillingOptions>();
builder.Services.AddSingleton<ProvisioningOptions>();
builder.Services.AddSingleton<BillingReferenceProtector>();
builder.Services.AddSingleton<BillingStore>();
builder.Services.AddSingleton<FixturePaymentProvider>();
builder.Services.AddSingleton<StripeTestPaymentProvider>();
builder.Services.AddSingleton<IPaymentProvider>(services => services.GetRequiredService<BillingOptions>().Mode switch
{
    "fixture" => services.GetRequiredService<FixturePaymentProvider>(),
    "stripe_test" => services.GetRequiredService<StripeTestPaymentProvider>(),
    _ => new DisabledPaymentProvider()
});
builder.Services.AddHttpClient("BillingStripe",client => client.Timeout=TimeSpan.FromSeconds(12))
    .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false});
builder.Logging.AddFilter("System.Net.Http.HttpClient.BillingStripe",LogLevel.Warning);
builder.Services.AddHostedService<BillingWorker>();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.Cookie.Name = "PocketRankingsAccount.Session";
        options.Cookie.HttpOnly = true;
        // SameAsRequest in Development so plain-http localhost testing
        // works without HTTPS; Always in every other environment, matching
        // PoolLeagueWeb's posture of never sending the auth cookie over
        // plain HTTP once deployed.
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.ExpireTimeSpan = TimeSpan.FromHours(24);
        options.SlidingExpiration = true;
        // Re-validates against the database on every request rather than
        // trusting the encrypted cookie indefinitely, matching
        // PoolLeagueWeb's OnValidatePrincipal -> SecurityFoundationService
        // pattern. A session that's been revoked, expired, or invalidated
        // by a security-generation bump gets rejected immediately, not
        // just whenever the cookie itself would have expired.
        options.Events.OnValidatePrincipal = async context =>
        {
            var sessionHandle = context.Principal?.FindFirst(AccountSecurityFoundationService.SessionCookieClaim)?.Value;
            var security = context.HttpContext.RequestServices.GetRequiredService<AccountSecurityFoundationService>();
            if (string.IsNullOrEmpty(sessionHandle) || security.ValidateSession(sessionHandle, DateTime.UtcNow) is null)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });

var app = builder.Build();
_ = app.Services.GetRequiredService<PrivacyDeliveryOptions>();
_ = app.Services.GetRequiredService<TournamentCatalogOptions>();
_ = app.Services.GetRequiredService<BillingOptions>();
_ = app.Services.GetRequiredService<ProvisioningOptions>();
if (hostingSecurity is not null) ProductionHostingSecurity.VerifyKeyRing(app.Services);

// Production validates the independently migrated schema and restricted role before serving requests.
// Development still initializes its disposable schema when the repository is first constructed.
if (!app.Environment.IsDevelopment())
    await DatabaseRoleSecurity.VerifyRuntimeAsync(builder.Configuration.GetConnectionString("PostgresDatabase")!);
app.Services.GetRequiredService<AccountRepository>();
var security = app.Services.GetRequiredService<AccountSecurityFoundationService>();
var emailOptions = app.Services.GetRequiredService<AccountEmailDeliveryOptions>();
var productConnectOptions = app.Services.GetRequiredService<AccountProductConnectOptions>();

if (!security.IsConfigured)
{
    app.Logger.LogWarning(
        "Security:FoundationHashKey is not configured. Login/signup/session " +
        "validation will throw until a base64-encoded key of at least 32 " +
        "bytes is provided -- see .env.example.");
}
if (security.IsUsingEphemeralSigningKey)
{
    app.Logger.LogWarning(
        "No Security:TokenSigningPrivateKeyPem configured -- using an " +
        "ephemeral in-memory signing key. Identity tokens issued this run " +
        "will not verify after a restart and no other product can verify " +
        "them at all. Fine for local dev; do not run Production this way.");
}
if (emailOptions.ValidationError is { } emailConfigurationError)
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException(emailConfigurationError);
    app.Logger.LogError("Account email delivery is fail-closed: {Reason}", emailConfigurationError);
}
else if (emailOptions.Mode == AccountEmailTransportKinds.Disabled)
    app.Logger.LogWarning("Account email delivery is disabled. New accounts can be created, but verification and recovery messages will remain pending.");
if (productConnectOptions.ValidationError is { } productConnectError)
    throw new InvalidOperationException(productConnectError);
if (builder.Configuration.GetValue<bool>("OrganizerAccess:Enabled"))
{
    var privateHost = builder.Configuration["OrganizerAccess:PrivateHost"];
    if (!OrganizerAccessContract.ValidPrivateGatewayHost(privateHost, builder.Configuration["Account:PublicOrigin"], app.Environment.IsDevelopment()) ||
        (!app.Environment.IsDevelopment() && !(builder.Configuration["AllowedHosts"] ?? "").Split(';', StringSplitOptions.TrimEntries).Contains(privateHost, StringComparer.OrdinalIgnoreCase)))
        throw new InvalidOperationException("OrganizerAccess:PrivateHost must be one exact private gateway hostname in AllowedHosts.");
}

app.UseForwardedHeaders();

// Production error handling. Development mode keeps normal detailed errors,
// matching PoolLeagueWeb.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(name: "default", pattern: "{controller=Home}/{action=Index}/{id?}");

// Separate web-process liveness from database/schema readiness, retaining the existing health route.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false, ResponseWriter = WriteHealthAsync });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready"), ResponseWriter = WriteHealthAsync });
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready"), ResponseWriter = WriteHealthAsync });

// The "published public key" PLATFORM_AGENTS.md Section 2.1 describes --
// standard location (RFC 7517 / OpenID Connect convention) for other
// products to eventually fetch and cache this from, once they implement
// verification. Nothing consumes this yet; publishing it doesn't require
// waiting for a consumer to exist.
app.MapGet("/.well-known/jwks.json", (AccountSecurityFoundationService security) =>
    Results.Json(security.GetJsonWebKeySet()));

app.Run();

// Return a bounded status without database details or exception messages.
static Task WriteHealthAsync(HttpContext context, HealthReport report) =>
    context.Response.WriteAsJsonAsync(new { status = report.Status == HealthStatus.Healthy ? "ok" : "unavailable", service = "account" });
