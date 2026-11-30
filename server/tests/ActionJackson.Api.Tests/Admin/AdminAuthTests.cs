using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ActionJackson.Api.Platform;
using ActionJackson.Api.Tests.Business;
using ActionJackson.Core;
using ActionJackson.Data.Entities;
using ActionJackson.Data.Tests;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Api.Tests.Admin;

// Sign-in, sign-out, the cookies and the antiforgery token. Every test makes its own users (unique emails)
// and sessions (unique client addresses), so the tests of this class never depend on one another.
public class AdminAuthTests : IClassFixture<TestDatabase>, IDisposable
{
    private const string Antiforgery = "/api/admin/auth/antiforgery";
    private const string Login = "/api/admin/auth/login";
    private const string Logout = "/api/admin/auth/logout";
    private const string Me = "/api/admin/auth/me";
    private const string WrongSentence = "Email or password is incorrect.";

    private readonly AdminHost host;

    public AdminAuthTests(TestDatabase database)
    {
        host = new AdminHost(database);
    }

    public void Dispose() => host.Dispose();

    [DbFact]
    public async Task Me_without_a_cookie_is_a_401_problem_and_never_a_redirect()
    {
        var session = host.NewSession();

        using var response = await session.Get(Me);

        await FormsHost.AssertProblem(response, HttpStatusCode.Unauthorized);
        Assert.Null(response.Headers.Location);
    }

    [DbFact]
    public async Task A_post_to_an_admin_route_without_a_cookie_is_a_401_not_a_400_about_the_token()
    {
        var session = host.NewSession();

        using var response = await session.Post(Logout, withToken: false);

        await FormsHost.AssertProblem(response, HttpStatusCode.Unauthorized);
    }

