using ActionJackson.Api.Admin;
using ActionJackson.Api.Platform;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Api.Tests.Admin;

// Invariant 3, checked for every route that will ever exist under /api/admin: later units map their endpoints
// on the admin group and are caught here if they do not. Not a database test: the routes are all it reads.
public class AdminRouteInvariantTests : IDisposable
{
    // The two routes a signed-out visitor needs, and no others.
    private static readonly string[] Anonymous = ["GET /api/admin/auth/antiforgery", "POST /api/admin/auth/login"];

    // No database is touched: migration is off and the address is never connected to.
    private readonly WebApplicationFactory<Program> factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseSetting("ConnectionStrings:Postgres", "Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x");
        builder.UseSetting("Database:MigrateOnStartup", "false");
    });

    public void Dispose() => factory.Dispose();

    [Fact]
    public void The_real_admin_routes_break_no_rule()
    {
        var routes = AdminRoutes(factory.Services.GetRequiredService<EndpointDataSource>().Endpoints).ToList();

        Assert.NotEmpty(routes);
        Assert.Empty(Violations(routes));
    }

    [Fact]
    public void The_real_routes_include_every_anonymous_route_on_the_allow_list()
    {
        var names = AdminRoutes(factory.Services.GetRequiredService<EndpointDataSource>().Endpoints)
            .SelectMany(endpoint => Methods(endpoint).Select(method => Name(endpoint, method)))
            .ToList();

        Assert.All(Anonymous, allowed => Assert.Contains(allowed, names, StringComparer.OrdinalIgnoreCase));
    }

    // The check can fail: routes mapped the wrong way are each named.
    [Fact]
    public void A_route_mapped_outside_the_group_or_left_open_is_reported()
    {
        var app = WebApplication.CreateBuilder().Build();
        var ok = app.MapGroup("/api/admin")
            .RequireAuthorization(AdminPolicies.Admin)
            .RequireRateLimiting(RateLimitPolicies.Admin)
            .AddAntiforgeryProtection();
        ok.MapPost("/fine", () => Results.NoContent());
        ok.MapGet("/also-fine", () => Results.NoContent());

        app.MapPost("/api/admin/no-policy-no-filter", () => Results.NoContent());
        app.MapGet("/api/admin/anonymous-read", () => Results.NoContent()).AllowAnonymous();
        app.MapGroup("/api/admin").RequireAuthorization(AdminPolicies.Admin).RequireRateLimiting(RateLimitPolicies.Admin)
            .MapDelete("/no-filter", () => Results.NoContent());
        app.MapGroup("/api/admin").RequireAuthorization(AdminPolicies.SuperAdmin).AddAntiforgeryProtection()
            .MapPut("/wrong-policy-and-limit", () => Results.NoContent());

        var violations = Violations(AdminRoutes(((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints))).ToList();

        Assert.DoesNotContain(violations, v => v.Contains("/api/admin/fine", StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.Contains("/api/admin/also-fine", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("POST /api/admin/no-policy-no-filter", StringComparison.Ordinal) && v.Contains("Admin policy", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("POST /api/admin/no-policy-no-filter", StringComparison.Ordinal) && v.Contains("antiforgery", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("GET /api/admin/anonymous-read", StringComparison.Ordinal) && v.Contains("anonymous", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("DELETE /api/admin/no-filter", StringComparison.Ordinal) && v.Contains("antiforgery", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("PUT /api/admin/wrong-policy-and-limit", StringComparison.Ordinal) && v.Contains("Admin policy", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("PUT /api/admin/wrong-policy-and-limit", StringComparison.Ordinal) && v.Contains("rate limit", StringComparison.Ordinal));
    }

    private static IEnumerable<RouteEndpoint> AdminRoutes(IEnumerable<Endpoint> endpoints) =>
        endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase) == true);

    private static IEnumerable<string> Methods(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];

    private static string Name(RouteEndpoint endpoint, string method) => $"{method} {endpoint.RoutePattern.RawText}";

    // One line per broken rule per route and method.
    private static IEnumerable<string> Violations(IEnumerable<RouteEndpoint> routes)
    {
        foreach (var endpoint in routes)
        {
            var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy).ToList();
            var guarded = endpoint.Metadata.GetMetadata<AntiforgeryProtectedMetadata>() is not null;
            var limit = endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;

            foreach (var method in Methods(endpoint))
            {
                var name = Name(endpoint, method);
                var allowed = Anonymous.Contains(name, StringComparer.OrdinalIgnoreCase);
                if (allowed && !anonymous)
                {
                    yield return $"{name}: the allow list says anonymous, the route is not";
                }

                if (!allowed && anonymous)
                {
                    yield return $"{name}: allows anonymous and is not on the list";
                }

                if (!allowed && !policies.Contains(AdminPolicies.Admin))
                {
                    yield return $"{name}: does not require the Admin policy";
                }

                if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method) && !guarded)
                {
                    yield return $"{name}: changes state with no antiforgery filter";
                }

                if (limit != RateLimitPolicies.Admin)
                {
                    yield return $"{name}: does not have the admin rate limit";
                }
            }
        }
    }
}
