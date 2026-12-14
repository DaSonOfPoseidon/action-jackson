using ActionJackson.Api.Attachments;
using ActionJackson.Core;
using ActionJackson.Data;
using ActionJackson.Data.Entities;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ActionJackson.Api.Admin;

// Cookie authentication for the admin: ASP.NET Core Identity on the core tables, the roles in AdminRoles,
// antiforgery on every state-changing admin request and keys kept in the database. The Identity half is
// shared with the create-admin command, which has no web host.
public static class AdminAuthExtensions
{
    // Keys, cookies and antiforgery tokens made by one instance are read by every other one that shares the database.
    public const string DataProtectionApplicationName = "action-jackson";

    // A session lasts this long from the last request that renewed it.
    public static readonly TimeSpan SessionLength = TimeSpan.FromHours(8);

    public static IServiceCollection AddAdminAuth(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddDataProtection()
            .SetApplicationName(DataProtectionApplicationName)
            .PersistKeysToDbContext<CoreDbContext>();

        services.AddAdminIdentity().AddSignInManager();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.ConfigureApplicationCookie(ConfigureCookie);

        // Checked on every request, not every few minutes: a sign-out, a password change or a removed role
        // then ends a session at once, and an admin makes a handful of requests, each one a primary-key read.
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);

        services.AddAuthorizationBuilder()
            .AddPolicy(AdminPolicies.Admin, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole(AdminRoles.Admin, AdminRoles.SuperAdmin))
            .AddPolicy(AdminPolicies.SuperAdmin, policy => policy
                .RequireAuthenticatedUser()
                .RequireRole(AdminRoles.SuperAdmin));

        services.AddAntiforgery(options =>
        {
            options.HeaderName = AdminCookies.RequestTokenHeader;
            options.Cookie.Name = AdminCookies.Antiforgery;
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
        });

        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<AccountGate>();
        services.AddScoped<AdminAudit>();
        services.AddScoped<AdminSignIn>();
        services.AddScoped<ConsultationAdmin>();
        services.AddScoped<OfflineRefusalAdmin>();
        services.AddScoped<AppointmentAdmin>();
        services.AddScoped<QuoteAdmin>();
        services.AddScoped<InvoiceAdmin>();
        services.AddScoped<AvailabilityAdmin>();
        services.AddScoped<SettingsAdmin>();
        services.AddScoped<CatalogAdmin>();
        services.AddScoped<VehiclePriceAdmin>();
        services.AddScoped<TelemetryAdmin>();
        services.AddScoped<PerformanceAdmin>();
        services.AddScoped<HostStatusAdmin>();
        services.AddAttachments();

        // The framework reads the key ring when the host starts, which would tie startup to the database: a
        // database that is down or slow would delay or spoil the start, and /healthz is how that is reported.
        // The ring is read on first use instead (the first sign-in), and a failure then is that request's.
        // Last, because several of the calls above register the service again.
        foreach (var warmUp in services
            .Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Name == "DataProtectionHostedService")
            .ToList())
        {
            services.Remove(warmUp);
        }

        return services;
    }

    // Identity without the web parts: the user manager and role manager on the core tables, the options of the
    // admin accounts and the password rules. Needs the contexts (AddActionJacksonData) from the caller.
    public static IdentityBuilder AddAdminIdentity(this IServiceCollection services) =>
        services.AddIdentityCore<AppUser>(ConfigureIdentity)
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<CoreDbContext>()
            .AddPasswordValidator<MaxLengthPasswordValidator>();

    // Authentication, then authorization, after routing and the rate limiter (UseApiPlatform) and before the endpoints.
    // An endpoint that carries NoCookieAuthentication (the telemetry beacon) skips both: the endpoint is known here,
    // since routing has run, and nothing of the admin's cookie is read, renewed or cleared for it.
    public static WebApplication UseAdminAuth(this WebApplication app)
    {
        app.UseWhen(
            context => !NoCookieAuthentication.AppliesTo(context),
            branch =>
            {
                branch.UseAuthentication();
                branch.UseAuthorization();
            });

        // A branch has its own copy of the properties, so the framework does not see that authentication was
        // added, and WebApplication would add its own at the very start of the pipeline, before routing, for every
        // request, the beacon's included. These are the keys UseAuthentication and UseAuthorization set; the beacon
        // tests with a cookie fail if the framework ever reads others.
        var properties = ((IApplicationBuilder)app).Properties;
        properties["__AuthenticationMiddlewareSet"] = true;
        properties["__AuthorizationMiddlewareSet"] = true;
        return app;
    }

    private static void ConfigureIdentity(IdentityOptions options)
    {
        // Five wrong passwords lock the account for 30 minutes, for every account, new ones included.
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(30);
        options.Lockout.AllowedForNewUsers = true;

        options.User.RequireUniqueEmail = true;

        // Length is what counts. Character-class rules make people pick predictable passwords.
        options.Password.RequiredLength = MaxLengthPasswordValidator.MinLength;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredUniqueChars = 1;
    }

    private static void ConfigureCookie(CookieAuthenticationOptions options)
    {
        // A __Host- cookie: Secure, Path=/ and no Domain, so a sibling subdomain can neither set nor shadow it.
        // The API is behind the tunnel and the edge, which speak https to the browser, so Secure is always on.
        options.Cookie.Name = AdminCookies.Auth;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.Path = "/";
        options.Cookie.Domain = null;

        // The cookie itself is a session cookie (no Expires): sign-in is never persistent.
        options.ExpireTimeSpan = SessionLength;
        options.SlidingExpiration = true;

        // An API never redirects to a login page.
        options.Events.OnRedirectToLogin = context => WriteProblemAsync(
            context.HttpContext, StatusCodes.Status401Unauthorized, "Unauthorized", "Sign in to continue.");
        options.Events.OnRedirectToAccessDenied = context => WriteProblemAsync(
            context.HttpContext, StatusCodes.Status403Forbidden, "Forbidden", "This account may not use the admin.");
    }

    private static Task WriteProblemAsync(HttpContext http, int status, string title, string detail)
    {
        http.Response.StatusCode = status;
        return http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = new ProblemDetails { Status = status, Title = title, Detail = detail },
        }).AsTask();
    }
}
