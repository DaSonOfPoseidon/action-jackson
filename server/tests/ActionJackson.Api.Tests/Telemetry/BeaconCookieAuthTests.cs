using System.Net;
using System.Text.Json.Nodes;
using ActionJackson.Api.Telemetry;
using ActionJackson.Api.Tests.Admin;
using ActionJackson.Data.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Api.Tests.Telemetry;

// The beacon is public and cookie-free: the admin's cookie authentication never runs for it. Run for a request that
// carries the admin cookie it would renew a sliding session, clear a stale one, and read the account on every call,
// so a beacon could answer with a Set-Cookie, or cost a database read, for a caller who only meant to report a view.
public class BeaconCookieAuthTests(TestDatabase database) : IClassFixture<TestDatabase>, IDisposable
{
    private const string Me = "/api/admin/auth/me";
    private const string Logout = "/api/admin/auth/logout";

    // The writer's own loop never races a test, and no row is read here.
    private readonly AdminHost host = new(
        database,
        services => services.Configure<TelemetryOptions>(options => options.FlushInterval = TimeSpan.FromHours(1)));

    public void Dispose() => host.Dispose();

    private static JsonObject Beacon() =>
        new() { ["events"] = new JsonArray(new JsonObject { ["type"] = "view", ["path"] = $"/t-{Guid.NewGuid():N}" }) };

    private static void AssertNoCookie(HttpResponseMessage response) =>
        Assert.False(response.Headers.Contains("Set-Cookie"), string.Join(" // ", response.Headers.TryGetValues("Set-Cookie", out var l) ? l : []));

    [DbFact]
    public async Task A_beacon_with_a_cookie_due_for_renewal_is_204_and_does_not_renew_it()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);

        // Past half of the 8 hours, where the sliding expiration renews the cookie. The admin itself shows that it does.
        host.Time.Advance(TimeSpan.FromHours(5));
        using (var control = await session.Get(Me))
        {
            Assert.Equal(HttpStatusCode.OK, control.StatusCode);
            Assert.Contains(session.SetCookies, line => line.StartsWith(AdminSession.AuthCookie + "=", StringComparison.Ordinal));
        }

        host.Time.Advance(TimeSpan.FromHours(5));
        using var response = await session.Post("/api/lan/beacon", Beacon(), withToken: false);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        AssertNoCookie(response);
        Assert.Empty(session.SetCookies);
    }

    [DbFact]
    public async Task A_beacon_with_a_cookie_of_an_ended_session_is_204_and_does_not_clear_it()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);
        var oldCookie = session.Cookies[AdminSession.AuthCookie];
        using var logout = await session.Post(Logout);
        host.TimePasses();

        // A copy of the cookie from before the sign-out: the admin refuses it and answers with a cookie that deletes it.
        var replay = host.NewSession();
        replay.Cookies[AdminSession.AuthCookie] = oldCookie;
        using var response = await replay.Post("/api/lan/beacon", Beacon(), withToken: false);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        AssertNoCookie(response);
        Assert.Empty(replay.SetCookies);
    }

    [DbFact]
    public async Task A_beacon_with_a_cookie_that_is_not_one_is_204_with_no_cookie()
    {
        var session = host.NewSession();
        session.Cookies[AdminSession.AuthCookie] = "not-a-ticket";

        using var response = await session.Post("/api/dev/beacon", Beacon(), withToken: false);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        AssertNoCookie(response);
    }

    [DbFact]
    public async Task A_refused_beacon_with_a_cookie_sets_no_cookie_either()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);
        host.Time.Advance(TimeSpan.FromHours(5));

        using var response = await session.Post("/api/lan/beacon", new JsonObject { ["events"] = new JsonArray() }, withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertNoCookie(response);
    }

    [DbFact]
    public async Task The_admin_still_authenticates_with_the_same_cookie_after_a_beacon()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);
        using var beacon = await session.Post("/api/lan/beacon", Beacon(), withToken: false);

        using var me = await session.Get(Me);

        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }
}
