using ActionJackson.Api.Platform;

namespace ActionJackson.Api.Admin;

// The admin API, under /api/admin. Every admin endpoint is mapped on the group MapAdmin returns, and that
// group is where the rules live: the Admin policy, the admin rate limit and the antiforgery check. An endpoint
// mapped anywhere else under /api/admin fails the route invariant test.
public static class AdminEndpoints
{
    public static RouteGroupBuilder MapAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin")
            .RequireAuthorization(AdminPolicies.Admin)
            .RequireRateLimiting(RateLimitPolicies.Admin)
            .AddAntiforgeryProtection();

        var auth = admin.MapGroup("/auth");

        // 204 with the antiforgery cookie and a readable XSRF-TOKEN. Anonymous, since the login needs the token.
        auth.MapGet("/antiforgery", (AdminSignIn signIn, HttpContext http) => signIn.Antiforgery(http))
            .AllowAnonymous();

        // 204 and the auth cookie, or the same 401 for every kind of failure.
        auth.MapPost("/login", (AdminSignIn signIn, HttpContext http, CancellationToken cancellationToken) =>
                signIn.LoginAsync(http, cancellationToken))
            .AllowAnonymous();

        auth.MapPost("/logout", (AdminSignIn signIn, HttpContext http, CancellationToken cancellationToken) =>
            signIn.LogoutAsync(http, cancellationToken));

        auth.MapGet("/me", (AdminSignIn signIn, HttpContext http) => signIn.Me(http));

        // Consultation requests of both business sites. The list reads each site through its own context; the
        // detail and the update name one site in the route, and the handler checks it is lan or car.
        admin.MapGet("/consultations", (ConsultationAdmin consultations, HttpContext http, CancellationToken cancellationToken) =>
            consultations.ListAsync(http, cancellationToken));

        admin.MapGet(
            "/{site}/consultations/{requestNumber}",
            (ConsultationAdmin consultations, string site, string requestNumber, HttpContext http, CancellationToken cancellationToken) =>
                consultations.GetAsync(site, requestNumber, http, cancellationToken));

        admin.MapPatch(
            "/{site}/consultations/{requestNumber}",
            (ConsultationAdmin consultations, string site, string requestNumber, HttpContext http, CancellationToken cancellationToken) =>
                consultations.PatchAsync(site, requestNumber, http, cancellationToken));

        return admin;
    }
}