    [DbFact]
    public async Task The_antiforgery_endpoint_sets_both_cookies_with_the_right_attributes()
    {
        var session = host.NewSession();

        using var response = await session.Get(Antiforgery);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(2, session.SetCookies.Count);

        var cookie = Assert.Single(session.SetCookies, line => line.StartsWith("__Host-aj-af=", StringComparison.Ordinal));
        AssertAttributes(cookie, httpOnly: true);

        var readable = Assert.Single(session.SetCookies, line => line.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal));
        AssertAttributes(readable, httpOnly: false);
        Assert.NotNull(session.Token);
        Assert.True(session.Token!.Length > 20);
    }

    // The hop from the edge to the API is plain http (the tunnel and the edge end the browser's TLS). The antiforgery
    // service refuses a Secure cookie on an http request, so the edge's X-Client-Proto is what lets sign-in work.
    // Without it no cookie is issued: Secure is never turned off to make it work.
    [DbFact]
    public async Task Over_plain_http_without_the_edges_proto_header_no_antiforgery_cookie_is_issued()
    {
        var session = host.NewSession();

        using var response = await session.Send(
            HttpMethod.Get,
            Antiforgery,
            body: null,
            withToken: false,
            configure: request => request.Headers.Remove(EdgeOptions.ProtoHeader));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(session.SetCookies);
    }

    [DbFact]
    public async Task Login_without_the_token_header_is_a_400_and_signs_nobody_in()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.FetchToken();

        using var response = await session.Post(Login, AdminSession.Credentials(user.Email, AdminHost.Password), withToken: false);

        var problem = await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        Assert.Equal(
            "The request's antiforgery token is missing or invalid. Reload the page and try again.",
            problem.GetProperty("detail").GetString());
        Assert.DoesNotContain(AdminSession.AuthCookie, session.Cookies.Keys);
    }

    [DbFact]
    public async Task Login_with_the_header_but_without_the_antiforgery_cookie_is_a_400()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.FetchToken();
        var token = session.Token;
        session.Cookies.Remove(AdminSession.AntiforgeryCookie);

        using var response = await session.Post(
            Login,
            AdminSession.Credentials(user.Email, AdminHost.Password),
            configure: request => request.Headers.TryAddWithoutValidation(AdminSession.TokenHeader, token));

        await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
    }

    [DbFact]
    public async Task A_made_up_token_is_a_400()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.FetchToken();

        using var response = await session.Post(
            Login,
            AdminSession.Credentials(user.Email, AdminHost.Password),
            withToken: false,
            configure: request => request.Headers.TryAddWithoutValidation(AdminSession.TokenHeader, "not-a-real-token"));

        await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
    }

    [DbFact]
    public async Task The_right_password_signs_in_and_me_answers_with_the_email_and_roles()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();

        using var login = await session.SignIn(user.Email!);
        using var me = await session.Get(Me);

        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal("no-store", me.Headers.CacheControl?.ToString());
        var body = await AdminSession.Json(me);
        Assert.Equal(user.Email, body.GetProperty("email").GetString());
        Assert.Equal(["admin"], body.GetProperty("roles").EnumerateArray().Select(role => role.GetString()));
    }

    [DbFact]
    public async Task The_email_is_matched_without_regard_to_case_and_surrounding_spaces()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();

        using var login = await session.SignIn($"  {user.Email!.ToUpperInvariant()} ");

        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
    }

    [DbFact]
    public async Task Me_lists_both_roles_sorted()
    {
        var user = await host.CreateUserAsync(roles: [AdminRoles.SuperAdmin, AdminRoles.Admin]);
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);

        using var me = await session.Get(Me);

        var roles = (await AdminSession.Json(me)).GetProperty("roles").EnumerateArray().Select(role => role.GetString());
        Assert.Equal(["admin", "superadmin"], roles);
    }

    [DbFact]
    public async Task A_superadmin_alone_can_sign_in()
    {
        var user = await host.CreateUserAsync(roles: AdminRoles.SuperAdmin);
        var session = host.NewSession();

        using var login = await session.SignIn(user.Email!);
        using var me = await session.Get(Me);

        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [DbFact]
    public async Task The_auth_cookie_is_host_prefixed_secure_http_only_strict_and_a_session_cookie()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();

        using var login = await session.SignIn(user.Email!);

        var cookie = Assert.Single(session.SetCookies, line => line.StartsWith("__Host-aj-admin=", StringComparison.Ordinal));
        AssertAttributes(cookie, httpOnly: true);
        Assert.DoesNotContain("max-age", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [DbFact]
    public async Task Sign_in_issues_a_new_readable_token_bound_to_the_user()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.FetchToken();
        var anonymous = session.Token;

        using var login = await session.Login(user.Email!);

        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        Assert.Contains(session.SetCookies, line => line.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal));
        Assert.NotEqual(anonymous, session.Token);

        // The anonymous token no longer validates for the signed-in user; the new one does.
        using var stale = await session.Post(Logout, withToken: false, configure: request =>
            request.Headers.TryAddWithoutValidation(AdminSession.TokenHeader, anonymous));
        await FormsHost.AssertProblem(stale, HttpStatusCode.BadRequest);
        using var fresh = await session.Post(Logout);
        Assert.Equal(HttpStatusCode.NoContent, fresh.StatusCode);
    }

    [DbFact]
    public async Task Every_way_to_fail_gives_the_same_401_apart_from_the_trace_id()
    {
        var known = await host.CreateUserAsync();
        var locked = await host.CreateUserAsync();
        var roleless = await host.CreateUserAsync(roles: [AdminRoles.Admin]);
        await RemoveRolesAsync(roleless.Email!);

        // Lock one account with five wrong passwords, each from an address of its own.
        for (var i = 0; i < 5; i++)
        {
            var other = host.NewSession();
            using var response = await other.SignIn(locked.Email!, "wrong password number " + i);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var answers = new List<string>();
        foreach (var (email, password) in new[]
        {
            (known.Email!, "not the password at all"),
            (AdminHost.NewEmail(), AdminHost.Password),
            (locked.Email!, AdminHost.Password),
            (roleless.Email!, AdminHost.Password),
        })
        {
            var session = host.NewSession();
            using var response = await session.SignIn(email, password);
            await FormsHost.AssertProblem(response, HttpStatusCode.Unauthorized);
            Assert.DoesNotContain(session.SetCookies, line => line.StartsWith("__Host-aj-admin=", StringComparison.Ordinal));
            answers.Add(await AdminSession.ProblemWithoutTrace(response));

            using var me = await session.Get(Me);
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        }

        Assert.All(answers, answer => Assert.Equal(answers[0], answer));
        Assert.Contains(WrongSentence, answers[0], StringComparison.Ordinal);
    }

    [DbFact]
    public async Task Logout_signs_out_and_the_old_cookie_stops_working()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);
        var oldCookie = session.Cookies[AdminSession.AuthCookie];

        using var logout = await session.Post(Logout);
        host.TimePasses();

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.DoesNotContain(AdminSession.AuthCookie, session.Cookies.Keys);

        // A copy of the cookie from before the logout is refused too.
        var thief = host.NewSession();
        thief.Cookies[AdminSession.AuthCookie] = oldCookie;
        using var replay = await thief.Get(Me);
        await FormsHost.AssertProblem(replay, HttpStatusCode.Unauthorized);
    }

    [DbFact]
    public async Task Logout_issues_a_fresh_anonymous_token_that_a_later_login_can_use()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);
        var signedIn = session.Token;

        using var logout = await session.Post(Logout);
        var anonymous = session.Token;
        using var again = await session.Login(user.Email!);

        Assert.NotEqual(signedIn, anonymous);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    [DbFact]
    public async Task Logout_without_the_token_is_a_400_and_the_session_survives()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);

        using var logout = await session.Post(Logout, withToken: false);
        using var me = await session.Get(Me);

        await FormsHost.AssertProblem(logout, HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [DbFact]
    public async Task A_tampered_cookie_is_a_401()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);
        var value = session.Cookies[AdminSession.AuthCookie];
        var flipped = value[..^3] + (value[^3] == 'A' ? 'B' : 'A') + value[^2..];
        session.Cookies[AdminSession.AuthCookie] = flipped;

        using var me = await session.Get(Me);

        await FormsHost.AssertProblem(me, HttpStatusCode.Unauthorized);
    }

    [DbFact]
    public async Task A_valid_cookie_stops_working_when_the_user_loses_every_role()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);
        await RemoveRolesAsync(user.Email!);
        host.TimePasses();

        using var me = await session.Get(Me);

        Assert.Equal(HttpStatusCode.Forbidden, me.StatusCode);
        await FormsHost.AssertProblem(me, HttpStatusCode.Forbidden);
    }

    [DbFact]
    public async Task A_bad_login_body_is_the_uniform_4xx()
    {
        var session = host.NewSession();
        using var setup = await session.FetchToken();

        using var empty = await session.Post(Login, AdminSession.Credentials("", ""));
        using var missing = await session.Post(Login, new JsonObject());
        using var longEmail = await session.Post(Login, AdminSession.Credentials(new string('a', 245) + "@example.com", "x"));
        using var longPassword = await session.Post(Login, AdminSession.Credentials("a@example.com", new string('p', 129)));
        using var notAnEmail = await session.Post(Login, AdminSession.Credentials("not an email", "x"));
        using var wrongType = await session.Post(Login, new JsonObject { ["email"] = 5, ["password"] = "x" });

        foreach (var response in new[] { empty, missing, longEmail, longPassword, notAnEmail, wrongType })
        {
            await FormsHost.AssertProblem(response, HttpStatusCode.BadRequest);
        }

        var emptyErrors = (await AdminSession.Json(empty)).GetProperty("errors");
        Assert.True(emptyErrors.TryGetProperty("email", out _));
        Assert.True(emptyErrors.TryGetProperty("password", out _));
        Assert.True((await AdminSession.Json(longEmail)).GetProperty("errors").TryGetProperty("email", out _));
        Assert.True((await AdminSession.Json(longPassword)).GetProperty("errors").TryGetProperty("password", out _));
    }

    [DbFact]
    public async Task A_login_with_no_body_a_wrong_content_type_or_text_that_is_not_json_is_refused()
    {
        var session = host.NewSession();
        using var setup = await session.FetchToken();

        using var noBody = await session.Post(Login, configure: request => request.Content = null);
        using var wrongType = await session.Post(Login, configure: request =>
            request.Content = new StringContent("email=a&password=b", Encoding.UTF8, "text/plain"));
        using var notJson = await session.Post(Login, configure: request =>
            request.Content = new StringContent("{nope", Encoding.UTF8, "application/json"));
        using var big = await session.Post(Login, configure: request =>
            request.Content = new StringContent(
                new JsonObject { ["email"] = "a@example.com", ["password"] = new string('p', 33 * 1024) }.ToJsonString(),
                Encoding.UTF8,
                "application/json"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, noBody.StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongType.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        foreach (var response in new[] { noBody, wrongType, notJson, big })
        {
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
    }

    [DbFact]
    public async Task A_security_stamp_change_ends_every_session()
    {
        var user = await host.CreateUserAsync();
        var session = host.NewSession();
        using var setup = await session.SignIn(user.Email!);

        await using (var scope = host.Forms.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var found = await users.FindByEmailAsync(user.Email!);
            Assert.True((await users.UpdateSecurityStampAsync(found!)).Succeeded);
        }

        host.TimePasses();

        using var me = await session.Get(Me);

        await FormsHost.AssertProblem(me, HttpStatusCode.Unauthorized);
    }

    // The cookie is a __Host- cookie: Secure, Path=/, no Domain; strict; and a session cookie.
    private static void AssertAttributes(string setCookie, bool httpOnly)
    {
        var attributes = setCookie.Split(';', StringSplitOptions.TrimEntries).Skip(1).Select(a => a.ToLowerInvariant()).ToList();
        Assert.Contains("secure", attributes);
        Assert.Contains("samesite=strict", attributes);
        Assert.Contains("path=/", attributes);
        Assert.Equal(httpOnly, attributes.Contains("httponly"));
        Assert.DoesNotContain(attributes, attribute => attribute.StartsWith("domain", StringComparison.Ordinal));
        Assert.DoesNotContain(attributes, attribute => attribute.StartsWith("expires", StringComparison.Ordinal));
    }

    private async Task RemoveRolesAsync(string email)
    {
        await using var scope = host.Forms.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByEmailAsync(email);
        var roles = await users.GetRolesAsync(user!);
        Assert.True((await users.RemoveFromRolesAsync(user!, roles)).Succeeded);
    }
}
