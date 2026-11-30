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

        return admin;
    }
}
